using System.Diagnostics;

namespace SoloMod.Core.Diagnostics;

public enum LogLevel
{
    Info,
    Warning,
    Error,
}

public sealed record LogEntry(DateTimeOffset Time, LogLevel Level, string Message);

/// <summary>What the trainer did and why something failed, for the user to read. Can be used from any thread.</summary>
public sealed class ActivityLog(TimeProvider time)
{
    private const int Capacity = 500;

    private readonly Lock _lock = new();
    private readonly Queue<LogEntry> _entries = new();

    /// <summary>Raised on the thread that wrote the entry.</summary>
    public event Action<LogEntry>? Written;

    /// <summary>The latest entries, oldest first.</summary>
    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries];
            }
        }
    }

    public void Write(LogLevel level, string message)
    {
        var entry = new LogEntry(time.GetUtcNow(), level, message);
        lock (_lock)
        {
            if (_entries.Count == Capacity)
            {
                _entries.Dequeue();
            }

            _entries.Enqueue(entry);
        }

        try
        {
            Written?.Invoke(entry);
        }
        catch (Exception error)
        {
            Trace.TraceError($"A log handler failed: {error}"); // Writing to the log must never break the caller.
        }
    }
}
