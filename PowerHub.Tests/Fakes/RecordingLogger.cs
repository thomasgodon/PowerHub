using Microsoft.Extensions.Logging;

namespace PowerHub.Tests.Fakes;

internal sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

/// <summary>A logger that keeps what was logged, so a test can check that something is said once.</summary>
internal class RecordingLogger : ILogger
{
    private readonly Lock _gate = new();
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    public string[] Warnings => At(LogLevel.Warning);

    public string[] Information => At(LogLevel.Information);

    public string[] Errors => At(LogLevel.Error);

    public string[] At(LogLevel level) => [.. Entries.Where(entry => entry.Level == level).Select(entry => entry.Message)];

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_gate)
        {
            _entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
        }
    }
}

internal sealed class RecordingLogger<T> : RecordingLogger, ILogger<T>;

/// <summary>Sends everything a host logs, whatever the category, to one <see cref="RecordingLogger"/>.</summary>
internal sealed class RecordingLoggerProvider(RecordingLogger log) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => log;

    public void Dispose()
    {
    }
}

/// <summary>A typed logger that writes to a shared <see cref="RecordingLogger"/>: one log for several classes.</summary>
internal sealed class SharedLogger<T>(RecordingLogger log) : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => log.Log(logLevel, eventId, state, exception, formatter);
}
