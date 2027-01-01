namespace SoloMod.Core.Sessions;

/// <param name="StartTimeUtc">
/// Tells two processes apart that got the same ID one after the other. Null when Windows does not allow reading it.
/// </param>
public sealed record ProcessEntry(int Id, bool HasMainWindow, DateTime? StartTimeUtc)
{
    public bool IsSameProcess(ProcessEntry other) =>
        Id == other.Id && (StartTimeUtc is null || other.StartTimeUtc is null || StartTimeUtc == other.StartTimeUtc);
}

public interface IProcessList
{
    /// <param name="processName">A file name, with or without ".exe". Case does not matter.</param>
    IReadOnlyList<ProcessEntry> Find(string processName);
}
