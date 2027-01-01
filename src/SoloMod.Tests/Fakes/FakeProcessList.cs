using SoloMod.Core.Sessions;

namespace SoloMod.Tests.Fakes;

/// <summary>Reports the same processes for every name.</summary>
public sealed class FakeProcessList : IProcessList
{
    public IReadOnlyList<ProcessEntry> Processes { get; set; } = [];

    public Exception? Failure { get; set; }

    /// <summary>Runs after the result is fixed but before the caller gets it.</summary>
    public Action? BeforeReturn { get; set; }

    public string? RequestedName { get; private set; }

    /// <summary>Without a window unless <paramref name="withWindow"/> is the same ID.</summary>
    public void Run(int[] ids, int withWindow = 0) =>
        Processes = [.. ids.Select(id => new ProcessEntry(id, id == withWindow))];

    public IReadOnlyList<ProcessEntry> Find(string processName)
    {
        RequestedName = processName;
        IReadOnlyList<ProcessEntry> result = Failure is null ? Processes : throw Failure;
        BeforeReturn?.Invoke();
        return result;
    }
}
