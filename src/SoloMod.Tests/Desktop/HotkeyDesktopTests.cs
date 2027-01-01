using System.Collections.Concurrent;
using System.Diagnostics;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;
using Xunit.Abstractions;

namespace SoloMod.Tests.Desktop;

/// <summary>Two DummyGames with windows. The second one plays the part of "another program".</summary>
public sealed class DesktopFixture : IDisposable
{
    public DesktopFixture()
    {
        try
        {
            Other.Send("window borderless");
            WaitForFront(Other, TimeSpan.FromSeconds(15)); // Windows may want the user to click it once.
        }
        catch
        {
            Dispose(); // Nobody else does that after a failure here, and the window covers the screen.
            throw;
        }
    }

    public DummyGameProcess Game { get; } = DummyGameProcess.Start();

    public DummyGameProcess Other { get; } = DummyGameProcess.Start();

    public static int FrontProcessId
    {
        get
        {
            _ = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out uint processId);
            return (int)processId;
        }
    }

    public static void WaitForFront(DummyGameProcess process, TimeSpan timeout) => Assert.True(
        SpinWait.SpinUntil(() => FrontProcessId == process.ProcessId, timeout), "The test window did not come to the front.");

    /// <summary>Only the process in front may bring another one there.</summary>
    public static void Switch(DummyGameProcess from, DummyGameProcess to)
    {
        from.Send($"window show {to.ProcessId}");
        WaitForFront(to, TimeSpan.FromSeconds(5));
    }

    public void Dispose()
    {
        Game.Dispose();
        Other.Dispose();
    }
}

