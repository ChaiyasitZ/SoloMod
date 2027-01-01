using System.Diagnostics;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Safety;

namespace SoloMod.Core.Sessions;

public enum ConnectionState
{
    /// <summary>The game is not running.</summary>
    Waiting,

    /// <summary>The game was found. Nothing happens until the user confirms playing alone.</summary>
    AwaitingConfirmation,
    Attaching,
    Attached,

    /// <summary>Anti-cheat was found. Nothing is written.</summary>
    Blocked,

    /// <summary>The game probably runs as administrator.</summary>
    AccessDenied,

    /// <summary>Attaching failed for another reason, which is in the log.</summary>
    Failed,
}

/// <summary>
/// Looks for the game of one profile and holds the session while it is attached. Every attach needs its own
/// confirmation, because the answer is forgotten as soon as the process is gone.
/// </summary>
public sealed class GameConnector : IAsyncDisposable
{
    private static readonly TimeSpan SearchInterval = TimeSpan.FromSeconds(1);

    private readonly IProcessList _processes;
    private readonly ActivityLog _log;
    private readonly TimeProvider _time;
    private readonly Func<AttachRequest, CancellationToken, Task<TrainerSession>> _attach;
    private readonly PatchLeftovers _leftovers;

    private readonly Lock _lock = new();
    private readonly Queue<ConnectionState> _unraised = new();
    private ConnectionState _state = ConnectionState.Waiting;
    private bool _raising;
    private bool _disposed;
    private ITimer? _timer;
    private int _searching;
    private bool _searchFailed;

    private ProcessEntry? _process;
    private ProcessEntry? _endedProcess;
    private CancellationTokenSource? _attachCancellation;
    private TrainerSession? _session;
    private CheatRunner? _cheats;

    /// <summary>The process at the moment of <see cref="DisposeAsync"/>, for <see cref="PatchesLeft"/>.</summary>
    private ProcessEntry? _lastProcess;

    /// <summary>Attaches and session ends that are still running. The next attach waits for them.</summary>
    private Task _unfinished = Task.CompletedTask;

    public GameConnector(
        GameProfile profile, SessionOptions options, IProcessList processes, ActivityLog log, TimeProvider time)
        : this(profile, processes, log, time, (request, ct) => TrainerSession.AttachAsync(request, options, ct))
    {
    }

    internal GameConnector(
        GameProfile profile, IProcessList processes, ActivityLog log, TimeProvider time,
        Func<AttachRequest, CancellationToken, Task<TrainerSession>> attach, PatchLeftovers? leftovers = null)
    {
        Profile = profile;
        _processes = processes;
        _log = log;
        _time = time;
        _attach = attach;
        _leftovers = leftovers ?? new PatchLeftovers();
    }

    /// <summary>Raised in order, one at a time, on a background thread or on the thread that confirms.</summary>
    public event Action<ConnectionState>? StateChanged;

    /// <summary>
    /// Raised after the profile was replaced while the state may have stayed the same. There are new <see cref="Cheats"/>.
    /// </summary>
    public event Action? ProfileReplaced;

    public GameProfile Profile { get; private set; }

    /// <summary>Null unless the state is <see cref="ConnectionState.Attached"/>.</summary>
    public int? ProcessId
    {
        get
        {
            lock (_lock)
            {
                return _session is null ? null : _process?.Id;
            }
        }
    }

    public ConnectionState State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    /// <summary>Null unless the state is <see cref="ConnectionState.Attached"/>.</summary>
    public CheatRunner? Cheats
    {
        get
        {
            lock (_lock)
            {
                return _cheats;
            }
        }
    }

    /// <summary>The process that a confirmation would be for. Null while no game is found.</summary>
    public int? FoundProcessId
    {
        get
        {
            lock (_lock)
            {
                return _process?.Id;
            }
        }
    }

    /// <summary>
    /// The cheats whose code is still in the game although no session knows about them. Unless this is empty, the game has
    /// to be restarted before it can be attached. Stays the same after this was disposed.
    /// </summary>
    public IReadOnlyList<PatchLeft> PatchesLeft
    {
        get
        {
            lock (_lock)
            {
                return (_process ?? _lastProcess) is { } process ? _leftovers.In(process, Profile) : [];
            }
        }
    }

