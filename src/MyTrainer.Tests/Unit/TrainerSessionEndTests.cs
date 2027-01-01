using MyTrainer.Core.Memory;
using MyTrainer.Core.Safety;
using MyTrainer.Core.Sessions;
using MyTrainer.Tests.Fakes;
using MyTrainer.Tests.Harness;

namespace MyTrainer.Tests.Unit;

/// <summary>Ends sessions in awkward moments that cannot be produced on demand with a real process.</summary>
[Trait("Category", "Unit")]
public sealed class TrainerSessionEndTests : IDisposable
{
    private const ulong Module = 0x10000000;
    private static readonly byte[] Original = [1, 2, 3, 4, 5];
    private static readonly byte[] Nops = [0x90, 0x90, 0x90, 0x90, 0x90];
    private static readonly PointerPath Gold = new("game.exe", 0x800, []);

    private readonly TempDirectory _directory = new();
    private readonly FakeProcessNameSource _processes = new();
    private readonly FakeProcessMemory _memory = new();
    private readonly AntiCheatMonitor _monitor;
    private readonly PatchJournal _journal;
    private readonly TrainerSession _session;
    private readonly List<SessionState> _states = [];

    public TrainerSessionEndTests()
    {
        _memory.AddRegion(Module, 0x1000, executable: true);
        _memory.Poke(Module + 0x100, Original);
        _memory.Modules = [new ModuleInfo("game.exe", (nuint)Module, 0x1000)];
        _monitor = new AntiCheatMonitor(new AntiCheatGuard(_processes), () => [], new FakeTimeProvider());
        _memory.WriteGate = _monitor;
        _monitor.CheckNow();
        _journal = new PatchJournal(_directory.File("journal.json"));
        _session = new TrainerSession(
            _memory, _monitor, new SessionOptions(_directory.File("journal.json")) { FreezeInterval = TimeSpan.FromMilliseconds(1) });
        _session.StateChanged += (_, state) => _states.Add(state);
    }

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task ThrowingFreezeHandler_StopsNeitherFreezingNorRestoring()
    {
        await EnablePatchAsync();
        bool thrown = false;
        _session.FreezeStateChanged += (_, _) =>
        {
            thrown = true;
            throw new InvalidOperationException("UI bug");
        };
        _session.StartFreeze("gold", Gold, GameValue.FromInt32(500));
        Assert.True(SpinWait.SpinUntil(() => thrown, TimeSpan.FromSeconds(2)));

        _memory.Poke(Module + 0x800, 0, 0, 0, 0);
        Assert.True(SpinWait.SpinUntil(
            () => BitConverter.ToInt32(_memory.Peek(Module + 0x800, 4)) == 500, TimeSpan.FromSeconds(2)));

        await _session.DisposeAsync();
        AssertRestored();
    }

    [Fact]
    public async Task Close_CodeBusyAtFirst_RetriesUntilRestored()
    {
        await EnablePatchAsync();
        int attempts = 0;
        _memory.BusyCode.Add(Module + 0x100);
        _memory.BeforeWriteCode = () =>
        {
            if (++attempts == 3)
            {
                _memory.BusyCode.Clear();
            }
        };

        await _session.DisposeAsync();

        AssertRestored();
    }

    [Fact]
    public async Task Close_AfterATemporaryCheckFailure_ChecksAgainAndRestores()
    {
        await EnablePatchAsync();
        _processes.Failure = new InvalidOperationException();
        _monitor.CheckNow();
        _processes.Failure = null;

        await _session.DisposeAsync();

        AssertRestored();
    }

    [Fact]
    public async Task Close_ChecksKeepFailing_ReportsThePatchThatIsLeft()
    {
        await EnablePatchAsync();
        _processes.Failure = new InvalidOperationException();
        _monitor.CheckNow();

        await _session.DisposeAsync();

        AssertLeftPatched();
    }

    [Fact]
    public async Task Close_AntiCheatJustStarted_LeavesTheGameAlone()
    {
        await EnablePatchAsync();
        _processes.Add("BEService.exe");

        await _session.DisposeAsync();

        AssertLeftPatched();
    }

    [Fact]
    public async Task Values_ModulesNotListed_AreUnreadable()
    {
        _memory.Modules = [];

        Assert.Equal(PointerStatus.Unreadable, _session.SetValue(Gold, GameValue.FromInt32(1)));
        Assert.Equal((PointerStatus.Unreadable, null), _session.ReadValue(Gold, GameValueType.Int32));

        await _session.DisposeAsync();

        Assert.Equal(PointerStatus.SessionEnded, _session.SetValue(Gold, GameValue.FromInt32(1)));
        Assert.Equal((PointerStatus.SessionEnded, null), _session.ReadValue(Gold, GameValueType.Int32));
    }

    private Task EnablePatchAsync() => _session.EnablePatchAsync(
        new PatchDefinition("health", "game.exe", AobPattern.Parse("01 02 03 04 05"), 1, 0, Original, Nops),
        CancellationToken.None);

    private void AssertRestored()
    {
        Assert.Equal(Original, _memory.Peek(Module + 0x100, 5));
        Assert.Empty(_session.ActivePatches);
        Assert.Empty(_journal.Load());
        Assert.Equal([SessionState.Closed], _states);
    }

    private void AssertLeftPatched()
    {
        Assert.Equal(Nops, _memory.Peek(Module + 0x100, 5));
        Assert.Equal(["health"], _session.ActivePatches);
        Assert.Single(_journal.Load());
        Assert.Equal([SessionState.Closed], _states);
    }
}