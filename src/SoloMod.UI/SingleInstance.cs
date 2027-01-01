using System.Diagnostics;
using SoloMod.Core.Sessions;

namespace SoloMod.UI;

/// <summary>Two instances would fight over the same games, hotkeys and journal.</summary>
internal sealed class SingleInstance : IDisposable
{
    public const string AppName = @"Local\SoloMod";

    private readonly Mutex _mutex;

    private SingleInstance(Mutex mutex) => _mutex = mutex;

    /// <summary>Returns null when there is another instance. Windows frees the name even after a crash.</summary>
    public static SingleInstance? TryAcquire(string name)
    {
        try
        {
            // Only the existence counts. Owning it would bind it to this thread.
            var mutex = new Mutex(initiallyOwned: false, name, out bool isNew);
            if (isNew)
            {
                return new SingleInstance(mutex);
            }

            mutex.Dispose();
            return null;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return null; // It belongs to an instance with other rights.
        }
    }

    /// <summary>Returns false when the window of the other instance was not found or cannot be shown.</summary>
    public static bool TryShowOther()
    {
        using var current = Process.GetCurrentProcess();
        bool shown = false;
        foreach (Process process in Process.GetProcessesByName(current.ProcessName))
        {
            using (process)
            {
                shown |= process.Id != current.Id && process.SessionId == current.SessionId &&
                         ProgramWindow.TryBringToFront(process);
            }
        }

        return shown;
    }

    public void Dispose() => _mutex.Dispose();
}
