using MyTrainer.Core.Memory;
using MyTrainer.Core.Safety;
using MyTrainer.Core.Sessions;
using MyTrainer.Tests.Fakes;
using MyTrainer.Tests.Harness;

namespace MyTrainer.Tests.Integration;

/// <summary>The inherited Memory is a second, independent handle used to check what the session really did.</summary>
[Trait("Category", "Integration")]
public sealed class TrainerSessionTests : DummyGameTestBase
{
    private const string DamagePattern = "F3 0F 10 41 ?? F3 0F 5C C1 F3 0F 11 41 ?? C3";
    private const string DuplicatePattern = "48 B8 EF BE AD DE 0D F0 AD BA C3";
    private static readonly byte[] Store = [0xF3, 0x0F, 0x11, 0x41, 0x20];
    private static readonly byte[] Nops = [0x90, 0x90, 0x90, 0x90, 0x90];
    private static readonly PatchDefinition NoDamage =
        new("no_damage", DummyPaths.ModuleName, AobPattern.Parse(DamagePattern), 1, 9, Store, Nops);

    private readonly TempDirectory _directory = new();
    private readonly FakeProcessNameSource _processes = new();
    private readonly PatchJournal _journal;

    public TrainerSessionTests() => _journal = new PatchJournal(JournalPath);

    private string JournalPath => _directory.File("journal.json");

