using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class GameConnectorReloadTests : IAsyncLifetime
{
    private const ulong Code = FakeGame.Base + 0x100;
    private static readonly byte[] Original = [1, 2, 3, 4, 5];
    private static readonly GameProfile Old = CreateProfile(gold: 5);
    private static readonly GameProfile New = CreateProfile(gold: 9);

    private readonly FakeProcessList _processes = new();
    private readonly FakeTimeProvider _time = new();
    private readonly FakeGame _game = new();
    private readonly GameConnector _connector;
    private int _attachCount;

    public GameConnectorReloadTests()
    {
        _game.Memory.Poke(Code, Original);
        _connector = new GameConnector(Old, _processes, new ActivityLog(TimeProvider.System), _time, (_, _) =>
        {
            _attachCount++;
            return Task.FromResult(_game.Session);
        });
        _connector.Start();
        _processes.Run([42]);
        NextSearch();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _game.Memory.BusyCode.Clear();
        await _connector.DisposeAsync();
        await _game.Session.DisposeAsync();
        _game.Dispose();
    }

    [Fact]
    public async Task WhileAttached_SwitchesCheatsOffAndUsesTheNewProfile()
    {
        await ConfirmAsync();
        CheatRunner before = _connector.Cheats!;
        await EnableAsync(before, "health");
        await EnableAsync(before, "gold");

        Assert.Empty(await _connector.ReplaceProfileAsync(New));

        Assert.Equal(Original, _game.Memory.Peek(Code, 5));
        Assert.Same(New, _connector.Profile);
        Assert.Equal(ConnectionState.Attached, _connector.State);
        Assert.Equal(1, _attachCount);
        Assert.Empty(_connector.Cheats!.ActiveCheats);
        await EnableAsync(_connector.Cheats, "gold");
        Assert.True(SpinWait.SpinUntil(
            () => BitConverter.ToInt32(_game.Memory.Peek(FakeGame.Base + 0x800, 4)) == 9, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task OldCheats_CannotBeUsedAfterwards()
    {
        await ConfirmAsync();
        CheatRunner before = _connector.Cheats!;

        await _connector.ReplaceProfileAsync(New);

        await Assert.ThrowsAsync<InvalidOperationException>(() => EnableAsync(before, "health"));
        Assert.Equal(Original, _game.Memory.Peek(Code, 5));
    }

    [Fact]
    public async Task PatchThatCannotBeUndone_KeepsTheOldProfile()
    {
        await ConfirmAsync();
        await EnableAsync(_connector.Cheats!, "health");
        _game.Memory.BusyCode.Add(Code);

        Assert.Equal(["health"], await _connector.ReplaceProfileAsync(New));
        Assert.Same(Old, _connector.Profile);
        Assert.Equal(["health"], _connector.Cheats!.ActiveCheats);

        _game.Memory.BusyCode.Clear();
        Assert.Empty(await _connector.ReplaceProfileAsync(New));
        Assert.Same(New, _connector.Profile);
        Assert.Equal(Original, _game.Memory.Peek(Code, 5));
    }

    [Fact]
    public async Task BeforeAttaching_TheNewProfileIsUsedLater()
    {
        Assert.Empty(await _connector.ReplaceProfileAsync(New));
        Assert.Equal(ConnectionState.AwaitingConfirmation, _connector.State);

        await ConfirmAsync();

        await EnableAsync(_connector.Cheats!, "gold");
        Assert.True(SpinWait.SpinUntil(
            () => BitConverter.ToInt32(_game.Memory.Peek(FakeGame.Base + 0x800, 4)) == 9, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task OtherProcessName_StartsOver()
    {
        await ConfirmAsync();
        _processes.Run([]);

        await _connector.ReplaceProfileAsync(New with { ProcessName = "other.exe" });

        Assert.Equal(ConnectionState.Waiting, _connector.State);
        Assert.Null(_connector.Cheats);
        NextSearch();
        Assert.Equal("other.exe", _processes.RequestedName);
        Assert.True(SpinWait.SpinUntil(() => _game.Session.State == SessionState.Closed, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task SearchForTheOldName_ThatEndsAfterTheReload_IsIgnored()
    {
        _processes.Run([]);
        NextSearch();
        _processes.Run([77]);
        _processes.BeforeReturn = () =>
        {
            _processes.BeforeReturn = null;
            _connector.ReplaceProfileAsync(New with { ProcessName = "other.exe" }).GetAwaiter().GetResult();
            _processes.Processes = [];
        };

        NextSearch();

        Assert.Equal(ConnectionState.Waiting, _connector.State);
        await Assert.ThrowsAsync<InvalidOperationException>(ConfirmAsync);
    }

    [Fact]
    public async Task ProfileReplaced_IsRaisedOnlyOnSuccess()
    {
        int replaced = 0;
        _connector.ProfileReplaced += () => replaced++;
        await ConfirmAsync();
        await EnableAsync(_connector.Cheats!, "health");
        _game.Memory.BusyCode.Add(Code);
        await _connector.ReplaceProfileAsync(New);
        Assert.Equal(0, replaced);

        _game.Memory.BusyCode.Clear();
        await _connector.ReplaceProfileAsync(New);
        Assert.Equal(1, replaced);
    }

    [Fact]
    public async Task ProcessId_IsKnownOnlyWhileAttached()
    {
        Assert.Null(_connector.ProcessId);
        await ConfirmAsync();
        Assert.Equal(42, _connector.ProcessId);

        _processes.Run([]);
        NextSearch();
        Assert.Null(_connector.ProcessId);
    }

    [Fact]
    public async Task ProfileOfAnotherGame_Throws() =>
        await Assert.ThrowsAsync<ArgumentException>(() => _connector.ReplaceProfileAsync(New with { GameId = "other" }));

    private static GameProfile CreateProfile(int gold) => new(
        "game", "Game", "1", null, FakeGame.ModuleName, FakeGame.ModuleName,
        [
            new PatchCheat("health", "Health", null, new PatchDefinition(
                "health", FakeGame.ModuleName, AobPattern.Parse("01 02 03 04 05"), 1, 0, Original,
                [0x90, 0x90, 0x90, 0x90, 0x90])),
            new PointerCheat(
                "gold", "Gold", null, ValueMode.Freeze,
                new ValueRange(GameValue.FromInt32(gold), GameValue.FromInt32(0), GameValue.FromInt32(10), null),
                new PointerPath(FakeGame.ModuleName, 0x800, [])),
        ]);

    private static Task EnableAsync(CheatRunner cheats, string id) => cheats.EnableAsync(id, null, CancellationToken.None);

    private void NextSearch() => _time.Advance(TimeSpan.FromSeconds(1));

    private Task ConfirmAsync() => _connector.ConfirmSinglePlayerAsync(_connector.FoundProcessId ?? 0, CancellationToken.None);
}
