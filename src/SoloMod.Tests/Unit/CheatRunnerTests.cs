using System.Collections.Concurrent;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Safety;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;

namespace SoloMod.Tests.Unit;

/// <summary>Moments that a real process does not produce on demand.</summary>
[Trait("Category", "Unit")]
public sealed class CheatRunnerTests : IAsyncLifetime
{
    private const ulong Code = FakeGame.Base + 0x100;
    private static readonly byte[] Original = [1, 2, 3, 4, 5];
    private static readonly byte[] Nops = [0x90, 0x90, 0x90, 0x90, 0x90];
    private static readonly ValueRange Range =
        new(GameValue.FromInt32(5), GameValue.FromInt32(0), GameValue.FromInt32(10), null);

    private static readonly GameProfile Profile = new("game", "Game", "1", null, FakeGame.ModuleName, FakeGame.ModuleName,
    [
        new PatchCheat("health", "Health", null, new PatchDefinition(
            "health", FakeGame.ModuleName, AobPattern.Parse("01 02 03 04 05"), 1, 0, Original, Nops)),
        new AobPointerCheat("gold", "Gold", null, ValueMode.Set, Range, new AobPointerDefinition(
            FakeGame.ModuleName, AobPattern.Parse("48 8B 05 ?? ?? ?? ?? 48 85 C0"), 3, 7, [])),
        new PointerCheat(
            "stamina", "Stamina", null, ValueMode.Freeze, Range, new PointerPath(FakeGame.ModuleName, 0x900, [])),
    ]);

    private readonly FakeGame _game = new();
    private readonly ActivityLog _log = new(TimeProvider.System);
    private readonly CheatRunner _cheats;

    public CheatRunnerTests()
    {
        _game.Memory.Poke(Code, Original);

        // Refers to +0x800.
        _game.Memory.Poke(FakeGame.Base + 0x200, 0x48, 0x8B, 0x05, 0xF9, 0x05, 0, 0, 0x48, 0x85, 0xC0);
        _cheats = new CheatRunner(_game.Session, Profile, _log);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _game.Session.DisposeAsync();
        _game.Dispose();
    }

    [Fact]
    public async Task Patch_ThatCannotBeUndone_StaysActive()
    {
        await EnableAsync("health");
        _game.Memory.BusyCode.Add(Code);

        Assert.False(_cheats.Disable("health"));
        Assert.Equal(["health"], _cheats.DisableAll());
        Assert.Equal(["health"], _cheats.ActiveCheats);
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("Health"));

