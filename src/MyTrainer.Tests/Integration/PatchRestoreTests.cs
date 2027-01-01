using MyTrainer.Core.Memory;
using MyTrainer.Tests.Fakes;
using MyTrainer.Tests.Harness;

namespace MyTrainer.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class PatchRestoreTests : DummyGameTestBase
{
    private static readonly byte[] Store = [0xF3, 0x0F, 0x11, 0x41, 0x20];
    private static readonly byte[] Nops = [0x90, 0x90, 0x90, 0x90, 0x90];

    private readonly TempDirectory _directory = new();
    private readonly PatchJournal _journal;
    private readonly PatchManager _patches;

    public PatchRestoreTests()
    {
        _journal = new PatchJournal(_directory.File("journal.json"));
        _patches = new PatchManager(Memory, _journal);
    }

    private PatchSite Site => new(DamageCode + 9, Store, Nops);

    public override void Dispose()
    {
        base.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void PatchThenRestore_BytesAndBehaviourReturn()
    {
        byte[] before = Read(DamageCode, 15);

        _patches.Apply("health", [Site]);
        Assert.Equal(100f, Game.Send("damage 10").Hp);

        Assert.Equal(RestoreOutcome.Restored, _patches.Restore("health"));
        Assert.Equal(before, Read(DamageCode, 15));
        Assert.Equal(90f, Game.Send("damage 10").Hp);
    }

    [Fact]
    public void Restore_AfterExit_ReturnsTargetExited()
    {
        _patches.Apply("health", [Site]);
        Game.Exit();

        Assert.Equal(RestoreOutcome.TargetExited, _patches.Restore("health"));
        Assert.Empty(_journal.Load());
    }

    /// <summary>A killed trainer leaves exactly this behind: a patched game and the journal file.</summary>
    [Fact]
    public void Recover_AfterAbandonedSession_RestoresBytes()
    {
        _patches.Apply("health", [Site]);

        var results = CrashRecovery.Recover(
            new PatchJournal(_directory.File("journal.json")), pid => ProcessMemory.Open(pid, Gate));

        Assert.Equal(RestoreOutcome.Restored, Assert.Single(results).Outcome);
        Assert.Equal(90f, Game.Send("damage 10").Hp);
    }

    [Fact]
    public void Recover_WithAntiCheatRunning_LeavesTheGameAlone()
    {
        _patches.Apply("health", [Site]);

        var blocked = CrashRecovery.Recover(_journal, new FakeProcessNameSource("vgc.exe"));
        Assert.Equal(RestoreOutcome.Blocked, Assert.Single(blocked).Outcome);
        Assert.Equal(Nops, Read(Site.Address, 5));

        var restored = CrashRecovery.Recover(_journal, new FakeProcessNameSource());
        Assert.Equal(RestoreOutcome.Restored, Assert.Single(restored).Outcome);
        Assert.Equal(Store, Read(Site.Address, 5));
    }

    [Fact]
    public void Recover_AfterGameClosed_DropsEntry()
    {
        _patches.Apply("health", [Site]);
        Memory.Dispose();
        Game.Exit();
        Game.Dispose();

        var results = CrashRecovery.Recover(_journal, pid => ProcessMemory.Open(pid, Gate));

        Assert.Equal(RestoreOutcome.TargetExited, Assert.Single(results).Outcome);
        Assert.Empty(_journal.Load());
    }
}
