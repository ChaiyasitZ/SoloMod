using SoloMod.Core.Memory;
using SoloMod.Core.Safety;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PatchManagerTests : IDisposable
{
    private const ulong Code = 0x10000000;
    private static readonly byte[] Original = [1, 2, 3, 4, 5];
    private static readonly byte[] Nops = [0x90, 0x90, 0x90, 0x90, 0x90];

    private readonly TempDirectory _directory = new();
    private readonly FakeProcessMemory _memory = new();
    private readonly PatchJournal _journal;
    private readonly PatchManager _patches;

    public PatchManagerTests()
    {
        _memory.AddRegion(Code, 0x1000, executable: true);
        _memory.Poke(Code + 100, Original);
        _memory.Poke(Code + 200, Original);
        _journal = new PatchJournal(_directory.File("journal.json"));
        _patches = new PatchManager(_memory, _journal);
    }

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Apply_WritesJournalBeforeCode()
    {
        IReadOnlyList<JournalEntry>? journalAtWriteTime = null;
        _memory.BeforeWriteCode = () => journalAtWriteTime = _journal.Load();

        _patches.Apply("health", [Site(100)]);

        Assert.Equal(
            [new JournalEntry(1234, _memory.StartTimeUtc, "health", Code + 100, "0102030405", "9090909090")],
            journalAtWriteTime);
        Assert.Equal(Nops, _memory.Peek(Code + 100, 5));
    }

    [Fact]
    public void Apply_JournalFails_DoesNotPatch()
    {
        string file = _directory.File("not-a-directory");
        File.WriteAllText(file, "");
        var patches = new PatchManager(_memory, new PatchJournal(Path.Combine(file, "journal.json")));

        Assert.ThrowsAny<IOException>(() => patches.Apply("health", [Site(100)]));
        Assert.Equal(Original, _memory.Peek(Code + 100, 5));
    }

    [Fact]
    public void Apply_SecondSiteFails_RollsBackFirst()
    {
        _memory.BusyCode.Add(Code + 200);

        Assert.Throws<CodeBusyException>(() => _patches.Apply("health", [Site(100), Site(200)]));

        Assert.Equal(Original, _memory.Peek(Code + 100, 5));
        Assert.Empty(_journal.Load());
        Assert.Equal(RestoreOutcome.NotApplied, _patches.Restore("health"));
    }

    [Theory]
    [InlineData(104)]
    [InlineData(96)]
    [InlineData(100)]
    public void Apply_OverlapWithActivePatch_Throws(int offset)
    {
        _patches.Apply("health", [Site(100)]);

        Assert.Throws<PatchConflictException>(() => _patches.Apply("other", [Site(offset)]));
        Assert.Single(_journal.Load());
    }

    [Fact]
    public void Apply_AdjacentPatches_AreAllowed()
    {
        _memory.Poke(Code + 105, Original);
        _patches.Apply("health", [Site(100)]);

        _patches.Apply("other", [Site(105)]);

        Assert.Equal(Nops, _memory.Peek(Code + 105, 5));
    }

    [Fact]
    public void Apply_OverlapInsideOnePatch_Throws() =>
        Assert.Throws<PatchConflictException>(() => _patches.Apply("health", [Site(100), Site(102)]));

    [Fact]
    public void Apply_SameCheatTwice_Throws()
    {
        _patches.Apply("health", [Site(100)]);

        Assert.Throws<PatchConflictException>(() => _patches.Apply("health", [Site(200)]));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 4)]
    public void Apply_InvalidLengths_ThrowsBeforeTheJournal(int originalLength, int replacementLength)
    {
        var site = new PatchSite((nuint)Code + 100, Original[..originalLength], Nops[..replacementLength]);

        Assert.Throws<ArgumentException>(() => _patches.Apply("health", [site]));
        Assert.Empty(_journal.Load());
        Assert.Equal(RestoreOutcome.NotApplied, _patches.Restore("health"));
    }

    [Fact]
    public void Restore_PutsBytesBackAndForgetsThePatch()
    {
        _patches.Apply("health", [Site(100), Site(200)]);

        Assert.Equal(RestoreOutcome.Restored, _patches.Restore("health"));

        Assert.Equal(Original, _memory.Peek(Code + 100, 5));
        Assert.Equal(Original, _memory.Peek(Code + 200, 5));
        Assert.Empty(_journal.Load());
        Assert.Equal(RestoreOutcome.NotApplied, _patches.Restore("health"));
    }

    [Fact]
    public void Restore_ForeignBytes_ReportsConflictAndDoesNotWrite()
    {
        _patches.Apply("health", [Site(100)]);
        _memory.Poke(Code + 102, 0xAB);

        Assert.Equal(RestoreOutcome.Conflict, _patches.Restore("health"));

        Assert.Equal([0x90, 0x90, 0xAB, 0x90, 0x90], _memory.Peek(Code + 100, 5));
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public void Restore_GateClosed_KeepsPatchAndJournal()
    {
        _patches.Apply("health", [Site(100)]);
        _memory.Gate = GuardStatus.Blocked;

        Assert.Equal(RestoreOutcome.Blocked, _patches.Restore("health"));

        Assert.Equal(Nops, _memory.Peek(Code + 100, 5));
        Assert.Single(_journal.Load());
    }

    [Fact]
    public void Restore_CodeBusy_CanBeRetried()
    {
        _patches.Apply("health", [Site(100)]);
        _memory.BusyCode.Add(Code + 100);
        Assert.Equal(RestoreOutcome.Failed, _patches.Restore("health"));
        Assert.Single(_journal.Load());

        _memory.BusyCode.Clear();

        Assert.Equal(RestoreOutcome.Restored, _patches.Restore("health"));
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public void Restore_GameIsClosing_ReportsTargetExited()
    {
        _patches.Apply("health", [Site(100)]);
        _memory.IsClosing = true;

        Assert.Equal(RestoreOutcome.TargetExited, _patches.Restore("health"));
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public void Restore_GameStartsClosingDuringTheWrite_ReportsTargetExited()
    {
        _patches.Apply("health", [Site(100)]);
        _memory.BeforeWriteCode = () => _memory.IsClosing = true;

        Assert.Equal(RestoreOutcome.TargetExited, _patches.Restore("health"));
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public void Restore_ModuleUnloaded_ReportsConflict()
    {
        _memory.Modules = [new ModuleInfo("game.exe", 0x400000, 0x1000)];
        _patches.Apply("health", [Site(100)]);
        _memory.RemoveRegion(Code);

        Assert.Equal(RestoreOutcome.Conflict, _patches.Restore("health"));
    }

    [Fact]
    public void Restore_MixedSites_ReportsTheWorstOutcome()
    {
        _patches.Apply("health", [Site(100), Site(200)]);
        _memory.Poke(Code + 100, Original);
        _memory.Poke(Code + 200, 0xAB);

        Assert.Equal(RestoreOutcome.Conflict, _patches.Restore("health"));
    }

    [Fact]
    public void RestoreAll_ReportsEveryCheat()
    {
        _patches.Apply("a", [Site(100)]);
        _patches.Apply("b", [Site(200)]);
        _memory.Poke(Code + 200, Original);

        IReadOnlyDictionary<string, RestoreOutcome> outcomes = _patches.RestoreAll();

        Assert.Equal(2, outcomes.Count);
        Assert.Equal(RestoreOutcome.Restored, outcomes["a"]);
        Assert.Equal(RestoreOutcome.AlreadyOriginal, outcomes["b"]);
    }

    [Fact]
    public void Recover_RestoresPatchOfAnEarlierRun()
    {
        _patches.Apply("health", [Site(100)]);

        Assert.Equal([RestoreOutcome.Restored], Recover(_ => _memory));

        Assert.Equal(Original, _memory.Peek(Code + 100, 5));
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public void Recover_PidReused_DoesNotWrite()
    {
        _patches.Apply("health", [Site(100)]);
        int writes = _memory.CodeWriteCount;
        _memory.StartTimeUtc = _memory.StartTimeUtc.AddTicks(1);

        Assert.Equal([RestoreOutcome.TargetExited], Recover(_ => _memory));

        Assert.Equal(writes, _memory.CodeWriteCount);
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public void Recover_ProcessGone_DropsEntry()
    {
        _patches.Apply("health", [Site(100)]);

        Assert.Equal([RestoreOutcome.TargetExited], Recover(_ => null));
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public void Recover_AccessDenied_KeepsEntry()
    {
        _patches.Apply("health", [Site(100)]);

        Assert.Equal([RestoreOutcome.Blocked], Recover(pid => throw new ProcessAccessDeniedException(pid)));
        Assert.Single(_journal.Load());
    }

    [Fact]
    public void Recover_Blocked_KeepsEntry()
    {
        _patches.Apply("health", [Site(100)]);
        _memory.Gate = GuardStatus.Blocked;

        Assert.Equal([RestoreOutcome.Blocked], Recover(_ => _memory));
        Assert.Single(_journal.Load());
    }

    private static PatchSite Site(int offset) => new((nuint)Code + (nuint)offset, Original, Nops);

    private IEnumerable<RestoreOutcome> Recover(Func<int, IProcessMemory?> open) =>
        CrashRecovery.Recover(_journal, open).Select(r => r.Outcome);
}
