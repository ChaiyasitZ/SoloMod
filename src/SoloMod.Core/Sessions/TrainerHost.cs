using System.Diagnostics;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Safety;
using SoloMod.Core.Settings;
using SoloMod.Core.Steam;

namespace SoloMod.Core.Sessions;

/// <param name="DataDirectory">For the settings and the patch journal. It is created when needed.</param>
/// <param name="SteamDirectory">Null when Steam is not installed.</param>
public sealed record HostOptions(string DataDirectory, string ProfileDirectory, string? SteamDirectory)
{
    public IProcessNameSource ProcessNames { get; init; } = new SystemProcessNameSource();
}

/// <param name="VersionMatches">False only when both versions are known and differ, so the cheats may not fit.</param>
public sealed record HostedGame(GameConnector Connector, bool IsInstalled, bool VersionMatches);

/// <summary>Everything except the window: all games with their connections, hotkeys, settings and the log.</summary>
public sealed class TrainerHost
{
    private readonly HostOptions _options;
    private readonly IProcessList _processes;
    private readonly IHotkeyDevice _device;
    private readonly TimeProvider _time;
    private readonly Func<PatchJournal, IReadOnlyList<(JournalEntry Entry, RestoreOutcome Outcome)>> _recover;
    private readonly Func<AttachRequest, CancellationToken, Task<TrainerSession>> _attach;
    private readonly ProfileLoader _loader;

    private readonly CancellationTokenSource _stop = new();

    /// <summary>Starting, reloading and closing take turns.</summary>
    private readonly SemaphoreSlim _turn = new(1, 1);
    private bool _started;

    // Under the lock.
    private readonly Lock _lock = new();
    private readonly Dictionary<int, GameConnector> _confirming = [];
    private IReadOnlyList<HostedGame> _games = [];
    private Task<IReadOnlyList<string>>? _closing;

    /// <param name="device">Disposed by <see cref="CloseAsync"/>.</param>
    public TrainerHost(
        HostOptions options, IProcessList processes, IHotkeyDevice device, Func<ActivityLog, ICheatSounds> createSounds,
        TimeProvider time)
        : this(
            options, processes, device, createSounds, time,
            journal => CrashRecovery.Recover(journal, options.ProcessNames),
            (request, ct) => TrainerSession.AttachAsync(
                request, new SessionOptions(JournalPath(options)) { ProcessNames = options.ProcessNames }, ct))
    {
    }

    internal TrainerHost(
        HostOptions options, IProcessList processes, IHotkeyDevice device, Func<ActivityLog, ICheatSounds> createSounds,
        TimeProvider time,
        Func<PatchJournal, IReadOnlyList<(JournalEntry Entry, RestoreOutcome Outcome)>> recover,
        Func<AttachRequest, CancellationToken, Task<TrainerSession>> attach)
    {
        _options = options;
        _processes = processes;
        _device = device;
        _time = time;
        _recover = recover;
        _attach = attach;
        _loader = new ProfileLoader(options.ProfileDirectory);
        Log = new ActivityLog(time);
        Settings = new UserSettings(Path.Combine(options.DataDirectory, "settings.json"), Log);
        Hotkeys = new HotkeyService(device, createSounds(Log), Log, Settings);
    }

    /// <summary>Raised on a background thread after <see cref="Games"/> was replaced.</summary>
    public event Action? GamesChanged;

    public ActivityLog Log { get; }

    public UserSettings Settings { get; }

    public HotkeyService Hotkeys { get; }

    /// <summary>Sorted by title.</summary>
    public IReadOnlyList<HostedGame> Games
    {
        get
        {
            lock (_lock)
            {
                return _games;
            }
        }
    }

    /// <summary>
    /// Call this once. First undoes what a crash left in a running game, because after that the journal also contains the
    /// patches of this run. Then loads the profiles and starts looking for the games.
    /// </summary>
    public Task StartAsync(CancellationToken ct) => InTurnAsync(
        async token =>
        {
            if (_started)
            {
                throw new InvalidOperationException("The host was started already.");
            }

            _started = true;
            Recover();
            token.ThrowIfCancellationRequested();
            await UpdateGamesAsync(token).ConfigureAwait(false);
        },
        ct);

    /// <summary>
    /// Reads the profiles and Steam again. Cheats of the profiles that are still there are switched off. A game that is
    /// attached stays in the list even if its profile is gone.
    /// </summary>
    public Task ReloadAsync(CancellationToken ct) => InTurnAsync(
        token => _started ? UpdateGamesAsync(token) : throw new InvalidOperationException("Start the host first."), ct);

