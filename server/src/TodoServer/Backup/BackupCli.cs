namespace TodoServer.Backup;

/// <summary>TodoServer backup: one consistent copy of the database plus pruning (for a nightly scheduled task).</summary>
internal static class BackupCli
{
    public static int Run(IServiceProvider services)
    {
        var backup = services.GetRequiredService<BackupService>();
        try
        {
            var r = backup.Run();
            Console.WriteLine($"Backup written: {r.File} ({r.Bytes / 1024.0:0.0} KiB, integrity ok).");
            foreach (var f in r.Deleted)
                Console.WriteLine($"Deleted old backup: {f}");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Backup FAILED (database {backup.DatabasePath} -> {backup.BackupDirectory}): {e.Message}");
            return 1;
        }
    }
}
