using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Core.Steam;

namespace SoloMod.UI.ViewModels;

/// <summary>One game with its connection and cheats.</summary>
public sealed class GameViewModel : ViewModel
{
    private sealed record Snapshot(
        GameProfile Profile, ConnectionState State, IReadOnlyList<string> PatchesLeft, CheatRunner? Runner,
        IReadOnlyList<CheatState> Cheats);

    private readonly Services _services;
    private readonly GameConnector _connector;
    private readonly Feed<Snapshot> _feed;

    private HostedGame _game;
    private GameProfile? _profile;
    private CheatRunner? _runner;

    /// <summary>The question that is open. Cancelled from any thread as soon as the state changes.</summary>
    private CancellationTokenSource? _question;
    private CancellationTokenSource? _attaching;

    private string _title;
    private ConnectionState _state;
    private string _statusText = "";
    private string? _problem;
    private string? _versionWarning;
    private bool _canPlay;
    private bool _canConnect;
    private bool _canCancel;
    private bool _canRestartAsAdministrator;
    private string _connectText = "เชื่อมต่อ";
    private IReadOnlyList<CheatViewModel> _cheats = [];

    internal GameViewModel(Services services, HostedGame game)
    {
        _services = services;
        _game = game;
        _connector = game.Connector;
        _title = _connector.Profile.Title;
        _feed = new Feed<Snapshot>(Read, Apply, services.Post);
        PlayCommand = new Command(Play);
        ConnectCommand = new Command(Connect);
        CancelCommand = new Command(() => _attaching?.Cancel());
        RestartAsAdministratorCommand = new Command(services.Shell.RestartAsAdministrator);
        _connector.StateChanged += OnStateChanged;
        _connector.ProfileReplaced += _feed.Request;
        services.Host.Hotkeys.BindingsChanged += OnBindingsChanged;
        services.Host.Hotkeys.Triggered += OnTriggered;
        ShowState(ConnectionState.Waiting, []);
        _feed.Request();
    }

    public string Title
    {
        get => _title;
        private set => Set(ref _title, value);
    }

    public ConnectionState State
    {
        get => _state;
        private set
        {
            if (Set(ref _state, value))
            {
                Raise(nameof(IsConnected));
            }
        }
    }

    public bool IsConnected => State == ConnectionState.Attached;

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    /// <summary>Something that the user should know or do.</summary>
    public string? Problem
    {
        get => _problem;
        private set => Set(ref _problem, value);
    }

    public string? VersionWarning
    {
        get => _versionWarning;
        private set => Set(ref _versionWarning, value);
    }

    public bool CanPlay
    {
        get => _canPlay;
        private set => Set(ref _canPlay, value);
    }

    public bool CanConnect
    {
        get => _canConnect;
        private set => Set(ref _canConnect, value);
    }

    public bool CanCancel
    {
        get => _canCancel;
        private set => Set(ref _canCancel, value);
    }

    public bool CanRestartAsAdministrator
    {
        get => _canRestartAsAdministrator;
        private set => Set(ref _canRestartAsAdministrator, value);
    }

    public string ConnectText
    {
        get => _connectText;
        private set => Set(ref _connectText, value);
    }

    public IReadOnlyList<CheatViewModel> Cheats
    {
        get => _cheats;
        private set => Set(ref _cheats, value);
    }

    public Command PlayCommand { get; }

    /// <summary>Asks first. There is no way to connect without the question.</summary>
    public Command ConnectCommand { get; }

    public Command CancelCommand { get; }

    public Command RestartAsAdministratorCommand { get; }

    internal GameConnector Connector => _connector;

    /// <summary>After the profiles and Steam were read again.</summary>
    internal void Update(HostedGame game)
    {
        _game = game;
        ShowState(State, []);
        _feed.Request();
    }

    /// <summary>The game is no longer in the list.</summary>
    internal void Remove()
    {
        _connector.StateChanged -= OnStateChanged;
        _connector.ProfileReplaced -= _feed.Request;
        _services.Host.Hotkeys.BindingsChanged -= OnBindingsChanged;
        _services.Host.Hotkeys.Triggered -= OnTriggered;
        Interlocked.Exchange(ref _question, null)?.Cancel();
        UseRunner(null);
        foreach (CheatViewModel cheat in Cheats)
        {
            cheat.Remove();
        }
    }

    private void OnStateChanged(ConnectionState state)
    {
        // At once and not with the next update, because by then there can already be another process.
        Volatile.Read(ref _question)?.Cancel();
        _feed.Request();
    }

    private void OnBindingsChanged(GameConnector connector)
    {
        if (connector == _connector)
        {
            _feed.Request();
        }
    }

    private void OnTriggered(GameConnector connector, string cheatId, TriggerResult result)
    {
        if (connector == _connector)
        {
            _services.Post(() => Cheats.FirstOrDefault(c => c.Id == cheatId)?.ShowTriggered(result));
            _feed.Request();
        }
    }

    private void OnFreezeStateChanged(string cheatId, FreezeState state) => _feed.Request();

    /// <summary>Not on the thread of the window, because parts of the core are locked while a patch is written.</summary>
    private Snapshot Read()
    {
        GameProfile profile = _connector.Profile;
        CheatRunner? runner = _connector.Cheats;
        IReadOnlyCollection<string> active = runner?.ActiveCheats ?? [];
        Dictionary<string, HotkeyStatus> hotkeys =
            _services.Host.Hotkeys.BindingsOf(_connector).ToDictionary(b => b.CheatId, b => b.Status);
        return new Snapshot(
            profile, _connector.State, _connector.PatchesLeft, runner,
            [
                .. profile.Cheats.Select(cheat => new CheatState(
                    active.Contains(cheat.Id),
                    runner?.FreezeStateOf(cheat.Id),
                    cheat is ValueCheat value ? _services.Host.Settings.ValueOf(profile, value) : null,
                    _services.Host.Settings.HotkeyOf(profile, cheat),
                    hotkeys.TryGetValue(cheat.Id, out HotkeyStatus status) ? status : null)),
            ]);
    }

