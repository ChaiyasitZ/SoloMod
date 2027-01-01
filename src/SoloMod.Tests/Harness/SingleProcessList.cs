using SoloMod.Core.Sessions;

namespace SoloMod.Tests.Harness;

/// <summary>The real process list, without the DummyGames of tests that run at the same time.</summary>
public sealed class SingleProcessList : IProcessList
{
    private readonly SharedProcessList _all = new(TimeProvider.System);

    public int ProcessId { get; set; }

    public IReadOnlyList<ProcessEntry> Find(string processName) =>
        [.. _all.Find(processName).Where(p => p.Id == ProcessId)];
}