/// <summary>
/// Takes over the screen and the keyboard for about half a minute, so it is not part of the normal tests. Ask first.
/// </summary>
[Trait("Category", "Desktop")]
public sealed class HotkeyDesktopTests(DesktopFixture desktop, ITestOutputHelper output)
    : IClassFixture<DesktopFixture>, IAsyncLifetime
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(200);

    private readonly TempDirectory _directory = new();
    private readonly WindowsHotkeyDevice _device = new();
    private readonly TimedSounds _sounds = new();
    private readonly ActivityLog _log = new(TimeProvider.System);
    private readonly ConcurrentQueue<(TriggerResult Result, long Time)> _triggered = new();
    private GameConnector _connector = null!;
    private HotkeyService _service = null!;

    private DummyGameProcess Game => desktop.Game;

    private DummyGameProcess Other => desktop.Other;

    public async Task InitializeAsync()
    {
        GameProfile profile = Assert.Single(
            new ProfileLoader(Path.Combine(DummyGameProcess.FindRepositoryRoot(), "profiles")).Load().Profiles,
            p => p.GameId == "dummy_target");
        _connector = new GameConnector(
            profile, new SessionOptions(_directory.File("journal.json")) { ProcessNames = new FakeProcessNameSource() },
            new SingleProcessList { ProcessId = Game.ProcessId }, _log, TimeProvider.System);
        _service = new HotkeyService(_device, _sounds, _log);
        _service.Triggered += (_, _, result) => _triggered.Enqueue((result, Stopwatch.GetTimestamp()));
        _service.Watch(_connector);
        _connector.Start();
        WaitFor(() => _connector.State == ConnectionState.AwaitingConfirmation);
        await _connector.ConfirmSinglePlayerAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        if (DesktopFixture.FrontProcessId == Game.ProcessId)
        {
            DesktopFixture.Switch(Game, Other); // The next test starts from there.
        }

        Game.Send("window close");
        await _service.DisposeAsync();
        _device.Dispose();
        await _connector.DisposeAsync();
        _directory.Dispose();
    }

    [DesktopTheory]
    [InlineData("borderless")]
    [InlineData("fullscreen")]
    public void Press_SwitchesWithinTheLimit(string mode)
    {
        OpenGame(mode);
        var times = new List<double>();
        for (int i = 0; i < 20; i++)
        {
            long pressed = Stopwatch.GetTimestamp();
            RealKeyboard.Press(PhysicalKey.NumPad1, Game.ProcessId);
            WaitFor(() => _triggered.Count == i + 1);
            (TriggerResult result, long time) = _triggered.Last();

            Assert.Equal(i % 2 == 0 ? TriggerResult.On : TriggerResult.Off, result);
            Assert.Equal(i % 2 == 0 ? CheatSound.On : CheatSound.Off, _sounds.Played.Last().Sound);
            times.Add(Stopwatch.GetElapsedTime(pressed, Math.Max(time, _sounds.Played.Last().Time)).TotalMilliseconds);

            float before = Game.Status().Hp;
            float after = Game.Send("damage 1").Hp;
            Assert.Equal(i % 2 == 0 ? before : before - 1, after);
        }

        output.WriteLine($"{mode}: median {times.Order().ElementAt(10):F1} ms, maximum {times.Max():F1} ms");
        Assert.True(times.Max() <= Limit.TotalMilliseconds, $"Maximum {times.Max():F1} ms.");
        if (mode == "fullscreen")
        {
            Assert.True(Game.Status().Fullscreen);
        }
    }

    [DesktopFact]
    public async Task OtherProgramInFront_GetsTheKeyAndNothingIsSwitched()
    {
        OpenGame("borderless");
        DesktopFixture.Switch(Game, Other);
        WaitFor(() => RunOnDevice(() => _device.Register(Hotkey.TryParse("NumPad1", out Hotkey key) ? key : default)) ==
            HotkeyRegistration.Registered); // It is free, so it was given back.
        RunOnDevice(() =>
        {
            _device.Unregister(Hotkey.TryParse("NumPad1", out Hotkey key) ? key : default);
            return true;
        });
        long before = Other.Status().KeyCount;

        RealKeyboard.Press(PhysicalKey.NumPad1, Other.ProcessId);

        WaitFor(() => Other.Status().KeyCount == before + 1);
        Assert.Equal(0x61u, Other.Status().LastKey);
        await Task.Delay(300);
        Assert.Empty(_triggered);
        Assert.Empty(_connector.Cheats!.ActiveCheats);
    }

    [DesktopFact]
    public async Task HeldKey_SwitchesOnce()
    {
        OpenGame("borderless");
        try
        {
            // A keyboard repeats the key like this while it is held.
            for (int i = 0; i < 30; i++)
            {
                RealKeyboard.Down(PhysicalKey.NumPad1, Game.ProcessId);
                await Task.Delay(33);
            }
        }
        finally
        {
            RealKeyboard.Up(PhysicalKey.NumPad1);
        }

        await Task.Delay(300);
        Assert.Equal(TriggerResult.On, Assert.Single(_triggered).Result);
    }

    [DesktopFact]
    public void NumLock_IsNoticedWithinTwoSeconds()
    {
        OpenGame("borderless");
        HotkeyStatus Status() => _service.BindingsOf(_connector)[0].Status;
        Assert.Equal(HotkeyStatus.Ready, Status()); // NumLock has to be on before the test.
        RealKeyboard.ToggleNumLock();
        try
        {
            WaitFor(() => Status() == HotkeyStatus.NumLockOff, 2);
        }
        finally
        {
            RealKeyboard.ToggleNumLock();
        }

        WaitFor(() => Status() == HotkeyStatus.Ready, 2);
    }

    /// <summary>The reason why profiles may not use Shift with the number pad.</summary>
    [DesktopFact]
    public async Task ShiftWithTheNumPad_NeverArrives()
    {
        OpenGame("borderless");
        var key = new Hotkey(HotkeyModifiers.Shift, 0x61);
        var pressed = new ConcurrentQueue<Hotkey>();
        _device.Pressed += pressed.Enqueue;
        Assert.Equal(HotkeyRegistration.Registered, RunOnDevice(() => _device.Register(key)));
        try
        {
            RealKeyboard.Down(PhysicalKey.LeftShift, Game.ProcessId);
            RealKeyboard.Press(PhysicalKey.NumPad1, Game.ProcessId);
        }
        finally
        {
            RealKeyboard.Up(PhysicalKey.LeftShift);
        }

        await Task.Delay(300);
        output.WriteLine($"The window got key 0x{Game.Status().LastKey:X}");
        Assert.Empty(pressed);
    }

    [DesktopFact]
    public async Task Sounds_CanBeHeard()
    {
        var sounds = new CheatSounds(_log);
        foreach (CheatSound sound in Enum.GetValues<CheatSound>())
        {
            sounds.Play(sound);
            await Task.Delay(1000);
        }

        Assert.DoesNotContain(_log.Entries, e => e.Message.Contains("Sounds"));
    }

    private static void WaitFor(Func<bool> condition, int seconds = 5) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(seconds)));

    private void OpenGame(string mode)
    {
        Game.Send($"window {mode}");
        if (!SpinWait.SpinUntil(() => DesktopFixture.FrontProcessId == Game.ProcessId, TimeSpan.FromMilliseconds(500)))
        {
            DesktopFixture.Switch(Other, Game);
        }

        if (mode == "fullscreen")
        {
            WaitFor(() => Game.Status().Fullscreen);
        }

        WaitFor(() => _service.BindingsOf(_connector).All(b => b.Status == HotkeyStatus.Ready));
        Thread.Sleep(200); // Changing the screen mode can take the focus away for a moment.
        DesktopFixture.WaitForFront(Game, TimeSpan.FromSeconds(5));
        Thread.Sleep(100); // Windows reports the change a moment later.
    }

    private T RunOnDevice<T>(Func<T> function)
    {
        var result = new TaskCompletionSource<T>();
        Assert.True(_device.Post(() => result.SetResult(function())));
        return result.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    /// <summary>Remembers when a sound was asked for. Forty sounds in a row would only be annoying.</summary>
    private sealed class TimedSounds : ICheatSounds
    {
        public ConcurrentQueue<(CheatSound Sound, long Time)> Played { get; } = new();

        public void Play(CheatSound sound) => Played.Enqueue((sound, Stopwatch.GetTimestamp()));
    }
}
