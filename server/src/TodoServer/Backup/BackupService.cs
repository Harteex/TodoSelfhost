using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using TodoServer.Data;
using TodoServer.Sync;

namespace TodoServer.Backup;

public sealed record BackupResult(string File, long Bytes, IReadOnlyList<string> Deleted);

/// <summary>
/// Consistent copy of the live SQLite database (SQLite online backup: safe while the server runs; writers
/// wait a moment at most). Each copy gets a new DatabaseId, so after restoring it every app does a full
/// resync instead of trusting delta tokens from the newer, lost history.
/// </summary>
public sealed partial class BackupService(IConfiguration config, IOptions<ServerOptions> options, TimeProvider time)
{
    public const string Prefix = "todo-";
    private const string StampFormat = "yyyyMMdd-HHmmss";

    [GeneratedRegex(@"^todo-(\d{8}-\d{6})\.db$")]
    private static partial Regex BackupName();

    public string ConnectionString => DataPaths.ConnectionString(config);

    public string DatabasePath => DataPaths.DatabasePath(config);

    /// <summary>Absolute path as configured; a relative one (default "backups") is relative to the database's folder.</summary>
    public string BackupDirectory => DataPaths.NextToDatabase(config,
        string.IsNullOrWhiteSpace(options.Value.BackupDirectory) ? "backups" : options.Value.BackupDirectory);

    public BackupResult Run()
    {
        var dir = BackupDirectory;
        Directory.CreateDirectory(dir);
        var now = time.GetLocalNow();
        var name = Prefix + now.ToString(StampFormat, CultureInfo.InvariantCulture) + ".db";
        var final = Path.Combine(dir, name);
        var temp = final + ".tmp";
        File.Delete(temp);

        var destination = new SqliteConnectionStringBuilder { DataSource = temp, Pooling = false }.ToString();
        try
        {
            using (var source = new SqliteConnection(ConnectionString))
            using (var target = new SqliteConnection(destination))
            {
                source.Open();
                target.Open();
                source.BackupDatabase(target);

                using (var check = target.CreateCommand())
                {
                    check.CommandText = "PRAGMA integrity_check";
                    var result = check.ExecuteScalar() as string;
                    if (result != "ok")
                        throw new InvalidOperationException($"Integrity check of the copy failed: {result}");
                }

                using var setId = target.CreateCommand();
                setId.CommandText = "INSERT OR REPLACE INTO ServerInfo (Key, Value) VALUES ($key, $value)";
                setId.Parameters.AddWithValue("$key", ServerInfo.DatabaseIdKey);
                setId.Parameters.AddWithValue("$value", SyncJson.NewId());
                setId.ExecuteNonQuery();
            }
            File.Move(temp, final, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }

        return new BackupResult(final, new FileInfo(final).Length, Prune(dir, now, name));
    }

    /// <summary>Deletes this tool's copies older than the retention period; never the one just made.</summary>
    private List<string> Prune(string dir, DateTimeOffset now, string keep)
    {
        var cutoff = now.DateTime.AddDays(-Math.Max(1, options.Value.BackupRetentionDays));
        var deleted = new List<string>();
        foreach (var path in Directory.EnumerateFiles(dir, Prefix + "*.db"))
        {
            var file = Path.GetFileName(path);
            var m = BackupName().Match(file);
            if (file == keep || !m.Success ||
                !DateTime.TryParseExact(m.Groups[1].Value, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp) ||
                stamp >= cutoff)
                continue;
            File.Delete(path);
            deleted.Add(file);
        }
        return deleted;
    }
}
