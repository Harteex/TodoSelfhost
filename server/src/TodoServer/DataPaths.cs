using Microsoft.Data.Sqlite;

namespace TodoServer;

/// <summary>Paths derived from the database location (backups, logs live next to the data by default).</summary>
public static class DataPaths
{
    public static string ConnectionString(IConfiguration config) =>
        config.GetConnectionString("Default") ?? "Data Source=todo.db";

    public static string DatabasePath(IConfiguration config) =>
        Path.GetFullPath(new SqliteConnectionStringBuilder(ConnectionString(config)).DataSource);

    /// <summary>An absolute path as is; a relative one relative to the database's folder (not the working
    /// directory: a scheduled task runs in System32, IIS somewhere else again).</summary>
    public static string NextToDatabase(IConfiguration config, string path) =>
        Path.GetFullPath(path, Path.GetDirectoryName(DatabasePath(config))!);
}