    private void Apply(Snapshot now)
    {
        if (now.Profile != _profile)
        {
            _profile = now.Profile;
            Title = now.Profile.Title;
            foreach (CheatViewModel old in Cheats)
            {
                old.Remove();
            }

            Cheats =
            [
                .. now.Profile.Cheats.Zip(
                    now.Cheats, (cheat, state) => new CheatViewModel(_services, now.Profile, cheat, state, _feed.Request)),
            ];
        }

        UseRunner(now.Runner);
        foreach ((CheatViewModel cheat, CheatState state) in Cheats.Zip(now.Cheats))
        {
            cheat.Update(now.Runner, state);
        }

        if (now.State != State)
        {
            Problem = null;
        }

        ShowState(now.State, now.PatchesLeft);
    }

    private void UseRunner(CheatRunner? runner)
    {
        if (runner == _runner)
        {
            return;
        }

        if (_runner is not null)
        {
            _runner.FreezeStateChanged -= OnFreezeStateChanged;
        }

        _runner = runner;
        if (runner is not null)
        {
            runner.FreezeStateChanged += OnFreezeStateChanged;
            _feed.Request(); // Something may have changed before the handler was there.
        }
    }

    private void ShowState(ConnectionState state, IReadOnlyList<string> patchesLeft)
    {
        State = state;
        bool isElevated = _services.Shell.IsElevated;
        StatusText = state switch
        {
            ConnectionState.Waiting => _game.IsInstalled ? "ติดตั้งแล้ว รอเปิดเกม" : "ยังไม่ได้ติดตั้งใน Steam",
            ConnectionState.AwaitingConfirmation => "พบเกมแล้ว",
            ConnectionState.Attaching => "กำลังเชื่อมต่อ",
            ConnectionState.Attached => "เชื่อมต่อแล้ว",
            ConnectionState.Blocked => "พบ Anti-Cheat หยุดเขียนทุกอย่างแล้ว ให้ปิดเกม",
            ConnectionState.AccessDenied => isElevated ? "Windows ไม่ให้เข้าถึงเกมนี้" : "เกมน่าจะรันเป็น Admin",
            _ => "เชื่อมต่อไม่สำเร็จ ดูสาเหตุใน Log",
        };
        if (patchesLeft.Count > 0)
        {
            IEnumerable<string> names = patchesLeft.Select(id => Cheats.FirstOrDefault(c => c.Id == id)?.Name ?? id);
            Problem = $"โค้ดที่แก้ยังอยู่ในเกม ต้องเปิดเกมใหม่: {string.Join(", ", names)}";
        }

        VersionWarning = _game.VersionMatches ? null : "เวอร์ชันเกมไม่ตรงกับ Profile";
        CanPlay = state == ConnectionState.Waiting && _game.IsInstalled &&
                  GameLauncher.IsSteamGame(_connector.Profile.SteamAppId);
        CanConnect = state is ConnectionState.AwaitingConfirmation or ConnectionState.Failed && _question is null;
        ConnectText = state == ConnectionState.Failed ? "ลองใหม่" : "เชื่อมต่อ";
        CanCancel = state == ConnectionState.Attaching && _attaching is not null;
        CanRestartAsAdministrator = state == ConnectionState.AccessDenied && !isElevated;
    }

    private void Play()
    {
        string id = _connector.Profile.SteamAppId;
        Problem = null;
        _services.Run(
            () => Task.FromResult(_services.Launcher.LaunchSteamGame(id)),
            (started, _) => Problem = started ? null : "เปิดเกมไม่สำเร็จ ดูสาเหตุใน Log");
    }

    private void Connect()
    {
        if (!CanConnect || _connector.FoundProcessId is not { } processId)
        {
            return;
        }

        var question = new CancellationTokenSource();
        CancellationToken closed = question.Token;
        Volatile.Write(ref _question, question);
        Problem = null;
        CanConnect = false;
        if (_connector.FoundProcessId != processId)
        {
            question.Cancel(); // The game was restarted before the handler could know about the question.
        }

        Task<bool> answer = _services.Prompts.ConfirmSinglePlayerAsync(Title, closed);
        _services.Run(
            () => answer,
            (yes, _) =>
            {
                Interlocked.CompareExchange(ref _question, null, question);
                if (yes && !closed.IsCancellationRequested)
                {
                    Attach(processId);
                }

                _feed.Request();
            });
    }

    private void Attach(int processId)
    {
        var attaching = new CancellationTokenSource();
        _attaching = attaching;
        _services.Run(
            async () =>
            {
                await _services.Host.ConfirmAsync(_connector, processId, attaching.Token).ConfigureAwait(false);
                return true;
            },
            (_, error) =>
            {
                _attaching = null;
                attaching.Dispose();
                if (error is InvalidOperationException and not ObjectDisposedException)
                {
                    Problem = "เชื่อมต่อไม่ได้ เพราะเกมเปิดใหม่ไปแล้ว หรือกำลังเชื่อมต่อกับ Profile อื่นอยู่";
                }

                _feed.Request();
            });
    }
}
