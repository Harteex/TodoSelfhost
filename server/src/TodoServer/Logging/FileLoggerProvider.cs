using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TodoServer.Logging;

/// <summary>
/// Minimal daily log file: &lt;directory&gt;/todo-yyyyMMdd.log, one line per entry (+ exception), files older
/// than the retention are deleted when a new day's file starts. Levels come from the normal logging
/// configuration ("Logging:File:LogLevel:..."; provider alias "File").
/// </summary>
[ProviderAlias("File")]
public sealed partial class FileLoggerProvider(string directory, int retentionDays, TimeProvider time) : ILoggerProvider
{
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();
    private readonly Lock _lock = new();
    private StreamWriter? _writer;
    private DateOnly _day;

    public string Directory { get; } = directory;

    [GeneratedRegex(@"^todo-(\d{8})\.log$")]
    private static partial Regex LogName();

    public ILogger CreateLogger(string categoryName) => _loggers.GetOrAdd(categoryName, c => new FileLogger(this, c));

    internal void Write(string category, LogLevel level, string message, Exception? exception)
    {
        var now = time.GetLocalNow();
        var sb = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(' ').Append(Level(level)).Append(' ').Append(category).Append(": ").Append(message);
        if (exception is not null)
            sb.AppendLine().Append(exception);
        lock (_lock)
        {
            try
            {
                var day = DateOnly.FromDateTime(now.DateTime);
                if (_writer is null || day != _day)
                {
                    _writer?.Dispose();
                    System.IO.Directory.CreateDirectory(Directory);
                    var path = Path.Combine(Directory, $"todo-{day:yyyyMMdd}.log");
                    _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete),
                        new UTF8Encoding(false)) { AutoFlush = true };
                    _day = day;
                    Prune(day);
                }
                _writer.WriteLine(sb.ToString());
            }
            catch (IOException)
            {
                // Never let logging take the server down (disk full, folder not writable, ...).
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private void Prune(DateOnly today)
    {
        var cutoff = today.AddDays(-Math.Max(1, retentionDays));
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "todo-*.log"))
        {
            var m = LogName().Match(Path.GetFileName(path));
            if (m.Success && DateOnly.TryParseExact(m.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d < cutoff)
                File.Delete(path);
        }
    }

    private static string Level(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO ",
        LogLevel.Warning => "WARN ",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "CRIT ",
        _ => "     ",
    };

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                provider.Write(category, logLevel, formatter(state, exception), exception);
        }
    }
}