    /// <summary>
    /// Call this only when the user has just confirmed that they play alone and offline. Completes when attaching
    /// succeeded or failed; the result is the state of the connector.
    /// </summary>
    /// <param name="processId">The process that the user was asked about.</param>
    /// <exception cref="InvalidOperationException">
    /// The process is no longer the one that was found, or another profile uses it.
    /// </exception>
    public async Task ConfirmAsync(GameConnector game, int processId, CancellationToken ct)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_closing is not null, this);
            if (_games.All(g => g.Connector != game))
            {
                throw new InvalidOperationException($"\"{game.Profile.Title}\" is no longer in the list.");
            }

            if (_games.Any(g => g.Connector != game && g.Connector.ProcessId == processId) ||
                !_confirming.TryAdd(processId, game))
            {
                throw new InvalidOperationException($"Process {processId} is already used by a profile.");
            }
        }

        try
        {
            await game.ConfirmSinglePlayerAsync(processId, ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                _confirming.Remove(processId);
            }
        }
    }

    /// <summary>
    /// Gives the hotkeys back, undoes everything in the games and disposes the device. Can be called again for the same
    /// result.
    /// </summary>
    /// <returns>The cheats whose code could not be taken out of the game, which should be restarted then.</returns>
    public Task<IReadOnlyList<string>> CloseAsync()
    {
        lock (_lock)
        {
            return _closing ??= Task.Run(CloseGamesAsync);
        }
    }

    private static string JournalPath(HostOptions options) => Path.Combine(options.DataDirectory, "journal.json");

    private async Task InTurnAsync(Func<CancellationToken, Task> action, CancellationToken ct)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_closing is not null, this);
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        await _turn.WaitAsync(cancellation.Token).ConfigureAwait(false);
        try
        {
            await Task.Run(() => action(cancellation.Token), cancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
        }
    }

    private void Recover()
    {
        IReadOnlyList<(JournalEntry Entry, RestoreOutcome Outcome)> results;
        try
        {
            results = _recover(new PatchJournal(JournalPath(_options)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Write(
                LogLevel.Error,
                $"The list of changed code cannot be read. If SoloMod crashed during a game, restart that game. {error.Message}");
            return;
        }

        foreach (var cheat in results.GroupBy(r => (r.Entry.ProcessId, r.Entry.CheatId)))
        {
            string code = $"The code that \"{cheat.Key.CheatId}\" changed in an earlier run";
            (LogLevel level, string text) = cheat.Max(r => r.Outcome) switch
            {
                RestoreOutcome.Failed or RestoreOutcome.Blocked =>
                    (LogLevel.Error, $"{code} could not be put back. Restart the game."),
                RestoreOutcome.Conflict => (LogLevel.Warning, $"{code} was changed by something else, so it was left alone."),
                RestoreOutcome.TargetExited => (LogLevel.Info, $"{code} is gone, because the game was closed."),
                _ => (LogLevel.Info, $"{code} was put back."),
            };
            Log.Write(level, text);
        }
    }

    private async Task UpdateGamesAsync(CancellationToken ct)
    {
        IReadOnlyList<GameProfile> profiles = LoadProfiles();
        SteamScan steam = SteamLibraryScanner.Scan(_options.SteamDirectory);
        foreach (string problem in steam.Problems)
        {
            Log.Write(LogLevel.Warning, problem);
        }

        ct.ThrowIfCancellationRequested();
        var connectors = new List<GameConnector>();
        foreach (GameConnector connector in Games.Select(g => g.Connector))
        {
            if (profiles.FirstOrDefault(p => p.GameId == connector.Profile.GameId) is { } profile)
            {
                await connector.ReplaceProfileAsync(profile).ConfigureAwait(false);
                connectors.Add(connector);
            }
            else if (TryRemove(connector))
            {
                Hotkeys.Unwatch(connector);
                await connector.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                Log.Write(
                    LogLevel.Warning,
                    $"{connector.Profile.Title}: the old profile stays until the game is closed, because the new one cannot be used.");
                connectors.Add(connector);
            }
        }

        List<GameConnector> added =
        [
            .. profiles.Where(p => connectors.TrueForAll(c => c.Profile.GameId != p.GameId))
                .Select(p => new GameConnector(p, _processes, Log, _time, _attach)),
        ];
        connectors.AddRange(added);
        connectors.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Profile.Title, b.Profile.Title));
        IReadOnlyList<CatalogEntry> catalog = GameCatalog.Build([.. connectors.Select(c => c.Profile)], steam, _processes);
        lock (_lock)
        {
            _games =
            [
                .. connectors.Zip(catalog, (c, entry) => new HostedGame(c, entry.InstalledVersion is not null, entry.VersionMatches)),
            ];
        }

        foreach (GameConnector connector in added)
        {
            Hotkeys.Watch(connector);
        }

        try
        {
            GamesChanged?.Invoke();
        }
        catch (Exception error)
        {
            Trace.TraceError($"A handler for the list of games failed: {error}");
        }

        foreach (GameConnector connector in added)
        {
            connector.Start();
        }
    }

    private IReadOnlyList<GameProfile> LoadProfiles()
    {
        if (!Directory.Exists(_options.ProfileDirectory))
        {
            Log.Write(LogLevel.Warning, $"There is no folder for profiles: {_options.ProfileDirectory}");
        }

        LoadedProfiles loaded = _loader.Load();
        foreach ((LogLevel level, ProfileMessage message) in loaded.Errors.Select(m => (LogLevel.Error, m))
                     .Concat(loaded.Warnings.Select(m => (LogLevel.Warning, m))))
        {
            string field = message.Field.Length == 0 ? "" : $"{message.Field}: ";
            Log.Write(level, $"{message.FileName}: {field}{message.Text}");
        }

        return loaded.Profiles;
    }

    /// <summary>Takes the game out of the list, unless something is or may soon be changed in it.</summary>
    private bool TryRemove(GameConnector connector)
    {
        lock (_lock)
        {
            if (_confirming.ContainsValue(connector) || connector.PatchesLeft.Count > 0 ||
                connector.State is ConnectionState.Attaching or ConnectionState.Attached)
            {
                return false;
            }

            _games = [.. _games.Where(g => g.Connector != connector)];
            return true;
        }
    }

    private async Task<IReadOnlyList<string>> CloseGamesAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _turn.WaitAsync().ConfigureAwait(false);
        GameConnector[] games = [.. Games.Select(g => g.Connector)];
        try
        {
            await Hotkeys.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await Task.WhenAll(games.Select(g => g.DisposeAsync().AsTask())).ConfigureAwait(false);
            }
            finally
            {
                _device.Dispose();
            }
        }

        return [.. games.SelectMany(g => g.PatchesLeft)];
    }
}
