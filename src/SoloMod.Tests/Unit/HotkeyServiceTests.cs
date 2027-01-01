using System.Collections.Concurrent;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Core.Settings;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;
using static SoloMod.Core.Hotkeys.CheatSound;
using static SoloMod.Core.Hotkeys.HotkeyStatus;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class HotkeyServiceTests : IAsyncLifetime
{
    private const int OtherProgram = 7;
    private const ulong Code = FakeGame.Base + 0x100;
    private static readonly byte[] Original = [1, 2, 3, 4, 5];
    private static readonly byte[] Nops = [0x90, 0x90, 0x90, 0x90, 0x90];
    private static readonly Hotkey F1 = new(HotkeyModifiers.None, 0x70);
    private static readonly Hotkey F2 = new(HotkeyModifiers.None, 0x71);
    private static readonly Hotkey F3 = new(HotkeyModifiers.None, 0x72);
    private static readonly Hotkey NumPad1 = new(HotkeyModifiers.None, 0x61);

    private readonly TempDirectory _directory = new();
    private readonly UserSettings _settings;
    private readonly FakeHotkeyDevice _device = new() { ForegroundProcessId = OtherProgram };
    private readonly FakeCheatSounds _sounds = new();
    private readonly ActivityLog _log = new(TimeProvider.System);
    private readonly ConcurrentQueue<(GameConnector Game, string CheatId, TriggerResult Result)> _triggered = new();
    private readonly HotkeyService _service;
    private readonly Player _a;
    private readonly Player _b;

    public HotkeyServiceTests()
    {
        _settings = new UserSettings(_directory.File("settings.json"), _log);
        _service = new HotkeyService(_device, _sounds, _log, _settings);
        _service.Triggered += (game, id, result) => _triggered.Enqueue((game, id, result));
        _a = new Player(42, CreateProfile(F1), _log);
        _b = new Player(43, CreateProfile(F1), _log);
        _service.Watch(_a.Connector);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _service.DisposeAsync();
        await _a.DisposeAsync();
        await _b.DisposeAsync();
        _directory.Dispose();
    }

    [Fact]
    public async Task Registers_OnlyWhileAttachedAndInFront()
    {
        _device.BringToFront(_a.Id);
        Assert.Empty(_device.Registered);
        Assert.Equal([Inactive, Inactive, Inactive], Statuses());

        await _a.ConnectAsync();
        Assert.Equal([F1, NumPad1, F2], _device.Registered);
        Assert.Equal([Ready, Ready, Ready], Statuses());

        _device.BringToFront(OtherProgram);
        Assert.Empty(_device.Registered);

        _device.BringToFront(_a.Id);
        Assert.Equal(3, _device.Registered.Count);

        _a.Close();
        Assert.Empty(_device.Registered);
        Assert.Equal([Inactive, Inactive, Inactive], Statuses());
    }

    [Fact]
    public async Task AntiCheat_GivesTheKeysBack()
    {
        await PlayAsync(_a);

        _a.Game.Processes.Add("vgc.exe");
        _a.Game.CheckAntiCheat();

        WaitFor(() => _device.Registered.Count == 0);
    }

    [Fact]
    public async Task Press_SwitchesAndPlaysASound()
    {
        await PlayAsync(_a);

        Press(F1);
        WaitForSounds(On);
        Assert.Equal(Nops, _a.Game.Memory.Peek(Code, 5));

        Press(F1);
        WaitForSounds(On, Off);
        Assert.Equal(Original, _a.Game.Memory.Peek(Code, 5));

        Press(NumPad1);
        WaitForSounds(On, Off, On);
        WaitFor(() => _triggered.Count == 3);
        Assert.Equal(
            [(_a.Connector, "health", TriggerResult.On), (_a.Connector, "health", TriggerResult.Off), (_a.Connector, "gold", TriggerResult.Applied)],
            _triggered);
    }

    [Fact]
    public async Task Press_StillInTheQueueAfterSwitchingAway_IsIgnored()
    {
        await PlayAsync(_a);

        _device.ForegroundProcessId = OtherProgram; // Windows has not told us yet.
        Press(F1);
        await _service.DisposeAsync();

        Assert.Empty(_triggered);
        Assert.Equal(Original, _a.Game.Memory.Peek(Code, 5));
    }

    [Fact]
    public async Task Press_WhileTheCheatIsBusy_IsDropped()
    {
        using var writing = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        _a.Game.Memory.BeforeWriteCode = () =>
        {
            writing.Set();
            go.Wait();
        };
        await PlayAsync(_a);

        Press(F1);
        Assert.True(writing.Wait(TimeSpan.FromSeconds(5)));
        Press(F1);
        Press(F1);
        Press(F2); // Another cheat is not dropped. It waits.
        go.Set();

        WaitFor(() => _triggered.Count == 2);
        Assert.Equal(["health", "stamina"], _triggered.Select(t => t.CheatId).Order());
        Assert.Equal(Nops, _a.Game.Memory.Peek(Code, 5));
    }

    [Fact]
    public async Task Failure_IsAnErrorSound_AndOtherKeysStillWork()
    {
        _a.Game.Memory.Poke(Code, 9);
        await PlayAsync(_a);
        WaitFor(() => _log.Entries.Any(e => e.Level == LogLevel.Warning && e.Message.Contains("Health"))); // Searched early.

        Press(F1);
        WaitForSounds(Error);
        Press(F2);
        WaitForSounds(Error, On);

        WaitFor(() => _triggered.Count == 2);
        Assert.Equal(TriggerResult.Failed, _triggered.First().Result);
    }

    [Fact]
    public async Task TakenKey_StaysVisibleAndIsTriedAgain()
    {
        _device.Taken.Add(F1);
        await PlayAsync(_a);
        Assert.Equal([TakenByOtherProgram, Ready, Ready], Statuses());
        Assert.Equal([NumPad1, F2], _device.Registered);

        _device.BringToFront(OtherProgram);
        Assert.Equal([TakenByOtherProgram, Ready, Ready], Statuses());
        _device.BringToFront(_a.Id);
        Assert.Single(_log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("F1"));

        _device.BringToFront(OtherProgram);
        _device.Taken.Clear();
        _device.BringToFront(_a.Id);
        Assert.Equal([Ready, Ready, Ready], Statuses());
        Assert.Contains(F1, _device.Registered);
    }

    [Fact]
    public async Task RepeatedKey_BelongsToTheFirstCheat()
    {
        await _a.Connector.ReplaceProfileAsync(CreateProfile(F2));
        Assert.Equal([Inactive, Inactive, Duplicate], Statuses());
        await PlayAsync(_a);

        Assert.Equal([Ready, Ready, Duplicate], Statuses());
        Assert.Equal([F2, NumPad1], _device.Registered);
        Press(F2);
        WaitFor(() => _triggered.Count == 1);
        Assert.Equal("health", _triggered.Single().CheatId);
    }

    [Fact]
    public async Task NumLockOff_IsShownForTheNumPadOnly()
    {
        await PlayAsync(_a);

        _device.SetNumLock(false);
        Assert.Equal([Ready, NumLockOff, Ready], Statuses());
        Assert.Contains(NumPad1, _device.Registered);

        _device.SetNumLock(true);
        Assert.Equal([Ready, Ready, Ready], Statuses());
    }

    [Fact]
    public async Task TwoGames_OnlyTheOneInFrontIsControlled()
    {
        _service.Watch(_b.Connector);
        await _b.ConnectAsync();
        await PlayAsync(_a);

        _device.Calls.Clear();
        _device.BringToFront(_b.Id);
        Assert.Equal(["-F1", "-NumPad1", "-F2", "+F1", "+NumPad1", "+F2"], _device.Calls);

        Press(F1);
        WaitFor(() => _triggered.Count == 1);
        Assert.Same(_b.Connector, _triggered.Single().Game);
        Assert.Equal(Original, _a.Game.Memory.Peek(Code, 5));
        Assert.Equal(Nops, _b.Game.Memory.Peek(Code, 5));
    }

    [Fact]
    public async Task Reload_ChangesTheKeysAtOnce()
    {
        await PlayAsync(_a);
        int changes = 0;
        _service.BindingsChanged += _ => changes++;

        await _a.Connector.ReplaceProfileAsync(CreateProfile(F3));

        Assert.Equal([NumPad1, F2, F3], _device.Registered);
        Assert.Equal(F3, _service.BindingsOf(_a.Connector)[0].Hotkey);
        Assert.Equal(1, changes);
        Press(F3);
        WaitForSounds(On);
    }

    [Fact]
    public async Task OwnHotkey_WorksAtOnceAndLeavesCheatsOn()
    {
        await PlayAsync(_a);
        Press(F1);
        WaitForSounds(On);
        int writes = _a.Game.Memory.CodeWriteCount;
        _device.Calls.Clear();

        Assert.Null(_settings.SetHotkey(_a.Connector.Profile, "health", F3));

        Assert.Equal(["-F1", "+F3"], _device.Calls);
        Assert.Equal(F3, _service.BindingsOf(_a.Connector)[0].Hotkey);
        Assert.Equal(["health"], _a.Connector.Cheats!.ActiveCheats);
        Assert.Equal(writes, _a.Game.Memory.CodeWriteCount);
        Press(F3);
        WaitForSounds(On, Off);
    }

    [Fact]
    public async Task OwnHotkey_ForACheatWithoutOne_AndNoneForAnother()
    {
        _settings.SetHotkey(_a.Connector.Profile, "no_key", F3);
        _settings.SetHotkey(_a.Connector.Profile, "health", null);

        await PlayAsync(_a);

        Assert.Equal([NumPad1, F2, F3], _device.Registered);
        Assert.Equal(["gold", "stamina", "no_key"], _service.BindingsOf(_a.Connector).Select(b => b.CheatId));
    }

    [Fact]
    public async Task Press_UsesTheOwnValues()
    {
        _settings.SetValue(_a.Connector.Profile, "gold", GameValue.FromInt32(8));
        _settings.SetValue(_a.Connector.Profile, "stamina", GameValue.FromInt32(9));
        await PlayAsync(_a);

        Press(NumPad1);
        WaitForSounds(On);
        Press(F2);

        WaitFor(() => BitConverter.ToInt32(_a.Game.Memory.Peek(FakeGame.Base + 0x900, 4)) == 9);
        Assert.Equal(8, BitConverter.ToInt32(_a.Game.Memory.Peek(FakeGame.Base + 0x800, 4)));
    }

    /// <summary>A key that the user has just chosen must be as fast as the others.</summary>
    [Fact]
    public async Task OwnHotkey_IsSearchedEarly()
    {
        _settings.SetHotkey(_a.Connector.Profile, "health", null);
        _a.Game.Memory.Poke(Code, 9);
        await PlayAsync(_a);

        _settings.SetHotkey(_a.Connector.Profile, "health", F3);

        WaitFor(() => _log.Entries.Any(e => e.Level == LogLevel.Warning && e.Message.Contains("Health")));
    }

    [Fact]
    public async Task ClosedConnector_GivesTheKeysBackByItself()
    {
        await PlayAsync(_a);

        await _a.Connector.DisposeAsync();

        Assert.Empty(_device.Registered);
        Assert.Equal([Inactive, Inactive, Inactive], Statuses());
    }

    /// <summary>In fullscreen the sound is all that the user gets.</summary>
    [Fact]
    public async Task FreezeWithoutItsValue_IsAnErrorSound()
    {
        await PlayAsync(_a);
        _a.Game.Memory.RemoveRegion(FakeGame.Base);

        Press(F2);

        WaitForSounds(Error);
        Assert.Empty(_a.Connector.Cheats!.ActiveCheats);
    }

    [Fact]
    public async Task Unwatch_GivesTheKeysBack()
    {
        await PlayAsync(_a);

        _service.Unwatch(_a.Connector);

        Assert.Empty(_device.Registered);
        _device.BringToFront(OtherProgram);
        _device.BringToFront(_a.Id);
        Assert.Empty(_device.Registered);
        Assert.Empty(_service.BindingsOf(_a.Connector));
    }

    [Fact]
    public async Task ThrowingHandlers_DoNotStopTheService()
    {
        _service.BindingsChanged += _ => throw new InvalidOperationException("UI bug");
        _service.Triggered += (_, _, _) => throw new InvalidOperationException("UI bug");
        await PlayAsync(_a);

        Press(F1);
        WaitForSounds(On);
        Press(F1);
        WaitForSounds(On, Off);
    }

    [Fact]
    public async Task Dispose_GivesTheKeysBackAndWaitsForTheCheat()
    {
        using var writing = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        _a.Game.Memory.BeforeWriteCode = () =>
        {
            writing.Set();
            go.Wait();
        };
        await PlayAsync(_a);
        Press(F1);
        Assert.True(writing.Wait(TimeSpan.FromSeconds(5)));

        Task dispose = _service.DisposeAsync().AsTask();
        Assert.NotSame(dispose, await Task.WhenAny(dispose, Task.Delay(100)));
        Assert.Empty(_device.Registered);
        go.Set();
        await dispose.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(_sounds.Played);
        _device.BringToFront(OtherProgram);
        _device.BringToFront(_a.Id);
        Assert.Empty(_device.Registered);
        Assert.Throws<ObjectDisposedException>(() => _service.Watch(_b.Connector));
    }

    private static void WaitFor(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)));

    private static GameProfile CreateProfile(Hotkey healthKey) => new(
        "game", "Game", "1", null, FakeGame.ModuleName, FakeGame.ModuleName,
        [
            new PatchCheat("health", "Health", healthKey, new PatchDefinition(
                "health", FakeGame.ModuleName, AobPattern.Parse("01 02 03 04 05"), 1, 0, Original, Nops)),
            new PointerCheat("gold", "Gold", NumPad1, ValueMode.Set, Range, new PointerPath(FakeGame.ModuleName, 0x800, [])),
            new PointerCheat("stamina", "Stamina", F2, ValueMode.Freeze, Range, new PointerPath(FakeGame.ModuleName, 0x900, [])),
            new PointerCheat("no_key", "No key", null, ValueMode.Set, Range, new PointerPath(FakeGame.ModuleName, 0x900, [])),
        ]);

    private static ValueRange Range => new(GameValue.FromInt32(5), GameValue.FromInt32(0), GameValue.FromInt32(10), null);

    private async Task PlayAsync(Player player)
    {
        await player.ConnectAsync();
        _device.BringToFront(player.Id);
    }

    private void Press(Hotkey hotkey) => _device.Press(hotkey);

    private HotkeyStatus[] Statuses() => [.. _service.BindingsOf(_a.Connector).Select(b => b.Status)];

    private void WaitForSounds(params CheatSound[] expected)
    {
        WaitFor(() => _sounds.Played.Count >= expected.Length);
        Assert.Equal(expected, _sounds.Played);
    }

    /// <summary>A game with its connector.</summary>
    private sealed class Player : IAsyncDisposable
    {
        private readonly FakeProcessList _processes = new();
        private readonly FakeTimeProvider _time = new();

        public Player(int id, GameProfile profile, ActivityLog log)
        {
            Id = id;
            Game.Memory.Poke(Code, Original);
            Connector = new GameConnector(profile, _processes, log, _time, (_, _) => Task.FromResult(Game.Session));
            Connector.Start();
        }

        public int Id { get; }

        public FakeGame Game { get; } = new();

        public GameConnector Connector { get; }

        public async Task ConnectAsync()
        {
            _processes.Run([Id]);
            _time.Advance(TimeSpan.FromSeconds(1));
            await Connector.ConfirmSinglePlayerAsync(Id, CancellationToken.None);
        }

        public void Close()
        {
            _processes.Run([]);
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        public async ValueTask DisposeAsync()
        {
            await Connector.DisposeAsync();
            await Game.Session.DisposeAsync();
            Game.Dispose();
        }
    }
}
