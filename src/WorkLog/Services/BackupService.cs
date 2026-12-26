using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Mail;
using WorkLog.Data;

namespace WorkLog.Services;

/// <summary>
/// Daily backup: BACKUP DATABASE -> .bak -> .zip in app\Backups -> emailed to Gmail.
/// Due at the backup time (default 18:00); if the app was closed then, it runs on the next start.
/// </summary>
public static class BackupService
{
    public const string KeyEmail = "GmailAddress";
    public const string KeyPassword = "GmailAppPassword";
    public const string KeyTime = "BackupTime";
    public const string KeyLastAt = "LastBackupAt";
    public const string KeyLastResult = "LastBackupResult";
    const int KeepDays = 3; // zips older than this are deleted (the newest one is always kept)

    public static string BackupDir => Path.Combine(Db.AppDir, "Backups");

    static DateTime _lastAttempt = DateTime.MinValue;
    static int _running;

    public static TimeSpan BackupTime
    {
        get => TimeSpan.TryParseExact(Repo.GetSetting(KeyTime), @"hh\:mm", CultureInfo.InvariantCulture, out var t) ? t : new TimeSpan(18, 0, 0);
    }

    static DateTime? LastAt =>
        DateTime.TryParse(Repo.GetSetting(KeyLastAt), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Most recent scheduled backup moment that has already passed.</summary>
    static DateTime LastScheduled(DateTime now)
    {
        var today = now.Date + BackupTime;
        return now >= today ? today : today.AddDays(-1);
    }

    /// <summary>Call on start and every minute. Returns a message when a backup ran.</summary>
    public static async Task<string?> RunIfDueAsync()
    {
        var now = DateTime.Now;
        var last = LastAt;
        if (last == null) // first run ever: nothing to back up yet
        {
            Repo.SetSetting(KeyLastAt, now.ToString("s", CultureInfo.InvariantCulture));
            return null;
        }
        if (last >= LastScheduled(now)) return null;
        if (now - _lastAttempt < TimeSpan.FromMinutes(30)) return null; // after a failure, retry every 30 min
        return await RunNowAsync();
    }

    public static async Task<string> RunNowAsync()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return "A backup is already running.";
        _lastAttempt = DateTime.Now;
        try
        {
            var zip = await Task.Run(() => CreateZip());
            var email = Repo.GetSetting(KeyEmail);
            var pwd = Secret.Unprotect(Repo.GetSetting(KeyPassword));
            string result;
            if (string.IsNullOrWhiteSpace(email) || pwd == null)
            {
                result = $"Saved {Path.GetFileName(zip)} locally. Not emailed: set your Gmail and app password in Settings.";
            }
                // 'Custom Code - MY - 2026-12-19 - WO-none
            else if (new FileInfo(zip).Length > 18 * 1024 * 1024) // Gmail takes 25 MB, attachments grow by a third
            {
                result = $"Saved {Path.GetFileName(zip)} locally. NOT EMAILED: too big for Gmail ({new FileInfo(zip).Length / 1048576} MB). Copy it somewhere safe.";
            }
                // '-- End Custom Code
            else
            {
                await SendAsync(email, pwd, zip);
                result = $"Emailed {Path.GetFileName(zip)} to {email}.";
            }
            Repo.SetSetting(KeyLastAt, DateTime.Now.ToString("s", CultureInfo.InvariantCulture));
            Repo.SetSetting(KeyLastResult, $"{DateTime.Now:yyyy-MM-dd HH:mm}  {result}");
            return result;
        }
        catch (Exception ex)
        {
            var msg = $"Backup failed: {Fmt.FullMessage(ex)}";
            Repo.SetSetting(KeyLastResult, $"{DateTime.Now:yyyy-MM-dd HH:mm}  {msg} (will retry in 30 min)");
            return msg;
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    /// <summary>Make a .bak, zip it, keep the last 3 days of zips.</summary>
    public static string CreateZip(string? suffix = null)
    {
        Directory.CreateDirectory(BackupDir);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + suffix;
        var bak = Path.Combine(BackupDir, $"{Db.Name}_{stamp}.bak");
        var zip = Path.ChangeExtension(bak, ".zip");
        for (var i = 2; File.Exists(zip); i++) // never overwrite an existing backup
        {
            bak = Path.Combine(BackupDir, $"{Db.Name}_{stamp}_{i}.bak");
            zip = Path.ChangeExtension(bak, ".zip");
        }
        Db.BackupTo(bak);
        NoteImage.CopyToBackups();
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            z.CreateEntryFromFile(bak, Path.GetFileName(bak), CompressionLevel.SmallestSize);
        File.Delete(bak);

        foreach (var old in new DirectoryInfo(BackupDir).GetFiles($"{Db.Name}_*.zip")
                     .OrderByDescending(f => f.LastWriteTime).Skip(1)
                     .Where(f => f.LastWriteTime < DateTime.Now.AddDays(-KeepDays)))
            old.Delete();
        return zip;
    }

    public static async Task SendAsync(string email, string appPassword, string? attachment)
    {
        var subject = attachment == null ? "WorkLog test email" : $"WorkLog backup {DateTime.Now:yyyy-MM-dd}";
        var body = attachment == null
            ? "Your WorkLog email settings work."
            : $"Daily WorkLog backup from {Environment.MachineName}.\n\n" +
              "To restore on any PC: in WorkLog go to Settings > Restore from backup and pick this .zip, " +
              "or unzip it and restore the .bak in SSMS as database WorkLog.";
        // Own sender: System.Net.Mail.SmtpClient gets "connection was closed" on this PC
        await GmailSender.SendAsync(email, appPassword.Replace(" ", ""), email, subject, body, attachment);
    }

    /// <summary>Restore from a .zip (as emailed) or a .bak. Takes a safety backup first.</summary>
    public static string Restore(string file)
    {
        Directory.CreateDirectory(BackupDir);
        string? safety = null;
        try { safety = CreateZip("_before-restore"); } catch { /* new PC: nothing to save yet */ }
        string bak = file;
        string? temp = null;
        if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            // inside Backups: SQL Server's service account has access there
            temp = Path.Combine(BackupDir, "restore_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            ZipFile.ExtractToDirectory(file, temp);
            bak = Directory.GetFiles(temp, "*.bak").FirstOrDefault()
                  ?? throw new InvalidOperationException("No .bak file inside that zip.");
        }
        else if (!Path.GetFullPath(Path.GetDirectoryName(file)!).Equals(Path.GetFullPath(BackupDir), StringComparison.OrdinalIgnoreCase))
        {
            // copy a .bak from Downloads etc. to where SQL Server can read it
            temp = Path.Combine(BackupDir, "restore_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            bak = Path.Combine(temp, Path.GetFileName(file));
            File.Copy(file, bak);
        }
        try { Db.RestoreFrom(bak); }
        finally { if (temp != null) try { Directory.Delete(temp, true); } catch { } }
        return safety == null ? "Restored."
            : $"Restored. Your data from before the restore was saved as {Path.GetFileName(safety)}.";
    }
}
