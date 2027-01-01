using System.Collections.ObjectModel;
using SoloMod.Core.Sessions;
using SoloMod.Core.Steam;

namespace SoloMod.UI.ViewModels;

/// <summary>Everything in the window.</summary>
public sealed class MainViewModel : ViewModel
{
    private readonly Services _services;
    private GameViewModel? _selectedGame;
    private bool _isLoading;
    private bool _isClosing;

    /// <param name="post">Runs an action on the thread of the window later. Can be called from any thread.</param>
    public MainViewModel(
        TrainerHost host, GameLauncher launcher, IUserPrompts prompts, IShell shell, Action<Action> post)
    {
        _services = new Services(host, launcher, prompts, shell, post);
        Log = new LogViewModel(_services);
        var games = new Feed<IReadOnlyList<HostedGame>>(() => host.Games, ShowGames, post);
        host.GamesChanged += games.Request;
        ReloadCommand = new Command(() => Load(() => host.ReloadAsync(CancellationToken.None)));
        OpenProfileFolderCommand = new Command(shell.OpenProfileFolder);
    }

    /// <summary>Sorted by title.</summary>
    public ObservableCollection<GameViewModel> Games { get; } = [];

    public GameViewModel? SelectedGame
    {
        get => _selectedGame;
        set => Set(ref _selectedGame, value);
    }

    public LogViewModel Log { get; }

    /// <summary>The profiles and Steam are being read.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (Set(ref _isLoading, value))
            {
                ReloadCommand.IsEnabled = !value && !IsClosing;
                Raise(nameof(IsEmpty));
            }
        }
    }

    public bool IsEmpty => !IsLoading && Games.Count == 0;

    /// <summary>The games are being put back, so nothing can be started any more.</summary>
    public bool IsClosing
    {
        get => _isClosing;
        private set => Set(ref _isClosing, value);
    }

    public Command ReloadCommand { get; }

    public Command OpenProfileFolderCommand { get; }

    /// <summary>Completes when the games are loaded, or when that failed and the user was told.</summary>
    public Task StartAsync() => Load(() => _services.Host.StartAsync(CancellationToken.None));

    /// <summary>Saves what the user chose and undoes everything in the games.</summary>
    /// <returns>The names of the cheats whose code could not be taken out of the game.</returns>
    public async Task<IReadOnlyList<string>> CloseAsync()
    {
        IsClosing = true;
        ReloadCommand.IsEnabled = false;
        ILookup<string, string> names = Games.SelectMany(g => g.Cheats).ToLookup(c => c.Id, c => c.Name);
        IReadOnlyList<string> left = await CloseGamesAsync().ConfigureAwait(false);
        return [.. left.Select(id => names[id].FirstOrDefault(id))];
    }

    /// <summary>The same without the window. Can be called from any thread, and does not need the one of the window.</summary>
    internal async Task<IReadOnlyList<string>> CloseGamesAsync()
    {
        await _services.Saved.ConfigureAwait(false);
        return await _services.Host.CloseAsync().ConfigureAwait(false);
    }

    private Task Load(Func<Task> load)
    {
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IsLoading = true;
        _services.Run(
            async () =>
            {
                try
                {
                    await load().ConfigureAwait(false);
                    return true;
                }
                finally
                {
                    loaded.SetResult();
                }
            },
            (_, error) =>
            {
                IsLoading = false;
                if (error is not null and not OperationCanceledException and not ObjectDisposedException)
                {
                    _services.Prompts.ShowProblem($"โหลดรายชื่อเกมไม่สำเร็จ: {error.Message}");
                }
            });
        return loaded.Task;
    }

    private void ShowGames(IReadOnlyList<HostedGame> games)
    {
        foreach (GameViewModel old in Games.Where(g => games.All(n => n.Connector != g.Connector)).ToList())
        {
            old.Remove();
            Games.Remove(old);
        }

        for (int i = 0; i < games.Count; i++)
        {
            int known = Games.ToList().FindIndex(g => g.Connector == games[i].Connector);
            if (known < 0)
            {
                Games.Insert(i, new GameViewModel(_services, games[i]));
                continue;
            }

            Games[known].Update(games[i]);
            if (known != i)
            {
                Games.Move(known, i);
            }
        }

        if (SelectedGame is null || !Games.Contains(SelectedGame))
        {
            SelectedGame = Games.FirstOrDefault();
        }

        Raise(nameof(IsEmpty));
    }
}
