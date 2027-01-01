using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;

namespace SoloMod.Tests.Unit;

/// <summary>A blocked session may not undo its patches, so the game keeps them until it is restarted.</summary>
[Trait("Category", "Unit")]
public sealed class GameConnectorBlockedTests : IAsyncLifetime
{
    private const ulong Code = FakeGame.Base + 0x100;
    private static readonly byte[] Original = [1, 2, 3, 4, 5];
    private static readonly byte[] Nops = [0x90, 0x90, 0x90, 0x90, 0x90];

    private static readonly GameProfile Profile = new("game", "Game", "1", null, FakeGame.ModuleName, FakeGame.ModuleName,
    [
        new PatchCheat("health", "Health", null, new PatchDefinition(
            "health", FakeGame.ModuleName, AobPattern.Parse("01 02 03 04 05"), 1, 0, Original, Nops)),
    ]);

    private readonly FakeProcessList _processes = new();
    private readonly FakeTimeProvider _time = new();
    private readonly FakeGame _first = new();
    private readonly FakeGame _second = new();
    private readonly GameConnector _connector;
    private int _attachCount;

    public GameConnectorBlockedTests()
    {
        _first.Memory.Poke(Code, Original);
        _connector = new GameConnector(Profile, _processes, new ActivityLog(TimeProvider.System), _time, (_, _) =>
            Task.FromResult(_attachCount++ == 0 ? _first.Session : _second.Session));
        _connector.Start();
        _processes.Run([42]);
        NextSearch();
    }

    public async Task InitializeAsync() => await ConfirmAsync();

    public async Task DisposeAsync()
    {
        await _connector.DisposeAsync();
        foreach (FakeGame game in new[] { _first, _second })
        {
            await game.Session.DisposeAsync();
            game.Dispose();
        }
    }

    [Fact]
    public async Task PatchLeftInTheGame_NeedsARestartOfTheGame()
    {
        await _connector.Cheats!.EnableAsync("health", null, CancellationToken.None);
        Block();

        Assert.Equal([new PatchLeft("Game", "health", "Health")], _connector.PatchesLeft);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(ConfirmAsync);
        Assert.Contains("health", error.Message);
        Assert.Equal(ConnectionState.Blocked, _connector.State);
        Assert.Equal(1, _attachCount);
        Assert.Equal(Nops, _first.Memory.Peek(Code, 5));

        _processes.Run([43]);
        NextSearch();
        Assert.Empty(_connector.PatchesLeft);
        await ConfirmAsync();
        Assert.Equal(ConnectionState.Attached, _connector.State);
    }

    [Fact]
    public async Task NothingLeftInTheGame_CanBeConfirmedAgain()
    {
        Block();

        Assert.Empty(_connector.PatchesLeft);
        await ConfirmAsync();

        Assert.Equal(ConnectionState.Attached, _connector.State);
    }

    private void Block()
    {
        _first.Processes.Add("vgc.exe");
        _first.CheckAntiCheat();
        Assert.True(SpinWait.SpinUntil(() => _connector.State == ConnectionState.Blocked, TimeSpan.FromSeconds(5)));
    }

    private void NextSearch() => _time.Advance(TimeSpan.FromSeconds(1));

    private Task ConfirmAsync() => _connector.ConfirmSinglePlayerAsync(_connector.FoundProcessId ?? 0, CancellationToken.None);
}
