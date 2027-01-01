using System.ComponentModel;
using System.Diagnostics;

namespace SoloMod.Core.Sessions;

/// <summary>
/// The running processes, read at most about once per second no matter how many games are looked for. Searching for each
/// game separately takes several milliseconds per game.
/// </summary>
public sealed class SharedProcessList : IProcessList
{
    private const string Extension = ".exe";

    /// <summary>A little shorter than the search interval of the games, so that every search of theirs is a new one.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromMilliseconds(900);

    private readonly TimeProvider _time;
    private readonly Func<IReadOnlyList<(int Id, string Name)>> _list;
    private readonly Func<int, ProcessEntry?> _describe;
    private readonly Lock _lock = new();
    private ILookup<string, int>? _running;
    private long _readAt;

    public SharedProcessList(TimeProvider time)
        : this(time, ListProcesses, Describe)
    {
    }

    /// <param name="describe">Returns null when the process has ended.</param>
    internal SharedProcessList(
        TimeProvider time, Func<IReadOnlyList<(int Id, string Name)>> list, Func<int, ProcessEntry?> describe)
    {
        _time = time;
        _list = list;
        _describe = describe;
    }

    public IReadOnlyList<ProcessEntry> Find(string processName)
    {
        string name = processName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)
            ? processName[..^Extension.Length]
            : processName;
        return [.. GetRunning()[name].Select(_describe).OfType<ProcessEntry>()];
    }

    private static IReadOnlyList<(int Id, string Name)> ListProcesses()
    {
        Process[] processes = Process.GetProcesses();
        try
        {
            return [.. processes.Select(p => (p.Id, p.ProcessName))];
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static ProcessEntry? Describe(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return new ProcessEntry(id, Try(() => process.MainWindowHandle != 0), Try<DateTime?>(() => process.StartTime.ToUniversalTime()));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static T? Try<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            return default; // It has just ended, or Windows does not allow it.
        }
    }

    private ILookup<string, int> GetRunning()
    {
        // Whoever comes at the same time waits and then uses the same list.
        lock (_lock)
        {
            if (_running is null || _time.GetElapsedTime(_readAt) >= MaxAge)
            {
                _running = _list().ToLookup(p => p.Name, p => p.Id, StringComparer.OrdinalIgnoreCase);
                _readAt = _time.GetTimestamp();
            }

            return _running;
        }
    }
}
