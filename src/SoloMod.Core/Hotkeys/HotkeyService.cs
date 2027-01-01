using System.Diagnostics;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Core.Settings;

namespace SoloMod.Core.Hotkeys;

public enum HotkeyStatus
{
    /// <summary>The game is not attached.</summary>
    Inactive,

    /// <summary>Works while the game is in front.</summary>
    Ready,
    TakenByOtherProgram,

    /// <summary>An earlier cheat of the profile has the same hotkey.</summary>
    Duplicate,

    /// <summary>Works again as soon as NumLock is on.</summary>
    NumLockOff,
    Failed,
}

public sealed record HotkeyBinding(string CheatId, Hotkey Hotkey, HotkeyStatus Status);

/// <summary>
/// Registers the hotkeys of the attached game that is in front, and nothing otherwise. One service is enough for all games.
/// </summary>
public sealed class HotkeyService : IAsyncDisposable
{
    private readonly IHotkeyDevice _device;
    private readonly ICheatSounds _sounds;
    private readonly ActivityLog _log;
    private readonly ICheatChoices _choices;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();

    // Under the lock.
    private readonly Dictionary<GameConnector, WatchedGame> _watched = [];
    private readonly HashSet<(GameConnector Game, string CheatId)> _busy = [];
    private Task _unfinished = Task.CompletedTask;
    private bool _disposed;

    // Only on the thread of the device.
    private readonly List<Hotkey> _registered = [];
    private WatchedGame? _front;

    public HotkeyService(IHotkeyDevice device, ICheatSounds sounds, ActivityLog log, ICheatChoices choices)
    {
        _device = device;
        _sounds = sounds;
        _log = log;
        _choices = choices;
        choices.HotkeysChanged += OnHotkeysChanged;
        device.ForegroundChanged += Refresh;
        device.NumLockChanged += Refresh;
        device.Pressed += OnPressed;
    }

    /// <summary>Raised on the thread of the device. Handlers must not wait for anything that needs this thread.</summary>
    public event Action<GameConnector>? BindingsChanged;

    /// <summary>A hotkey was used. The text is the cheat ID. Raised on a background thread.</summary>
    public event Action<GameConnector, string, TriggerResult>? Triggered;

    public void Watch(GameConnector game)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var watched = new WatchedGame(game, () => _device.Post(Refresh));
            if (!_watched.TryAdd(game, watched))
            {
                return;
            }