        _game.Memory.BusyCode.Clear();
        Assert.True(_cheats.Disable("health"));
        Assert.Empty(_cheats.ActiveCheats);
    }

    [Fact]
    public async Task Patch_EnabledTwiceAtOnce_IsAppliedOnce()
    {
        await Task.WhenAll(EnableAsync("health"), EnableAsync("health"), EnableAsync("health"));

        Assert.Equal(1, _game.Memory.CodeWriteCount);
        Assert.DoesNotContain(_log.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task AobPointer_IsSearchedOnlyOnce()
    {
        Assert.Equal(PointerStatus.Ok, await _cheats.SetAsync("gold", GameValue.FromInt32(7), CancellationToken.None));

        // Another mod may change the instruction later. The position that it led to is still right.
        _game.Memory.Poke(FakeGame.Base + 0x200, new byte[10]);
        Assert.Equal(PointerStatus.Ok, await _cheats.SetAsync("gold", GameValue.FromInt32(8), CancellationToken.None));

        Assert.Equal(8, BitConverter.ToInt32(_game.Memory.Peek(FakeGame.Base + 0x800, 4)));
    }

    [Fact]
    public async Task EndedSession_HasNoActiveFreezes()
    {
        await EnableAsync("stamina");
        Assert.Equal(["stamina"], _cheats.ActiveCheats);

        await _game.Session.DisposeAsync();

        Assert.Empty(_cheats.ActiveCheats);
        Assert.Equal(
            PointerStatus.SessionEnded, await _cheats.SetAsync("gold", GameValue.FromInt32(7), CancellationToken.None));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => EnableAsync("stamina"));
    }

    [Fact]
    public async Task Freeze_ThatCannotWrite_IsReportedUntilItWorks()
    {
        var states = new ConcurrentQueue<(string, FreezeState)>();
        _cheats.FreezeStateChanged += (id, state) => states.Enqueue((id, state));
        _game.Memory.RemoveRegion(FakeGame.Base);

        await EnableAsync("stamina");

        WaitFor(() => _cheats.FreezeStateOf("stamina") == FreezeState.NotReady);
        WaitFor(() => _log.Entries.Any(e => e.Level == LogLevel.Warning && e.Message.Contains("Stamina")));

        _game.Memory.AddRegion(FakeGame.Base, FakeGame.Size, executable: true);
        WaitFor(() => _cheats.FreezeStateOf("stamina") == FreezeState.Active);
        WaitFor(() => states.Count == 2);
        Assert.Equal([("stamina", FreezeState.NotReady), ("stamina", FreezeState.Active)], states);

        _cheats.Disable("stamina");
        Assert.Null(_cheats.FreezeStateOf("stamina"));
    }

    [Fact]
    public async Task Freeze_WhileTheGuardCannotCheck_IsPaused()
    {
        await EnableAsync("stamina");
        WaitFor(() => _cheats.FreezeStateOf("stamina") == FreezeState.Active);

        _game.Memory.Gate = GuardStatus.CheckFailed;
        WaitFor(() => _cheats.FreezeStateOf("stamina") == FreezeState.Paused);
        WaitFor(() => _log.Entries.Any(e => e.Level == LogLevel.Warning && e.Message.Contains("paused")));

        _game.Memory.Gate = GuardStatus.Allowed;
        WaitFor(() => _cheats.FreezeStateOf("stamina") == FreezeState.Active);
    }

    [Fact]
    public async Task Trigger_TogglesAPatch()
    {
        Assert.Equal(TriggerResult.On, await TriggerAsync("health"));
        Assert.Equal(Nops, _game.Memory.Peek(Code, 5));

        Assert.Equal(TriggerResult.Off, await TriggerAsync("health"));
        Assert.Equal(Original, _game.Memory.Peek(Code, 5));
    }

    [Fact]
    public async Task Trigger_TogglesAFreeze_AndLeavesTheValue()
    {
        Assert.Equal(TriggerResult.On, await TriggerAsync("stamina"));
        WaitFor(() => _cheats.FreezeStateOf("stamina") == FreezeState.Active);

        Assert.Equal(TriggerResult.Off, await TriggerAsync("stamina"));
        Assert.Empty(_cheats.ActiveCheats);
        Assert.Equal(5, BitConverter.ToInt32(_game.Memory.Peek(FakeGame.Base + 0x900, 4)));
    }

    [Fact]
    public async Task Trigger_FreezeWithoutItsValue_FailsAndStaysOff()
    {
        _game.Memory.RemoveRegion(FakeGame.Base);

        Assert.Equal(TriggerResult.Failed, await TriggerAsync("stamina"));
        Assert.Empty(_cheats.ActiveCheats);
        Assert.Equal(0, _game.Memory.WriteCount);
        Assert.Single(_log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Stamina"));

        await EnableAsync("stamina"); // On the screen it may wait, because its state is shown there.
        Assert.Equal(["stamina"], _cheats.ActiveCheats);
    }

    [Fact]
    public async Task Trigger_UsesTheGivenValue()
    {
        await _cheats.TriggerAsync("gold", GameValue.FromInt32(8), CancellationToken.None);
        await _cheats.TriggerAsync("stamina", GameValue.FromInt32(9), CancellationToken.None);
        WaitFor(() => _cheats.FreezeStateOf("stamina") == FreezeState.Active);

        Assert.Equal(8, BitConverter.ToInt32(_game.Memory.Peek(FakeGame.Base + 0x800, 4)));
        Assert.Equal(9, BitConverter.ToInt32(_game.Memory.Peek(FakeGame.Base + 0x900, 4)));
    }

    [Fact]
    public async Task FoundPointer_IsLoggedOnce()
    {
        await TriggerAsync("gold");
        await TriggerAsync("gold");

        Assert.Single(_log.Entries, e => e.Message.Contains("Gold: found at game.exe+0x800"));
    }

    [Fact]
    public async Task Trigger_SetsTheDefaultValue()
    {
        Assert.Equal(TriggerResult.Applied, await TriggerAsync("gold"));
        Assert.Equal(5, BitConverter.ToInt32(_game.Memory.Peek(FakeGame.Base + 0x800, 4)));

        _game.Memory.IsClosing = true;
        Assert.Equal(TriggerResult.Failed, await TriggerAsync("gold"));
    }

    [Fact]
    public async Task Trigger_PatchThatCannotBeUndone_Fails()
    {
        await TriggerAsync("health");
        _game.Memory.BusyCode.Add(Code);

        Assert.Equal(TriggerResult.Failed, await TriggerAsync("health"));

        Assert.Equal(["health"], _cheats.ActiveCheats);
        _game.Memory.BusyCode.Clear();
    }

    [Fact]
    public async Task Trigger_TwiceAtOnce_SwitchesOnAndOff()
    {
        TriggerResult[] results = await Task.WhenAll(TriggerAsync("health"), TriggerAsync("health"));

        Assert.Equal([TriggerResult.On, TriggerResult.Off], results.Order());
        Assert.Equal(Original, _game.Memory.Peek(Code, 5));
    }

    [Fact]
    public async Task Prepare_SearchesEarlyAndWritesNothing()
    {
        CheatRunner cheats = _cheats;
        await cheats.PrepareAsync(["health", "gold", "stamina"], CancellationToken.None);
        Assert.Equal((0, 0), (_game.Memory.WriteCount, _game.Memory.CodeWriteCount));

        int before = _game.Memory.ReadCount;
        await cheats.EnableAsync("health", null, CancellationToken.None);

        Assert.InRange(_game.Memory.ReadCount - before, 0, 5);
        Assert.Equal(Nops, _game.Memory.Peek(Code, 5));

        // The other pattern was found as well, so it may disappear now.
        _game.Memory.Poke(FakeGame.Base + 0x200, new byte[10]);
        Assert.Equal(TriggerResult.Applied, await cheats.TriggerAsync("gold", null, CancellationToken.None));
    }

    [Fact]
    public async Task Prepare_WithoutHotkeys_SearchesNothing()
    {
        int before = _game.Memory.ReadCount;

        await _cheats.PrepareAsync([], CancellationToken.None);

        Assert.Equal(before, _game.Memory.ReadCount);
    }

    [Fact]
    public async Task Prepare_MissingPattern_IsAWarningAndOthersAreFound()
    {
        _game.Memory.Poke(Code, 9);
        CheatRunner cheats = _cheats;

        await cheats.PrepareAsync(["health", "gold", "stamina"], CancellationToken.None);

        Assert.Contains("Health", Assert.Single(_log.Entries, e => e.Level == LogLevel.Warning).Message);
        _game.Memory.Poke(FakeGame.Base + 0x200, new byte[10]);
        Assert.Equal(TriggerResult.Applied, await cheats.TriggerAsync("gold", null, CancellationToken.None));
    }

    [Fact]
    public async Task Prepare_CodeMovedAfterwards_IsSearchedAgain()
    {
        CheatRunner cheats = _cheats;
        await cheats.PrepareAsync(["health", "gold", "stamina"], CancellationToken.None);
        _game.Memory.Poke(Code, 9);
        _game.Memory.Poke(Code + 0x40, Original);

        Assert.Equal(TriggerResult.On, await cheats.TriggerAsync("health", null, CancellationToken.None));

        Assert.Equal(Nops, _game.Memory.Peek(Code + 0x40, 5));
        Assert.Equal([9, 2, 3, 4, 5], _game.Memory.Peek(Code, 5));
    }

    /// <summary>A plugin that is loaded again gets another address. Its old memory can be gone or still hold the code.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Prepare_ModuleLoadedElsewhereAfterwards_PatchesTheNewPlace(bool oldCodeIsReadable)
    {
        const ulong newBase = 0x20000000;
        CheatRunner cheats = _cheats;
        await cheats.PrepareAsync(["health", "gold", "stamina"], CancellationToken.None);
        _game.Memory.AddRegion(newBase, FakeGame.Size, executable: true);
        _game.Memory.Poke(newBase + 0x100, Original);
        _game.Memory.Modules = [new ModuleInfo(FakeGame.ModuleName, (nuint)newBase, FakeGame.Size)];
        if (!oldCodeIsReadable)
        {
            _game.Memory.RemoveRegion(FakeGame.Base);
        }

        Assert.Equal(TriggerResult.On, await cheats.TriggerAsync("health", null, CancellationToken.None));

        Assert.Equal(Nops, _game.Memory.Peek(newBase + 0x100, 5));
        if (oldCodeIsReadable)
        {
            Assert.Equal(Original, _game.Memory.Peek(Code, 5));
        }
    }

    /// <summary>A profile may expect a single byte, which other code can have by chance.</summary>
    [Fact]
    public async Task Locate_OtherCodeThereAfterwards_IsNotPatched()
    {
        var patch = new PatchDefinition(
            "jump", FakeGame.ModuleName, AobPattern.Parse("01 02 03 04 05"), 1, 0, [0x01], [0xEB]);
        await _game.Session.LocatePatchAsync(patch, CancellationToken.None);
        _game.Memory.Poke(Code, 0x01, 0x55, 0x66, 0x77, 0x88);

        await Assert.ThrowsAsync<PatternMatchException>(
            () => _game.Session.EnablePatchAsync(patch, CancellationToken.None));

        Assert.Equal([0x01, 0x55, 0x66, 0x77, 0x88], _game.Memory.Peek(Code, 5));
    }

    [Fact]
    public async Task Failure_IsLoggedWithTheNameOfTheCheat()
    {
        _game.Memory.Poke(Code, 9);

        await Assert.ThrowsAsync<PatternMatchException>(() => EnableAsync("health"));

        LogEntry entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("Health", entry.Message);
        Assert.Contains("0 times", entry.Message);
    }

    private Task<TriggerResult> TriggerAsync(string id) => _cheats.TriggerAsync(id, null, CancellationToken.None);

    private static void WaitFor(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(2)));

    private Task EnableAsync(string id) => _cheats.EnableAsync(id, null, CancellationToken.None);
}
