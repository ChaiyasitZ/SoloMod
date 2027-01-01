using SoloMod.Core.Diagnostics;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class TrainerHostTests : IAsyncLifetime
{
    private const ulong Code = FakeGame.Base + 0x100;
    private static readonly byte[] Original = [1, 2, 3, 4, 5];
    private static readonly byte[] Nops = [0x90, 0x90, 0x90, 0x90, 0x90];
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly TempDirectory _directory = new();
    private readonly FakeGame _game = new();
    private readonly FakeProcessList _processes = new();
    private readonly FakeHotkeyDevice _device = new();
    private readonly FakeTimeProvider _time = new();
    private readonly List<AttachRequest> _requests = [];
    private readonly TrainerHost _host;
    private Func<CancellationToken, Task<TrainerSession>> _attach;
    private Func<IReadOnlyList<(JournalEntry Entry, RestoreOutcome Outcome)>> _recover = () => [];

    public TrainerHostTests()
    {
        _game.Memory.Poke(Code, Original);
        _attach = _ => Task.FromResult(_game.Session);
        Directory.CreateDirectory(Profiles);
        var options = new HostOptions(_directory.File("data"), Profiles, Steam) { ProcessNames = new FakeProcessNameSource() };
        _host = new TrainerHost(
            options, _processes, _device, _ => new FakeCheatSounds(), _time, _ => _recover(),
            (request, ct) =>
            {
                _requests.Add(request);
                return _attach(ct);
            });
    }

    private string Profiles => _directory.File("profiles");

    private string Steam => _directory.File("steam");

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _game.Memory.BusyCode.Clear();
        await _host.CloseAsync().WaitAsync(Patience);
        await _game.Session.DisposeAsync();
        _game.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task Start_RecoversFirst_ThenLoads_ThenSearches()
    {
        _processes.Run([42]);
        _recover = () =>
        {
            Assert.Null(_processes.RequestedName);
            Save("game"); // Still seen, so the profiles are read later.
            return [Recovered("left_on", RestoreOutcome.Restored)];
        };
        int changes = 0;
        _host.GamesChanged += () => changes++;

        await _host.StartAsync(CancellationToken.None);
        NextSearch();

        HostedGame game = Assert.Single(_host.Games);
        Assert.Equal(ConnectionState.AwaitingConfirmation, game.Connector.State);
        Assert.Empty(_requests);
        Assert.Equal(1, changes);
        Assert.Contains("left_on", _host.Log.Entries[0].Message);
        Assert.Contains("was found", _host.Log.Entries[^1].Message);
    }

    [Theory]
    [InlineData(RestoreOutcome.Restored, LogLevel.Info)]
    [InlineData(RestoreOutcome.AlreadyOriginal, LogLevel.Info)]
    [InlineData(RestoreOutcome.TargetExited, LogLevel.Info)]
    [InlineData(RestoreOutcome.Conflict, LogLevel.Warning)]
    [InlineData(RestoreOutcome.Failed, LogLevel.Error)]
    [InlineData(RestoreOutcome.Blocked, LogLevel.Error)]
    public async Task Start_TellsWhatWasRecovered(RestoreOutcome outcome, LogLevel level)
    {
        _recover = () => [Recovered("left_on", outcome)];

        await _host.StartAsync(CancellationToken.None);

        LogEntry entry = Assert.Single(_host.Log.Entries, e => e.Message.Contains("left_on"));
        Assert.Equal(level, entry.Level);
        Assert.Equal(level == LogLevel.Error, entry.Message.Contains("Restart the game"));
    }

    [Fact]
    public async Task Start_UnreadableJournal_IsAnErrorAndTheGamesStillWork()
    {
        _recover = () => throw new IOException("locked");
        Save("game");

        await _host.StartAsync(CancellationToken.None);

        Assert.Single(_host.Games);
        Assert.Contains(_host.Log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("locked"));
    }

    [Fact]
    public async Task Start_WithoutSteamOrProfileFolder_ExplainsInTheLog()
    {
        Directory.Delete(Profiles);

        await _host.StartAsync(CancellationToken.None);

        Assert.Empty(_host.Games);
        Assert.Contains(_host.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(Profiles));
        Assert.Contains(_host.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("libraryfolders.vdf"));
    }

    [Fact]
    public async Task Start_DamagedFiles_AreExplainedAndOthersLoad()
    {
        SaveSteam("\"libraryfolders\" {", "10", "1");
        Save("game");
        File.WriteAllText(Path.Combine(Profiles, "broken.json"), "{");

        await _host.StartAsync(CancellationToken.None);

        Assert.True(Assert.Single(_host.Games).IsInstalled);
        Assert.Contains(_host.Log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("broken.json"));
        Assert.Contains(_host.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("libraryfolders.vdf"));
    }

    [Fact]
    public async Task Games_AreSortedAndKnowTheirInstallation()
    {
        SaveSteam("\"libraryfolders\" {}", "10", "777");
        Save("a", title: "Zebra", steamId: "10", version: "777");
        Save("b", title: "apple", steamId: "10", version: "778");
        Save("c", title: "Mango", steamId: "11", version: "1");

        await _host.StartAsync(CancellationToken.None);

        Assert.Equal(
            [("apple", true, false), ("Mango", false, true), ("Zebra", true, true)],
            _host.Games.Select(g => (g.Connector.Profile.Title, g.IsInstalled, g.VersionMatches)));
    }

    [Fact]
    public async Task Confirm_ForAProcessThatIsGone_IsRefused()
    {
        GameConnector game = await StartAsync();
        _processes.Run([43]);
        NextSearch();

        await Assert.ThrowsAsync<InvalidOperationException>(() => _host.ConfirmAsync(game, 42, CancellationToken.None));

        Assert.Equal(ConnectionState.AwaitingConfirmation, game.State);
        Assert.Empty(_requests);
        await _host.ConfirmAsync(game, 43, CancellationToken.None);
        Assert.Equal(ConnectionState.Attached, game.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoProfilesForOneProcess_OnlyOneIsAttached(bool whileAttaching)
    {
        var attached = new TaskCompletionSource<TrainerSession>();
        _attach = _ => attached.Task;
        Save("second", title: "Second");
        GameConnector first = await StartAsync();
        GameConnector second = _host.Games.Single(g => g.Connector != first).Connector;
        Task confirm = _host.ConfirmAsync(first, 42, CancellationToken.None);
        if (!whileAttaching)
        {
            attached.SetResult(_game.Session);
            await confirm;
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => _host.ConfirmAsync(second, 42, CancellationToken.None));

        attached.TrySetResult(_game.Session);
        await confirm;
        _device.BringToFront(42);
        Assert.Equal(ConnectionState.AwaitingConfirmation, second.State);
        Assert.All(_host.Hotkeys.BindingsOf(second), b => Assert.Equal(HotkeyStatus.Inactive, b.Status));
        Assert.All(_host.Hotkeys.BindingsOf(first), b => Assert.Equal(HotkeyStatus.Ready, b.Status));
        Assert.Single(_requests);
    }

    /// <summary>A failed attempt must not keep the process for the first profile.</summary>
    [Fact]
    public async Task TwoProfilesForOneProcess_TheOtherMayTryAfterAFailure()
    {
        Save("second", title: "Second");
        GameConnector first = await StartAsync();
        GameConnector second = _host.Games.Single(g => g.Connector != first).Connector;
        _attach = _ => throw new InvalidOperationException("no module");
        await _host.ConfirmAsync(first, 42, CancellationToken.None);
        Assert.Equal(ConnectionState.Failed, first.State);

        _attach = _ => Task.FromResult(_game.Session);
        await _host.ConfirmAsync(second, 42, CancellationToken.None);

        Assert.Equal(ConnectionState.Attached, second.State);
    }

    [Fact]
    public async Task Reload_AddsChangesAndRemoves()
    {
        Save("old", title: "Old");
        GameConnector game = await StartAsync();
        GameConnector old = _host.Games.Single(g => g.Connector != game).Connector;
        int changes = 0;
        _host.GamesChanged += () => changes++;
        File.Delete(Path.Combine(Profiles, "old.json"));
        Save("game", title: "Changed");
        Save("new", title: "New");

        await _host.ReloadAsync(CancellationToken.None);

        Assert.Equal(["Changed", "New"], _host.Games.Select(g => g.Connector.Profile.Title));
        Assert.Same(game, _host.Games[0].Connector);
        Assert.Equal(1, changes);
        NextSearch();
        Assert.Equal(ConnectionState.AwaitingConfirmation, _host.Games[1].Connector.State);
        Assert.Equal(ConnectionState.Waiting, old.State);
        Assert.Empty(_host.Hotkeys.BindingsOf(old));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _host.ConfirmAsync(old, 42, CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reload_ProfileLostWhileAttached_StaysUntilTheGameIsClosed(bool deleted)
    {
        GameConnector game = await AttachAsync();
        await game.Cheats!.EnableAsync("health", null, CancellationToken.None);
        string file = Path.Combine(Profiles, "game.json");
        File.Delete(file);
        if (!deleted)
        {
            File.WriteAllText(file, "{");
        }

        await _host.ReloadAsync(CancellationToken.None);

        Assert.Same(game, Assert.Single(_host.Games).Connector);
        Assert.Equal(ConnectionState.Attached, game.State);
        Assert.Empty(game.Cheats!.ActiveCheats); // As with every other reload (PRD FR-05).
        Assert.Equal(Original, _game.Memory.Peek(Code, 5));
        Assert.Contains(_host.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("stays"));

        _processes.Run([]);
        NextSearch();
        await _host.ReloadAsync(CancellationToken.None);
        Assert.Empty(_host.Games);
    }

    [Fact]
    public async Task Reload_PatchThatCannotBeUndone_KeepsTheOldProfile()
    {
        GameConnector game = await AttachAsync();
        await game.Cheats!.EnableAsync("health", null, CancellationToken.None);
        _game.Memory.BusyCode.Add(Code);
        Save("game", title: "Changed");

        await _host.ReloadAsync(CancellationToken.None);

        Assert.Equal("Game", Assert.Single(_host.Games).Connector.Profile.Title);
        Assert.Equal(["health"], game.Cheats!.ActiveCheats);

        _game.Memory.BusyCode.Clear();
        await _host.ReloadAsync(CancellationToken.None);
        Assert.Equal("Changed", Assert.Single(_host.Games).Connector.Profile.Title);
        Assert.Equal(Original, _game.Memory.Peek(Code, 5));
    }

    [Fact]
    public async Task Reload_SeveralAtOnce_WaitForEachOther()
    {
        await StartAsync();
        Save("new", title: "New");

        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => _host.ReloadAsync(CancellationToken.None))).WaitAsync(Patience);

        Assert.Equal(["Game", "New"], _host.Games.Select(g => g.Connector.Profile.Title));
    }

    [Fact]
    public async Task Close_WhileStarting_StartsNothing()
    {
        using var recovering = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        _recover = () =>
        {
            recovering.Set();
            go.Wait();
            return [];
        };
        Save("game");
        Task start = _host.StartAsync(CancellationToken.None);
        Assert.True(recovering.Wait(Patience));

        Task close = _host.CloseAsync();
        go.Set();
        await close.WaitAsync(Patience);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Empty(_host.Games);
    }

    [Fact]
    public async Task Close_WhileAttaching_DoesNotWaitForTheGame()
    {
        GameConnector game = await StartAsync();
        _attach = async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return _game.Session;
        };
        Task confirm = _host.ConfirmAsync(game, 42, CancellationToken.None);

        Assert.Empty(await _host.CloseAsync().WaitAsync(Patience));

        await confirm.WaitAsync(Patience);
        Assert.Equal(ConnectionState.Waiting, game.State);
    }

    [Fact]
    public async Task Close_WhileSearchingAPattern_NeverPatches()
    {
        using var reading = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        _game.Memory.BeforeRead = () =>
        {
            reading.Set();
            go.Wait();
        };
        GameConnector game = await AttachAsync();
        Task enable = game.Cheats!.EnableAsync("health", null, CancellationToken.None);
        Assert.True(reading.Wait(Patience));

        Task<IReadOnlyList<PatchLeft>> close = _host.CloseAsync();
        go.Set();

        Assert.Empty(await close.WaitAsync(Patience));
        await Record.ExceptionAsync(() => enable).WaitAsync(Patience);
        Assert.Equal(Original, _game.Memory.Peek(Code, 5));
    }

    [Fact]
    public async Task Close_GivesTheKeysBackFirst_ThenUndoesEverything()
    {
        GameConnector game = await AttachAsync();
        _device.BringToFront(42);
        await game.Cheats!.EnableAsync("health", null, CancellationToken.None);
        await game.Cheats!.EnableAsync("stamina", null, CancellationToken.None);
        Assert.NotEmpty(_device.Registered);
        int keysWhileUndoing = -1;
        _game.Memory.BeforeWriteCode = () =>
        {
            keysWhileUndoing = _device.Registered.Count;
            Assert.False(_device.IsDisposed);
        };

        Assert.Empty(await _host.CloseAsync().WaitAsync(Patience));

        Assert.Equal(0, keysWhileUndoing);
        Assert.True(_device.IsDisposed);
        Assert.Equal(Original, _game.Memory.Peek(Code, 5));
        int writes = _game.Memory.WriteCount;
        await Task.Delay(50);
        Assert.Equal(writes, _game.Memory.WriteCount);
    }

    [Fact]
    public async Task Close_TellsWhatIsStillInTheGame_EveryTime()
    {
        GameConnector game = await AttachAsync();
        await game.Cheats!.EnableAsync("health", null, CancellationToken.None);
        _game.Memory.BusyCode.Add(Code);

        Assert.Equal([new PatchLeft("Game", "health", "Health")], await _host.CloseAsync().WaitAsync(Patience));

        Assert.Single(await _host.CloseAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _host.ReloadAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _host.ConfirmAsync(game, 42, CancellationToken.None));
    }

    [Fact]
    public async Task Close_AfterAntiCheat_TellsWhatIsStillInTheGame()
    {
        GameConnector game = await AttachAsync();
        await game.Cheats!.EnableAsync("health", null, CancellationToken.None);
        _game.Processes.Add("EasyAntiCheat.exe");
        _game.CheckAntiCheat();
        Assert.True(SpinWait.SpinUntil(() => game.State == ConnectionState.Blocked, Patience));

        Assert.Equal([new PatchLeft("Game", "health", "Health")], await _host.CloseAsync().WaitAsync(Patience));

        Assert.Equal(Nops, _game.Memory.Peek(Code, 5));
    }

    /// <summary>A new session would not know that the cheat is on, and could not switch it off.</summary>
    [Theory]
    [InlineData(RestoreOutcome.Failed)]
    [InlineData(RestoreOutcome.Blocked)]
    public async Task PatchLeftByAnEarlierRun_NeedsARestartOfTheGame(RestoreOutcome outcome)
    {
        _recover = () => [Recovered("left_on", outcome, processId: 42)];
        _processes.StartTime = DateTime.UnixEpoch;
        GameConnector game = await StartAsync();

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _host.ConfirmAsync(game, 42, CancellationToken.None));

        Assert.Contains("left_on", error.Message);
        Assert.Empty(_requests);

        // The same ID, but another process.
        _processes.StartTime = DateTime.UnixEpoch.AddHours(1);
        _processes.Run([42]);
        NextSearch();
        await _host.ConfirmAsync(game, 42, CancellationToken.None);
        Assert.Equal(ConnectionState.Attached, game.State);
        Assert.Empty(await _host.CloseAsync().WaitAsync(Patience));
    }

    [Fact]
    public async Task PatchLeftByAnEarlierRun_IsToldWhenClosing()
    {
        _recover = () => [Recovered("left_on", RestoreOutcome.Blocked, processId: 42)];
        await StartAsync();

        Assert.Single(await _host.CloseAsync().WaitAsync(Patience));
    }

    /// <summary>The game may just have been running the code. Ending a session tries it again for the same reason.</summary>
    [Fact]
    public async Task Start_CodeThatIsBusy_IsTriedAgain()
    {
        int calls = 0;
        _recover = () => [Recovered("left_on", ++calls < 3 ? RestoreOutcome.Failed : RestoreOutcome.Restored, processId: 42)];
        GameConnector game = await StartAsync();

        Assert.Equal(3, calls);
        Assert.Equal(LogLevel.Info, Assert.Single(_host.Log.Entries, e => e.Message.Contains("left_on")).Level);
        await _host.ConfirmAsync(game, 42, CancellationToken.None);
        Assert.Equal(ConnectionState.Attached, game.State);
    }

    [Fact]
    public async Task PatchLeftByOneProfile_StopsTheOtherProfileOfTheGame()
    {
        Save("second", title: "Second");
        GameConnector game = await AttachAsync();
        GameConnector second = _host.Games.Single(g => g.Connector != game).Connector;
        await game.Cheats!.EnableAsync("health", null, CancellationToken.None);
        _game.Processes.Add("EasyAntiCheat.exe");
        _game.CheckAntiCheat();
        Assert.True(SpinWait.SpinUntil(() => game.State == ConnectionState.Blocked, Patience));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _host.ConfirmAsync(second, 42, CancellationToken.None));

        Assert.Single(_requests);
        Assert.Single(await _host.CloseAsync().WaitAsync(Patience)); // Once, although both profiles know about it.
    }

    private static (JournalEntry Entry, RestoreOutcome Outcome) Recovered(
        string cheatId, RestoreOutcome outcome, int processId = 7) =>
        (new JournalEntry(processId, DateTime.UnixEpoch, cheatId, 0x1000, "01", "90"), outcome);

    private void NextSearch() => _time.Advance(TimeSpan.FromSeconds(1));

    private async Task<GameConnector> StartAsync()
    {
        Save("game");
        _processes.Run([42]);
        await _host.StartAsync(CancellationToken.None);
        NextSearch();
        return _host.Games.Single(g => g.Connector.Profile.GameId == "game").Connector;
    }

    private async Task<GameConnector> AttachAsync()
    {
        GameConnector game = await StartAsync();
        await _host.ConfirmAsync(game, 42, CancellationToken.None);
        Assert.Equal(ConnectionState.Attached, game.State);
        return game;
    }

    private void Save(string id, string title = "Game", string steamId = "10", string version = "1") => File.WriteAllText(
        Path.Combine(Profiles, $"{id}.json"),
        $$"""
        {
          "schema_version": 1, "game_id": "{{id}}", "title": "{{title}}", "steam_app_id": "{{steamId}}", "game_version": "{{version}}",
          "architecture": "x64", "process_name": "{{FakeGame.ModuleName}}", "default_module": "{{FakeGame.ModuleName}}",
          "cheats": [
            { "id": "health", "name": "Health", "type": "aob_patch", "hotkey": "F1", "pattern": "01 02 03 04 05",
              "patch_offset": 0, "expected_bytes": "01 02 03 04 05", "patch_bytes": "90 90 90 90 90" },
            { "id": "stamina", "name": "Stamina", "type": "pointer_write", "mode": "freeze", "hotkey": "F2", "value_type": "int32",
              "base_offset": "0x900", "offsets": [], "default_value": 5, "min": 0, "max": 10 }
          ]
        }
        """);

    private void SaveSteam(string libraries, string appId, string build)
    {
        string apps = Path.Combine(Steam, "steamapps");
        Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"), libraries);
        File.WriteAllText(
            Path.Combine(apps, $"appmanifest_{appId}.acf"),
            $$"""
            "AppState" { "appid" "{{appId}}" "name" "Game" "StateFlags" "4" "installdir" "Game" "buildid" "{{build}}" }
            """);
    }
}