    /// <summary>Starts looking for the game every second.</summary>
    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _timer ??= _time.CreateTimer(_ => Search(), null, TimeSpan.Zero, SearchInterval);
        }
    }

    /// <summary>
    /// Call this only when the user has just confirmed that they play alone and offline. Attaches once and completes
    /// when that succeeded or failed; the result is the <see cref="State"/>.
    /// </summary>
    /// <param name="processId">The <see cref="FoundProcessId"/> that the user was asked about.</param>
    public async Task ConfirmSinglePlayerAsync(int processId, CancellationToken ct)
    {
        Task attaching;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_process?.Id != processId || _state is ConnectionState.Attaching or ConnectionState.Attached)
            {
                throw new InvalidOperationException($"There is nothing to confirm for process {processId} in the state {_state}.");
            }

            if (_leftovers.In(_process, Profile) is { Count: > 0 } left)
            {
                throw new InvalidOperationException(
                    $"Restart the game first. The code changed by these cheats is still in it: {string.Join(", ", left.Select(l => l.CheatId))}.");
            }

            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _attachCancellation = cancellation;
            SetState(ConnectionState.Attaching);
            Task previous = _unfinished;
            attaching = Task.Run(() => AttachAsync(processId, previous, cancellation, ct), CancellationToken.None);
            _unfinished = attaching;
        }

        RaiseStateChanges();
        await attaching.ConfigureAwait(false);
    }

    /// <summary>
    /// Switches every cheat off and uses the new version of the profile from then on, without attaching again. If a patch
    /// cannot be undone, the old profile stays and the IDs of those cheats are returned.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReplaceProfileAsync(GameProfile profile)
    {
        if (profile.GameId != Profile.GameId)
        {
            throw new ArgumentException($"This is the connector of \"{Profile.GameId}\".", nameof(profile));
        }

        while (true)
        {
            CheatRunner? cheats = Cheats;
            IReadOnlyList<string> left = cheats is null ? [] : await Task.Run(cheats.Retire).ConfigureAwait(false);
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_cheats != cheats)
                {
                    continue; // The game was closed or attached in the meantime.
                }

                if (left.Count == 0)
                {
                    bool sameProcess = profile.ProcessName.Equals(Profile.ProcessName, StringComparison.OrdinalIgnoreCase);
                    Profile = profile;
                    if (!sameProcess)
                    {
                        Release();
                    }
                    else if (_session is not null)
                    {
                        _cheats = new CheatRunner(_session, profile, _log);
                    }
                }
            }

            _log.Write(
                left.Count == 0 ? LogLevel.Info : LogLevel.Error,
                left.Count == 0
                    ? $"{profile.Title}: the profile was loaded again."
                    : $"{profile.Title}: the old profile stays, because these cheats are still on: {string.Join(", ", left)}.");
            RaiseStateChanges();
            if (left.Count == 0)
            {
                try
                {
                    ProfileReplaced?.Invoke();
                }
                catch (Exception error)
                {
                    Trace.TraceError($"A profile handler failed: {error}");
                }
            }

            return left;
        }
    }

    public async ValueTask DisposeAsync()
    {
        ITimer? timer;
        Task unfinished;
        lock (_lock)
        {
            timer = _timer;
            if (!_disposed)
            {
                _disposed = true;
                _lastProcess = _process;
                Release();
            }

            unfinished = _unfinished;
        }

        RaiseStateChanges();
        if (timer is not null)
        {
            await timer.DisposeAsync().ConfigureAwait(false);
        }

        await unfinished.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private void Search()
    {
        if (Interlocked.Exchange(ref _searching, 1) != 0)
        {
            return; // The previous search is still running.
        }

        try
        {
            string processName = Profile.ProcessName;
            if (FindProcesses(processName) is { } found)
            {
                Update(processName, found);
            }
        }
        finally
        {
            Volatile.Write(ref _searching, 0);
        }
    }

    private IReadOnlyList<ProcessEntry>? FindProcesses(string processName)
    {
        try
        {
            IReadOnlyList<ProcessEntry> found = _processes.Find(processName);
            _searchFailed = false;
            return found;
        }
        catch (Exception error)
        {
            if (!_searchFailed)
            {
                _searchFailed = true;
                _log.Write(LogLevel.Error, $"{Profile.Title}: cannot look for the game: {error.Message}");
            }

            return null; // Unknown is not the same as closed, so everything stays as it is.
        }
    }

    private void Update(string processName, IReadOnlyList<ProcessEntry> found)
    {
        bool closed = false;
        ProcessEntry? next = null;
        lock (_lock)
        {
            if (_disposed || processName != Profile.ProcessName)
            {
                return; // After a reload the result may be about another program.
            }

            if (_endedProcess is not null && !found.Any(_endedProcess.IsSameProcess))
            {
                _endedProcess = null;
            }

            if (_process is not null && !found.Any(_process.IsSameProcess))
            {
                Release();
                closed = true;
            }

            if (_process is null)
            {
                next = found.Where(p => _endedProcess is null || !_endedProcess.IsSameProcess(p))
                    .OrderByDescending(p => p.HasMainWindow).ThenBy(p => p.Id).FirstOrDefault();
                if (next is not null)
                {
                    _process = next;
                    SetState(ConnectionState.AwaitingConfirmation);
                }
            }
        }

        if (closed)
        {
            _log.Write(LogLevel.Info, $"{Profile.Title}: the game was closed.");
        }

        if (next is not null)
        {
            _log.Write(LogLevel.Info, $"{Profile.Title}: the game was found (process {next.Id}).");
        }

        RaiseStateChanges();
    }

    private async Task AttachAsync(
        int processId, Task previous, CancellationTokenSource cancellation, CancellationToken userCancellation)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        CancellationToken token = cancellation.Token; // The source is disposed as soon as it is cancelled.
        TrainerSession? session = null;
        var result = ConnectionState.Attached;
        Exception? failure = null;
        bool finished = false;
        try
        {
            token.ThrowIfCancellationRequested(); // Waiting for the previous session can take a while.
            session = await _attach(
                new AttachRequest(processId, Profile.DefaultModule, SinglePlayerConfirmed: true), token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            result = ConnectionState.AwaitingConfirmation;
        }
        catch (Exception error)
        {
            failure = error;
            result = error switch
            {
                WriteBlockedException { Status: GuardStatus.Blocked } => ConnectionState.Blocked,
                ProcessAccessDeniedException => ConnectionState.AccessDenied,
                ProcessNotFoundException => ConnectionState.Waiting,
                _ => ConnectionState.Failed,
            };
        }

        lock (_lock)
        {
            if (_attachCancellation != cancellation)
            {
                result = ConnectionState.Waiting; // The game was closed in the meantime, which is already handled.
                failure = null;
            }
            else
            {
                _attachCancellation = null;
                if (session is not null && token.IsCancellationRequested)
                {
                    result = ConnectionState.AwaitingConfirmation; // Attached, but the confirmation was withdrawn.
                }
                else if (session is not null)
                {
                    _session = session;
                    _cheats = new CheatRunner(session, Profile, _log);
                }
                else if (result == ConnectionState.Waiting)
                {
                    ForgetProcess();
                }

                SetState(result);
                finished = true;
            }
        }

        if (finished)
        {
            cancellation.Dispose(); // Otherwise Release does it.
        }

        if (result == ConnectionState.Attached)
        {
            _log.Write(LogLevel.Info, $"{Profile.Title}: attached to process {processId}.");
            RaiseStateChanges();
            session!.StateChanged += (_, reason) => OnSessionEnded(session, reason);
            if (session.State != SessionState.Attached)
            {
                OnSessionEnded(session, session.State); // It ended before the handler was there.
            }

            return;
        }

        if (session is not null)
        {
            await CloseAsync(session, new ProcessEntry(processId, false, null)).ConfigureAwait(false);
        }

        if (failure is not null)
        {
            _log.Write(LogLevel.Error, $"{Profile.Title}: not attached. {failure.Message}");
        }

        RaiseStateChanges();
        if (result == ConnectionState.AwaitingConfirmation)
        {
            userCancellation.ThrowIfCancellationRequested();
        }
    }

    /// <summary>The session ended by itself. May be called twice for the same session.</summary>
    private void OnSessionEnded(TrainerSession session, SessionState reason)
    {
        lock (_lock)
        {
            if (_session != session)
            {
                return;
            }

            CloseSession();
            if (reason == SessionState.Blocked)
            {
                _leftovers.Add(_process!, session.ActivePatches, Profile); // Before anyone can confirm again.
                SetState(ConnectionState.Blocked);
            }
            else
            {
                ForgetProcess();
                SetState(ConnectionState.Waiting);
            }
        }

        _log.Write(
            reason == SessionState.Blocked ? LogLevel.Error : LogLevel.Info,
            reason == SessionState.Blocked
                ? $"{Profile.Title}: anti-cheat was found, so nothing is written any more. Close the game."
                : $"{Profile.Title}: the game was closed.");
        RaiseStateChanges();
    }

    private static async Task CancelAsync(CancellationTokenSource cancellation)
    {
        await cancellation.CancelAsync().ConfigureAwait(false);
        cancellation.Dispose();
    }

    /// <summary>Call this under the lock. Goes back to the start, whatever the state is.</summary>
    private void Release()
    {
        if (_attachCancellation is not null)
        {
            _ = CancelAsync(_attachCancellation); // Not Cancel, which would run foreign code under the lock.
            _attachCancellation = null;
        }

        CloseSession();
        _process = null;
        SetState(ConnectionState.Waiting);
    }

    /// <summary>Call this under the lock. The process may still be listed for a moment, but must not be offered again.</summary>
    private void ForgetProcess()
    {
        _endedProcess = _process;
        _process = null;
    }

    /// <summary>Call this under the lock.</summary>
    private void CloseSession()
    {
        if (_session is not { } session)
        {
            return;
        }

        _session = null;
        _cheats = null;
        ProcessEntry process = _process!;
        _unfinished = Task.WhenAll(_unfinished, Task.Run(() => CloseAsync(session, process)));
    }

    private async Task CloseAsync(TrainerSession session, ProcessEntry process)
    {
        await session.DisposeAsync().ConfigureAwait(false);
        foreach ((string id, RestoreOutcome outcome) in session.RestoredPatches)
        {
            if (outcome == RestoreOutcome.Conflict)
            {
                _log.Write(
                    LogLevel.Warning,
                    $"{Profile.Title}: something else had changed the code of \"{id}\", so it was left alone.");
            }
            else if (outcome != RestoreOutcome.TargetExited)
            {
                _log.Write(LogLevel.Info, $"{Profile.Title}: the code changed by \"{id}\" was put back.");
            }
        }

        IReadOnlyList<string> left = session.ActivePatches;
        foreach (string id in left)
        {
            _log.Write(LogLevel.Error, $"{Profile.Title}: the code changed by \"{id}\" could not be put back.");
        }

        _leftovers.Add(process, left, Profile);
    }

    /// <summary>Call this under the lock, and <see cref="RaiseStateChanges"/> after it.</summary>
    private void SetState(ConnectionState state)
    {
        if (_state != state)
        {
            _state = state;
            _unraised.Enqueue(state);
        }
    }

    /// <summary>Whoever comes first raises everything, so the order is always that of the changes.</summary>
    private void RaiseStateChanges()
    {
        while (true)
        {
            ConnectionState state;
            lock (_lock)
            {
                if (_raising || !_unraised.TryDequeue(out state))
                {
                    return;
                }

                _raising = true;
            }

            try
            {
                StateChanged?.Invoke(state);
            }
            catch (Exception error)
            {
                Trace.TraceError($"A connection state handler failed: {error}");
            }
            finally
            {
                lock (_lock)
                {
                    _raising = false;
                }
            }
        }
    }
}