    public override void Dispose()
    {
        base.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task Attach_WithoutConsent_Throws() =>
        await Assert.ThrowsAsync<ConsentRequiredException>(() => AttachAsync(confirmed: false));

    [Fact]
    public async Task Attach_AntiCheatRunning_Throws()
    {
        _processes.Add("EasyAntiCheat.exe");

        var error = await Assert.ThrowsAsync<WriteBlockedException>(() => AttachAsync());

        Assert.Equal(GuardStatus.Blocked, error.Status);
    }

    [Fact]
    public async Task Attach_UnknownModule_TimesOut() =>
        await Assert.ThrowsAsync<ModuleNotFoundException>(() => AttachAsync(module: "missing.dll"));

    [Fact]
    public async Task Attach_GameAlreadyClosed_Throws()
    {
        Game.Exit();

        await Assert.ThrowsAsync<ProcessNotFoundException>(() => AttachAsync());
    }

    [Fact]
    public async Task SetAndReadValue()
    {
        await using TrainerSession session = await AttachAsync();

        Assert.Equal(PointerStatus.Ok, session.SetValue(Paths.Gold, GameValue.FromInt32(4321)));

        Assert.Equal(4321, Game.Status().Gold);
        Assert.Equal(
            (PointerStatus.Ok, GameValue.FromInt32(4321)), session.ReadValue(Paths.Gold, GameValueType.Int32));

        Game.Send("unload");
        Assert.Equal(PointerStatus.NullPointer, session.SetValue(Paths.Gold, GameValue.FromInt32(1)));
        Assert.Equal((PointerStatus.NullPointer, null), session.ReadValue(Paths.Gold, GameValueType.Int32));
    }

    [Fact]
    public async Task EnableAndDisablePatch_TogglesDamage()
    {
        await using TrainerSession session = await AttachAsync();

        await session.EnablePatchAsync(NoDamage, CancellationToken.None);
        Assert.Equal(100f, Game.Send("damage 10").Hp);

        Assert.Equal(RestoreOutcome.Restored, session.DisablePatch(NoDamage.Id));
        Assert.Equal(90f, Game.Send("damage 10").Hp);
    }

    [Theory]
    [InlineData("DE C0 AD DE 13 37 13 37 C0 FF EE", 0)]
    [InlineData(DuplicatePattern, 2)]
    public async Task EnablePatch_WrongNumberOfMatches_Throws(string pattern, int found)
    {
        await using TrainerSession session = await AttachAsync();
        PatchDefinition patch = NoDamage with { Pattern = AobPattern.Parse(pattern) };

        var error = await Assert.ThrowsAsync<PatternMatchException>(
            () => session.EnablePatchAsync(patch, CancellationToken.None));

        Assert.Equal(1, error.Expected);
        Assert.Equal(found, error.Found);
    }

    [Fact]
    public async Task EnablePatch_ExpectedTwo_PatchesAndRestoresBoth()
    {
        await using TrainerSession session = await AttachAsync();
        var patch = new PatchDefinition(
            "both", DummyPaths.ModuleName, AobPattern.Parse(DuplicatePattern), 2, 10, [0xC3], [0xCC]);

        await session.EnablePatchAsync(patch, CancellationToken.None);
        Assert.All(Info.DuplicateRvas, rva => Assert.Equal([0xCC], Read(Info.ModuleBase + rva + 10, 1)));

        Assert.Equal(RestoreOutcome.Restored, session.DisablePatch("both"));
        Assert.All(Info.DuplicateRvas, rva => Assert.Equal([0xC3], Read(Info.ModuleBase + rva + 10, 1)));
    }

    [Fact]
    public async Task EnablePatch_WrongExpectedBytes_DoesNotPatch()
    {
        await using TrainerSession session = await AttachAsync();
        PatchDefinition patch = NoDamage with { ExpectedBytes = [1, 2, 3, 4, 5] };

        await Assert.ThrowsAsync<CodeMismatchException>(() => session.EnablePatchAsync(patch, CancellationToken.None));

        Assert.Equal(Store, Read(DamageCode + 9, 5));
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public async Task Dispose_StopsFreezeAndRestoresPatches()
    {
        TrainerSession session = await AttachAsync();
        await session.EnablePatchAsync(NoDamage, CancellationToken.None);
        session.StartFreeze("gold", Paths.Gold, GameValue.FromInt32(9999));
        WaitFor(() => Game.Status().Gold == 9999);

        await session.DisposeAsync();
        await session.DisposeAsync();

        Assert.Equal(SessionState.Closed, session.State);
        Assert.Equal(Store, Read(DamageCode + 9, 5));
        Assert.Empty(_journal.Load());
        Assert.Equal(90f, Game.Send("damage 10").Hp);
        Game.Send("spend 99");
        await Task.Delay(200);
        Assert.Equal(9900, Game.Status().Gold);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => session.EnablePatchAsync(NoDamage, CancellationToken.None));
    }

    [Fact]
    public async Task StopFreeze_LetsTheValueChangeAgain()
    {
        await using TrainerSession session = await AttachAsync();
        session.StartFreeze("gold", Paths.Gold, GameValue.FromInt32(9999));
        WaitFor(() => Game.Status().Gold == 9999);

        Assert.True(session.StopFreeze("gold"));

        Game.Send("spend 99");
        await Task.Delay(200);
        Assert.Equal(9900, Game.Status().Gold);
    }

    [Fact]
    public async Task AntiCheatAppearsLater_BlocksAllWrites()
    {
        await using (TrainerSession session = await AttachAsync())
        {
            var states = new List<SessionState>();
            session.StateChanged += (_, state) => states.Add(state);
            await session.EnablePatchAsync(NoDamage, CancellationToken.None);
            session.StartFreeze("gold", Paths.Gold, GameValue.FromInt32(9999));
            WaitFor(() => Game.Status().Gold == 9999);

            _processes.Add("BEService.exe");
            WaitFor(() => states.Count > 0);

            Assert.Equal([SessionState.Blocked], states);
            Assert.Equal(RestoreOutcome.Blocked, session.DisablePatch(NoDamage.Id));
            Assert.Equal(PointerStatus.SessionEnded, session.SetValue(Paths.Gold, GameValue.FromInt32(1)));
            Assert.Equal([NoDamage.Id], session.ActivePatches);
            Game.Send("spend 99");
            await Task.Delay(200);
            Assert.Equal(9900, Game.Status().Gold);
        }

        // Not even closing the session may touch the game. The journal keeps the patch for later.
        Assert.Equal(Nops, Read(DamageCode + 9, 5));
        Assert.Single(_journal.Load());
    }

    [Fact]
    public async Task GameExits_StateBecomesExited()
    {
        await using TrainerSession session = await AttachAsync();
        await session.EnablePatchAsync(NoDamage, CancellationToken.None);

        Game.Exit();

        // A UI keeps polling values while the game closes, so that must never throw.
        WaitFor(() => session.ReadValue(Paths.Gold, GameValueType.Int32).Status == PointerStatus.SessionEnded);
        Assert.Equal(SessionState.Exited, session.State);
        WaitFor(() => _journal.Load().Count == 0);
    }

    private static void WaitFor(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(2)));

    private Task<TrainerSession> AttachAsync(bool confirmed = true, string module = DummyPaths.ModuleName) =>
        TrainerSession.AttachAsync(
            new AttachRequest(Game.ProcessId, module, confirmed),
            new SessionOptions(JournalPath) { ProcessNames = _processes, ModuleTimeout = TimeSpan.FromMilliseconds(500) },
            CancellationToken.None);
}
