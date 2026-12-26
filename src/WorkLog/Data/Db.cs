using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace WorkLog.Data;

/// <summary>
/// WorkLog database on this PC's SQL Server (default instance ".", same server you see in SSMS).
/// Created automatically on first start. Moving to another PC = restore the latest emailed backup there.
/// </summary>
public static class Db
{
    // WORKLOG_DB lets a test copy run side by side with the real one.
    public static string Name { get; } = Environment.GetEnvironmentVariable("WORKLOG_DB") is { Length: > 0 } n ? n : "WorkLog";

    public static string AppDir => AppContext.BaseDirectory;
    public static string ConfigPath => Path.Combine(AppDir, "WorkLog.config.json");

    /// <summary>SQL Server to use. Default "." (this PC's default instance). Change in WorkLog.config.json.</summary>
    public static string Server { get; } = ReadServer();

    static string ReadServer()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ConfigPath));
                if (doc.RootElement.TryGetProperty("Server", out var s) && s.GetString() is { Length: > 0 } v) return v;
            }
            else
            {
                File.WriteAllText(ConfigPath, "{\n  \"Server\": \".\"\n}\n");
            }
        }
        catch { /* fall back to default */ }
        return ".";
    }

    public static string ConnStr => Cs(Name);
    static string MasterCs => Cs("master");
    static string Cs(string db) => new SqlConnectionStringBuilder
    {
        DataSource = Server,
        InitialCatalog = db,
        IntegratedSecurity = true,
        TrustServerCertificate = true,
        ConnectTimeout = 30,
    }.ConnectionString;

    public static SqlConnection Open()
    {
        var c = new SqlConnection(ConnStr);
        c.Open();
        return c;
    }

    static string Q(string s) => s.Replace("'", "''");

    static void ExecMaster(string sql, int timeout = 120)
    {
        using var c = new SqlConnection(MasterCs);
        c.Open();
        using var cmd = new SqlCommand(sql, c) { CommandTimeout = timeout };
        cmd.ExecuteNonQuery();
    }

    static object? ScalarMaster(string sql)
    {
        using var c = new SqlConnection(MasterCs);
        c.Open();
        using var cmd = new SqlCommand(sql, c);
        var v = cmd.ExecuteScalar();
        return v == DBNull.Value ? null : v;
    }

    /// <summary>Create the database if missing, then create/upgrade tables.</summary>
    public static void EnsureDatabase()
    {
        ExecMaster($"IF DB_ID(N'{Q(Name)}') IS NULL CREATE DATABASE [{Name}]");
        ApplySchema();
    }

    static void ApplySchema()
    {
        using var conn = Open();
        foreach (var batch in Schema.Batches)
        {
            using var cmd = new SqlCommand(batch, conn);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// SQL Server itself writes and reads .bak files, as its service account
    /// (e.g. NT Service\MSSQLSERVER). Give that account access to our folder.
    /// </summary>
    public static void GrantServiceAccess(string folder)
    {
        Directory.CreateDirectory(folder);
        var account = ScalarMaster(
            "SELECT TOP 1 service_account FROM sys.dm_server_services WHERE servicename LIKE N'SQL Server (%'") as string;
        if (string.IsNullOrEmpty(account)) return;
        try
        {
            var dir = new DirectoryInfo(folder);
            var acl = dir.GetAccessControl();
            var id = new NTAccount(account);
            var already = acl.GetAccessRules(true, true, typeof(NTAccount)).OfType<FileSystemAccessRule>()
                .Any(r => r.IdentityReference.Value.Equals(account, StringComparison.OrdinalIgnoreCase)
                          && r.AccessControlType == AccessControlType.Allow
                          && r.FileSystemRights.HasFlag(FileSystemRights.Modify));
            if (already) return;
            acl.AddAccessRule(new FileSystemAccessRule(id, FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            dir.SetAccessControl(acl);
        }
        catch { /* backup will report a clear error if access is still missing */ }
    }

    public static void BackupTo(string bakPath)
    {
        GrantServiceAccess(Path.GetDirectoryName(bakPath)!);
        using var c = Open();
        using var cmd = new SqlCommand($"BACKUP DATABASE [{Name}] TO DISK = @p WITH INIT, COPY_ONLY", c) { CommandTimeout = 300 };
        cmd.Parameters.AddWithValue("@p", bakPath);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Replace the WorkLog database with a .bak file (the .bak must be in a folder SQL Server can read).</summary>
    public static void RestoreFrom(string bakPath)
    {
        GrantServiceAccess(Path.GetDirectoryName(bakPath)!);

        string? dataLogical = null, logLogical = null;
        using (var c = new SqlConnection(MasterCs))
        {
            c.Open();
            using var cmd = new SqlCommand("RESTORE FILELISTONLY FROM DISK = @p", c);
            cmd.Parameters.AddWithValue("@p", bakPath);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var type = r["Type"] as string;
                if (type == "D") dataLogical ??= r["LogicalName"] as string;
                else if (type == "L") logLogical ??= r["LogicalName"] as string;
            }
        }
        if (dataLogical == null || logLogical == null)
            throw new InvalidOperationException("That file does not look like a WorkLog backup.");

        // Keep the current file locations; otherwise use the server's default data folder.
        var mdf = ScalarMaster($"SELECT physical_name FROM sys.master_files WHERE database_id = DB_ID(N'{Q(Name)}') AND type = 0") as string;
        var ldf = ScalarMaster($"SELECT physical_name FROM sys.master_files WHERE database_id = DB_ID(N'{Q(Name)}') AND type = 1") as string;
        if (mdf == null || ldf == null)
        {
            var dataDir = ScalarMaster("SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(400))") as string ?? "";
            var logDir = ScalarMaster("SELECT CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(400))") as string ?? dataDir;
            mdf = Path.Combine(dataDir, Name + ".mdf");
            ldf = Path.Combine(logDir, Name + "_log.ldf");
        }

        SqlConnection.ClearAllPools();
        try
        {
            ExecMaster($"IF DB_ID(N'{Q(Name)}') IS NOT NULL ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; " +
                       $"RESTORE DATABASE [{Name}] FROM DISK = N'{Q(bakPath)}' WITH REPLACE, " +
                       $"MOVE N'{Q(dataLogical)}' TO N'{Q(mdf)}', MOVE N'{Q(logLogical)}' TO N'{Q(ldf)}';", 600);
        }
        finally
        {
            try { ExecMaster($"IF DB_ID(N'{Q(Name)}') IS NOT NULL ALTER DATABASE [{Name}] SET MULTI_USER;"); } catch { }
        }
        ApplySchema(); // bring older backups up to the current schema
    }
}
