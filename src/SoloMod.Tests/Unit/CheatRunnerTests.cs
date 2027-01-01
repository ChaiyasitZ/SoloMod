using System.Collections.Concurrent;
using SoloMod.Core.Diagnostics;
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
    public async Task Failure_IsLoggedWithTheNameOfTheCheat()
    {
        _game.Memory.Poke(Code, 9);

        await Assert.ThrowsAsync<PatternMatchException>(() => EnableAsync("health"));

        LogEntry entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("Health", entry.Message);
        Assert.Contains("0 times", entry.Message);
    }

    private static void WaitFor(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(2)));

    private Task EnableAsync(string id) => _cheats.EnableAsync(id, null, CancellationToken.None);
}