            watched.Bindings = CreateBindings(watched, attached: false);
            watched.Subscribe();
        }

        _device.Post(Refresh);
    }

    public void Unwatch(GameConnector game)
    {
        lock (_lock)
        {
            if (!_watched.Remove(game, out WatchedGame? watched))
            {
                return;
            }

            watched.Unsubscribe();
        }

        _device.Post(Refresh);
    }

    /// <summary>
    /// The cheats with a hotkey, in the order of the profile. A key that could not be registered keeps its status while
    /// another window is in front, because that is when the user looks at it.
    /// </summary>
    public IReadOnlyList<HotkeyBinding> BindingsOf(GameConnector game)
    {
        lock (_lock)
        {
            return _watched.TryGetValue(game, out WatchedGame? watched) ? watched.Bindings : [];
        }
    }

    /// <summary>Gives all keys back and waits for cheats that are being switched. Does not dispose the device.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (!_disposed)
            {
                _disposed = true;
                foreach (WatchedGame watched in _watched.Values)
                {
                    watched.Unsubscribe();
                }

                _watched.Clear();
            }
        }

        _choices.HotkeysChanged -= OnHotkeysChanged;
        await _stop.CancelAsync().ConfigureAwait(false);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_device.Post(() =>
            {
                _device.ForegroundChanged -= Refresh;
                _device.NumLockChanged -= Refresh;
                _device.Pressed -= OnPressed;
                Refresh();
                released.SetResult();
            }))
        {
            await released.Task.ConfigureAwait(false);
        }

        Task unfinished;
        lock (_lock)
        {
            unfinished = _unfinished;
        }

        await unfinished.ConfigureAwait(false);
    }

    private static void Raise(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            Trace.TraceError($"A hotkey handler failed: {error}");
        }
    }

    private IEnumerable<Hotkey> HotkeysOf(GameProfile profile) =>
        profile.Cheats.Select(c => _choices.HotkeyOf(profile, c)).OfType<Hotkey>().Distinct();

    private void OnHotkeysChanged(string gameId) => _device.Post(Refresh);

    /// <summary>Brings everything in line with the window in front and the state of the games.</summary>
    private void Refresh()
    {
        WatchedGame[] games;
        lock (_lock)
        {
            games = [.. _watched.Values];
        }

        int foreground = _device.ForegroundProcessId;
        WatchedGame? front = foreground == 0 ? null : games.FirstOrDefault(g => g.Connector.ProcessId == foreground);
        Hotkey[] wanted = front is null ? [] : [.. HotkeysOf(front.Connector.Profile)];

        // Everything of the last game goes first, because the next one may use the same keys.
        foreach (Hotkey hotkey in _registered.Where(h => front != _front || !wanted.Contains(h)).ToList())
        {
            _device.Unregister(hotkey);
            _registered.Remove(hotkey);
        }

        _front = front;
        foreach (Hotkey hotkey in wanted.Except(_registered).ToList())
        {
            HotkeyRegistration result = _device.Register(hotkey);
            if (result == HotkeyRegistration.Registered)
            {
                _registered.Add(hotkey);
                front!.Problems.Remove(hotkey);
            }
            else
            {
                front!.Problems[hotkey] = result;
            }
        }

        foreach (WatchedGame game in games)
        {
            Update(game);
        }
    }

    private void Update(WatchedGame game)
    {
        CheatRunner? cheats = game.Connector.Cheats;
        if (cheats is null)
        {
            game.Problems.Clear();
        }
        else
        {
            Prepare(game, cheats);
        }

        IReadOnlyList<HotkeyBinding> before = game.Bindings;
        IReadOnlyList<HotkeyBinding> after = CreateBindings(game, attached: cheats is not null);
        if (after.SequenceEqual(before))
        {
            return;
        }

        lock (_lock)
        {
            game.Bindings = after;
        }

        foreach (HotkeyBinding binding in after.Except(before))
        {
            if (Explain(binding.Status) is { } problem)
            {
                _log.Write(
                    LogLevel.Warning,
                    $"{game.Connector.Profile.Title}: {binding.Hotkey} does not work for \"{binding.CheatId}\", because {problem}.");
            }
        }

        Raise(() => BindingsChanged?.Invoke(game.Connector));
    }

    /// <summary>Starts the early search for cheats that did not have a hotkey until now.</summary>
    private void Prepare(WatchedGame game, CheatRunner cheats)
    {
        if (cheats != game.PreparedRunner)
        {
            game.PreparedRunner = cheats;
            game.PreparedCheats.Clear();
        }

        GameProfile profile = game.Connector.Profile;
        string[] added =
        [
            .. profile.Cheats.Where(c => _choices.HotkeyOf(profile, c) is not null).Select(c => c.Id).Where(game.PreparedCheats.Add),
        ];
        if (added.Length > 0)
        {
            RunInBackground(() => cheats.PrepareAsync(added, _stop.Token));
        }
    }

    private static string? Explain(HotkeyStatus status) => status switch
    {
        HotkeyStatus.TakenByOtherProgram => "another program uses it",
        HotkeyStatus.Duplicate => "another cheat uses it",
        HotkeyStatus.NumLockOff => "NumLock is off",
        HotkeyStatus.Failed => "Windows refused it",
        _ => null,
    };

    private IReadOnlyList<HotkeyBinding> CreateBindings(WatchedGame game, bool attached)
    {
        var seen = new HashSet<Hotkey>();
        var bindings = new List<HotkeyBinding>();
        GameProfile profile = game.Connector.Profile;
        foreach (Cheat cheat in profile.Cheats)
        {
            if (_choices.HotkeyOf(profile, cheat) is { } hotkey)
            {
                HotkeyStatus status =
                    !seen.Add(hotkey) ? HotkeyStatus.Duplicate
                    : !attached ? HotkeyStatus.Inactive
                    : game.Problems.TryGetValue(hotkey, out HotkeyRegistration problem)
                        ? problem == HotkeyRegistration.TakenByOtherProgram ? HotkeyStatus.TakenByOtherProgram : HotkeyStatus.Failed
                    : hotkey.IsNumPad && !_device.IsNumLockOn ? HotkeyStatus.NumLockOff
                    : HotkeyStatus.Ready;
                bindings.Add(new HotkeyBinding(cheat.Id, hotkey, status));
            }
        }

        return bindings;
    }

    private void OnPressed(Hotkey hotkey)
    {
        // The press can have waited in the queue while the user switched to another window.
        if (_front?.Connector is not { } game || game.ProcessId is not { } processId ||
            processId != _device.ForegroundProcessId || game.Cheats is not { } cheats)
        {
            return;
        }

        GameProfile profile = game.Profile;
        if (profile.Cheats.FirstOrDefault(c => _choices.HotkeyOf(profile, c) == hotkey) is not { } cheat)
        {
            return;
        }

        string cheatId = cheat.Id;
        GameValue? value = cheat is ValueCheat withValue ? _choices.ValueOf(profile, withValue) : null;

        lock (_lock)
        {
            if (_disposed || !_busy.Add((game, cheatId)))
            {
                return; // Impatient presses must not add up to on, off, on.
            }
        }

        RunInBackground(() => TriggerAsync(game, cheats, cheatId, value));
    }

    private async Task TriggerAsync(GameConnector game, CheatRunner cheats, string cheatId, GameValue? value)
    {
        TriggerResult result;
        try
        {
            result = await cheats.TriggerAsync(cheatId, value, _stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            result = TriggerResult.Failed; // The cheat runner has logged why.
        }
        finally
        {
            lock (_lock)
            {
                _busy.Remove((game, cheatId));
            }
        }

        if (_stop.IsCancellationRequested)
        {
            return;
        }

        _sounds.Play(result switch
        {
            TriggerResult.Off => CheatSound.Off,
            TriggerResult.Failed => CheatSound.Error,
            _ => CheatSound.On,
        });
        Raise(() => Triggered?.Invoke(game, cheatId, result));
    }

    private void RunInBackground(Func<Task> action)
    {
        lock (_lock)
        {
            _unfinished = Task.WhenAll(_unfinished, Task.Run(async () =>
            {
                try
                {
                    await action().ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The service is being disposed.
                }
            }));
        }
    }

    private sealed class WatchedGame(GameConnector connector, Action changed)
    {
        public GameConnector Connector { get; } = connector;

        /// <summary>The latest attempts that did not succeed.</summary>
        public Dictionary<Hotkey, HotkeyRegistration> Problems { get; } = [];

        public IReadOnlyList<HotkeyBinding> Bindings { get; set; } = [];

        public CheatRunner? PreparedRunner { get; set; }

        public HashSet<string> PreparedCheats { get; } = [];

        public void Subscribe()
        {
            Connector.StateChanged += OnStateChanged;
            Connector.ProfileReplaced += changed;
        }

        public void Unsubscribe()
        {
            Connector.StateChanged -= OnStateChanged;
            Connector.ProfileReplaced -= changed;
        }

        private void OnStateChanged(ConnectionState state) => changed();
    }
}
