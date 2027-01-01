using System.Collections.Concurrent;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Sessions;
using SoloMod.Core.Steam;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;
using SoloMod.UI.ViewModels;

namespace SoloMod.Tests.Ui;

/// <summary>A real host with one fake game, and the view models on top of it. The test is the thread of the window.</summary>
public sealed class TestHost : IAsyncDisposable
{
    public const int ProcessId = 42;
    public const ulong Code = FakeGame.Base + 0x100;
    public static readonly Hotkey F1 = new(HotkeyModifiers.None, 0x70);
    public static readonly Hotkey F2 = new(HotkeyModifiers.None, 0x71);
    public static readonly Hotkey F3 = new(HotkeyModifiers.None, 0x72);
    public static readonly Hotkey NumPad1 = new(HotkeyModifiers.None, 0x61);

    private readonly TempDirectory _directory = new();
    private readonly FakeTimeProvider _time = new();
    private readonly ConcurrentQueue<Action> _window = new();

    public TestHost()
    {
        Directory.CreateDirectory(Profiles);
        Game.Memory.Poke(Code, 1, 2, 3, 4, 5);
        Attach = _ => Task.FromResult(Game.Session);
        Host = new TrainerHost(
            new HostOptions(_directory.File("data"), Profiles, Steam) { ProcessNames = new FakeProcessNameSource() },
            Processes, Device, _ => new FakeCheatSounds(), _time, _ => Recovered,
            (request, ct) =>
            {
                Requests.Enqueue(request);
                return Attach(ct);
            });
        var launcher = new GameLauncher(Host.Log, () => false, Opened.Add, Opened.Add);
        Main = new MainViewModel(Host, launcher, Prompts, Shell, _window.Enqueue);
    }

    public FakeGame Game { get; } = new();

    public FakeProcessList Processes { get; } = new();

    public FakeHotkeyDevice Device { get; } = new();

    public FakePrompts Prompts { get; } = new();

    public FakeShell Shell { get; } = new();

    public List<string> Opened { get; } = [];

    public ConcurrentQueue<AttachRequest> Requests { get; } = new();

    public Func<CancellationToken, Task<TrainerSession>> Attach { get; set; }

    /// <summary>What an earlier run left in the game.</summary>
    public IReadOnlyList<(JournalEntry Entry, RestoreOutcome Outcome)> Recovered { get; set; } = [];

    public TrainerHost Host { get; }

    public MainViewModel Main { get; }

    public GameViewModel View => Main.SelectedGame!;

    public string SettingsPath => _directory.File(Path.Combine("data", "settings.json"));

    private string Profiles => _directory.File("profiles");

    private string Steam => _directory.File("steam");

    public CheatViewModel Cheat(string id) => View.Cheats.Single(c => c.Id == id);

    /// <summary>Runs what was posted to the window until the condition is true.</summary>
    public void WaitFor(Func<bool> condition) => Assert.True(
        SpinWait.SpinUntil(
            () =>
            {
                Pump();
                return condition();
            },
            TimeSpan.FromSeconds(5)));

    public void Pump()
    {
        while (_window.TryDequeue(out Action? action))
        {
            action();
        }
    }

    /// <summary>Long enough for work that should not have been started.</summary>
    public async Task SettleAsync()
    {
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(10);
            Pump();
        }
    }

    public static Task SettleWithoutPumpingAsync() => Task.Delay(200);

    public async Task StartAsync()
    {
        if (!Directory.EnumerateFiles(Profiles).Any())
        {
            Save("game");
        }

        await Main.StartAsync();
        WaitFor(() => Main.SelectedGame is not null && Main.ReloadCommand.IsEnabled);
    }

    public async Task StartWithGameAsync()
    {
        Processes.Run([ProcessId]);
        await StartAsync();
        Search();
        WaitFor(() => View.CanConnect);
    }

    public async Task StartAttachedAsync()
    {
        await StartWithGameAsync();
        Connect();
        WaitFor(() => View.State == ConnectionState.Attached && Cheat("health").CanUse);
    }

    /// <summary>Presses the button and says yes.</summary>
    public void Connect()
    {
        int asked = Prompts.Asked;
        View.ConnectCommand.Execute(null);
        WaitFor(() => Prompts.Asked == asked + 1);
        Prompts.Answer(true);
    }

    public void Search() => _time.Advance(TimeSpan.FromSeconds(1));

    public void Delete(string id) => File.Delete(Path.Combine(Profiles, $"{id}.json"));

    public void Save(string id, string title = "Game", string version = "777", string cheats = Cheats) => File.WriteAllText(
        Path.Combine(Profiles, $"{id}.json"),
        $$"""
        {
          "schema_version": 1, "game_id": "{{id}}", "title": "{{title}}", "steam_app_id": "10", "game_version": "{{version}}",
          "architecture": "x64", "process_name": "{{FakeGame.ModuleName}}", "default_module": "{{FakeGame.ModuleName}}",
          "cheats": [ {{cheats}} ]
        }
        """);

    /// <summary>Steam with the game of the profiles.</summary>
    public void InstallGame(string build = "777")
    {
        string apps = Path.Combine(Steam, "steamapps");
        Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"), "\"libraryfolders\" {}");
        File.WriteAllText(
            Path.Combine(apps, "appmanifest_10.acf"),
            $$"""
            "AppState" { "appid" "10" "name" "Game" "StateFlags" "4" "installdir" "Game" "buildid" "{{build}}" }
            """);
    }

    public async ValueTask DisposeAsync()
    {
        Game.Memory.BusyCode.Clear();
        await Host.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await Game.Session.DisposeAsync();
        Game.Dispose();
        _directory.Dispose();
    }

    public const string Cheats =
        """
        { "id": "health", "name": "Health", "type": "aob_patch", "hotkey": "F1", "pattern": "01 02 03 04 05",
          "patch_offset": 0, "expected_bytes": "01 02 03 04 05", "patch_bytes": "90 90 90 90 90" },
        { "id": "gold", "name": "Gold", "type": "pointer_write", "mode": "set", "hotkey": "NumPad1", "value_type": "int32",
          "base_offset": "0x800", "offsets": [], "default_value": 5, "min": 0, "max": 9999999, "step": 100 },
        { "id": "stamina", "name": "Stamina", "type": "pointer_write", "mode": "freeze", "hotkey": "F2", "value_type": "double",
          "base_offset": "0x900", "offsets": [], "default_value": 5, "min": 0, "max": 10, "step": 0.1 }
        """;
}

public sealed class FakePrompts : IUserPrompts
{
    private TaskCompletionSource<bool>? _question;

    public int Asked { get; private set; }

    public string? Title { get; private set; }

    public CancellationToken Closed { get; private set; }

    public List<string> Problems { get; } = [];

    /// <summary>Like a user who is faster than the dialog, this also works after it should have been closed.</summary>
    public void Answer(bool yes) => _question!.SetResult(yes);

    public Task<bool> ConfirmSinglePlayerAsync(string gameTitle, CancellationToken closed)
    {
        _question = new TaskCompletionSource<bool>();
        Title = gameTitle;
        Closed = closed;
        Asked++;
        return _question.Task;
    }

    public void ShowProblem(string text) => Problems.Add(text);
}

public sealed class FakeShell : IShell
{
    public bool IsElevated { get; set; }

    public int Restarts { get; private set; }

    public string? Copied { get; private set; }

    public int FoldersOpened { get; private set; }

    public void RestartAsAdministrator() => Restarts++;

    public void OpenProfileFolder() => FoldersOpened++;

    public void Copy(string text) => Copied = text;
}
