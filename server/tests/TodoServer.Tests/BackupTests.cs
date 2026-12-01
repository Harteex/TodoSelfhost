using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using TodoServer.Backup;
using TodoServer.Data;

namespace TodoServer.Tests;

public sealed class BackupTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"todoserver-backups-{Guid.NewGuid():N}");
    private readonly TestServer _server;
    private Device _phone = null!;

    public BackupTests() =>
        _server = new TestServer(new Dictionary<string, string>
        {
            ["Todo:BackupDirectory"] = _dir,
            ["Todo:BackupRetentionDays"] = "30",
        });

    public async ValueTask InitializeAsync()
    {
        await _server.CreateUserAsync();
        _phone = await Device.SignInAsync(_server, "aaaaaaaaaaaaaaaa");
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private BackupService Backup => _server.Services.GetRequiredService<BackupService>();

    private string LiveDatabaseId()
    {
        using var scope = _server.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<TodoDbContext>().ServerInfo.Single(s => s.Key == ServerInfo.DatabaseIdKey).Value;
    }

    private static string Query(string file, string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
    }

    [Fact]
    public async Task Backup_is_a_consistent_copy_with_its_own_database_id()
    {
        await _phone.PostAsync("taskfolders", new { Name = "Groceries" });
        var token = (await _phone.OkAsync(HttpMethod.Get, "taskfolders"))["DeltaLink"]!.GetValue<string>();
        Assert.Contains($"deltatoken={LiveDatabaseId()}.", token);

        var r = Backup.Run();

        Assert.True(File.Exists(r.File));
        Assert.Equal(_dir, Path.GetDirectoryName(r.File));
        Assert.Matches(@"todo-\d{8}-\d{6}\.db$", r.File);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.Equal("ok", Query(r.File, "PRAGMA integrity_check"));
        Assert.Equal("2", Query(r.File, "SELECT COUNT(*) FROM Items WHERE Kind = 1")); // Tasks + Groceries
        Assert.Equal("1", Query(r.File, "SELECT COUNT(*) FROM Users"));
        var copyId = Query(r.File, "SELECT Value FROM ServerInfo WHERE Key = 'DatabaseId'");
        Assert.NotEqual(LiveDatabaseId(), copyId);

        // the live server is unaffected
        await _phone.PostAsync("taskfolders", new { Name = "After backup" });
    }

    [Fact]
    public void Old_backups_are_pruned_but_other_files_kept()
    {
        Directory.CreateDirectory(_dir);
        var now = _server.Clock.GetLocalNow().DateTime;
        string Make(string name) { var p = Path.Combine(_dir, name); File.WriteAllText(p, "x"); return p; }
        var old = Make($"todo-{now.AddDays(-40):yyyyMMdd-HHmmss}.db");
        var recent = Make($"todo-{now.AddDays(-3):yyyyMMdd-HHmmss}.db");
        var other = Make("todo-manual-copy.db");
        var unrelated = Make("notes.txt");

        var r = Backup.Run();

        Assert.False(File.Exists(old));
        Assert.Equal([Path.GetFileName(old)], r.Deleted);
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(r.File));
    }

    [Theory]
    [InlineData(null, "backups")]
    [InlineData("nightly", "nightly")]
    public async Task Relative_backup_directory_is_next_to_the_database(string? configured, string expected)
    {
        var settings = new Dictionary<string, string>();
        if (configured is not null)
            settings["Todo:BackupDirectory"] = configured;
        await using var server = new TestServer(settings);
        var backup = server.Services.GetRequiredService<BackupService>();
        Assert.Equal(Path.Combine(Path.GetDirectoryName(backup.DatabasePath)!, expected), backup.BackupDirectory);
    }

    [Fact]
    public async Task After_a_restore_apps_are_told_to_resync()
    {
        await _phone.SyncFoldersAsync();

        // A restored backup has another DatabaseId (each copy gets a new one).
        using (var scope = _server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoDbContext>();
            db.ServerInfo.Single(s => s.Key == ServerInfo.DatabaseIdKey).Value = "restoredcopy";
            await db.SaveChangesAsync();
        }

        var link = (await _phone.OkAsync(HttpMethod.Get, "taskfolders"))["DeltaLink"]!.GetValue<string>();
        Assert.Contains("deltatoken=restoredcopy.", link);
        var stale = link.Replace("restoredcopy.", "oldid.", StringComparison.Ordinal);
        var (status, err) = await _phone.SendAsync(HttpMethod.Get, stale);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("SyncStateNotFound", err!["error"]!["code"]!.GetValue<string>());
    }
}
