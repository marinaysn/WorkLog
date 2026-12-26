using System.IO;
using WorkLog.Data;

namespace WorkLog.Services;

/// <summary>
/// Imports .md / .txt files dropped into app\Inbox (e.g. notes Claude writes from a chat).
///
/// File format (header lines are optional, then "---", then the text):
///   Type: note            (note | queue)
///   WO: 12345
///   Customer: Acme
///   Category: Bug         (queue only)
///   Status: Next          (queue only: Now | Next | Waiting)
///   Title: Short title
///   ---
///   The note text...
///
/// Imported files move to Inbox\Imported, bad ones to Inbox\Failed.
/// </summary>
public sealed class InboxService : IDisposable
{
    public static string InboxDir => Path.Combine(Db.AppDir, "Inbox");
    FileSystemWatcher? _watcher;
    readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>Raised (on a background thread) with a short message per imported file.</summary>
    public event Action<string>? Imported;

    public void Start()
    {
        Directory.CreateDirectory(InboxDir);
        _watcher = new FileSystemWatcher(InboxDir) { IncludeSubdirectories = false, EnableRaisingEvents = true };
        _watcher.Created += (_, _) => _ = ScanAsync();
        _watcher.Renamed += (_, _) => _ = ScanAsync();
        _ = ScanAsync();
    }

    public async Task ScanAsync()
    {
        if (!await _lock.WaitAsync(0)) return;
        try
        {
            await Task.Delay(500); // let the writer finish
            foreach (var file in Directory.GetFiles(InboxDir).Where(f =>
                         f.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
            {
                string text;
                try { text = await File.ReadAllTextAsync(file); }
                catch (IOException) { continue; } // still being written; next scan picks it up

                try
                {
                    var msg = Import(text, Path.GetFileNameWithoutExtension(file));
                    Move(file, "Imported");
                    Imported?.Invoke(msg);
                }
                catch (Exception ex)
                {
                    Move(file, "Failed");
                    Imported?.Invoke($"Could not import {Path.GetFileName(file)}: {ex.Message}");
                }
            }
        }
        finally { _lock.Release(); }
    }

    static void Move(string file, string sub)
    {
        var dir = Path.Combine(InboxDir, sub);
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd_HHmmss}_{Path.GetFileName(file)}");
        File.Move(file, target, true);
    }

    static string Import(string text, string fileName)
    {
        var (h, body) = Parse(text);
        string? Get(string k) => h.TryGetValue(k, out var v) ? Fmt.Clean(v) : null;

        if (string.Equals(Get("Type"), "queue", StringComparison.OrdinalIgnoreCase))
        {
            var status = Get("Status");
            status = status is "Now" or "Next" or "Waiting" or "Done" ? status : "Next";
            var title = Get("Title") ?? body.Split('\n').FirstOrDefault()?.Trim() ?? fileName;
            Repo.InsertQueue(new QueueItem
            {
                Title = title.Length > 200 ? title[..200] : title,
                WO = Fmt.WO(Get("WO")), Customer = Get("Customer"), Category = Get("Category"),
                Status = status, Notes = Fmt.Clean(body),
            });
            return $"Queue item added: {title}";
        }

        if (string.IsNullOrWhiteSpace(body)) throw new InvalidOperationException("the note is empty");
        var wo = Fmt.WO(Get("WO"));
        var taskId = Repo.TaskIdForWO(wo); // open task with this WO#, else the newest done one
        Repo.InsertNote(new Note
        {
            WO = wo, Customer = Get("Customer"), Title = Get("Title"),
            Body = body.Trim(), Source = Get("Source") ?? "Claude", QueueItemId = taskId,
        });
        var what = Get("Title") ?? fileName;
        return taskId != null
            ? $"Note added to the task for WO {wo}: {what}"
            : $"Note imported but not linked to a task (see the yellow box on the Queue tab): {what}";
    }

    static (Dictionary<string, string> headers, string body) Parse(string text)
    {
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var sep = Array.FindIndex(lines, l => l.Trim() == "---");
        if (sep < 0) return (h, text);
        string[] known = ["Type", "WO", "Customer", "Category", "Status", "Title", "Source"];
        for (var i = 0; i < sep; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var idx = lines[i].IndexOf(':');
            var key = idx > 0 ? lines[i][..idx].Trim() : "";
            // a "---" inside normal text is not a header block
            if (!known.Contains(key, StringComparer.OrdinalIgnoreCase)) { h.Clear(); return (h, text); }
            h[key] = lines[i][(idx + 1)..].Trim();
        }
        return (h, string.Join("\n", lines.Skip(sep + 1)));
    }

    public void Dispose() => _watcher?.Dispose();
}
