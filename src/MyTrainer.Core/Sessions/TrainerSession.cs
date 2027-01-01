using MyTrainer.Core.Memory;
using MyTrainer.Core.Safety;

namespace MyTrainer.Core.Sessions;

public enum SessionState
{
    Attached,

    /// <summary>Anti-cheat was found. Nothing is written any more, not even to undo patches.</summary>
    Blocked,

    /// <summary>The game was closed.</summary>
    Exited,

    /// <summary>The trainer detached and undid its patches.</summary>
    Closed,
}

/// <param name="SinglePlayerConfirmed">The user's own answer for this attach. Never fill it in for them.</param>
public sealed record AttachRequest(int ProcessId, string ModuleName, bool SinglePlayerConfirmed);

public sealed record SessionOptions(string JournalPath)
{
    public TimeSpan FreezeInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    public TimeSpan ModuleTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public IProcessNameSource ProcessNames { get; init; } = new SystemProcessNameSource();
}

/// <param name="PatchOffset">Counted from the start of the match. May be negative.</param>
public sealed record PatchDefinition(
    string Id, string ModuleName, AobPattern Pattern, int ExpectedMatches, int PatchOffset, byte[] ExpectedBytes,
    byte[] PatchBytes);

/// <summary>One attached game. Ends by itself when the game closes or anti-cheat appears.</summary>
public sealed class TrainerSession : IAsyncDisposable
{
    private const int MaxReportedMatches = 100;
    private static readonly TimeSpan ModulePollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ExitPollInterval = TimeSpan.FromMilliseconds(500);

    private readonly IProcessMemory _memory;
    private readonly AntiCheatMonitor _monitor;
    private readonly PatchManager _patches;
    private readonly FreezeService _freezes;
    private readonly PeriodicTimer _exitTimer = new(ExitPollInterval);
    private readonly Lock _stateLock = new();
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SessionState _state = SessionState.Attached;

    private TrainerSession(IProcessMemory memory, AntiCheatMonitor monitor, SessionOptions options)
    {
        _memory = memory;
        _monitor = monitor;
        _patches = new PatchManager(memory, new PatchJournal(options.JournalPath));
        _freezes = new FreezeService(memory, options.FreezeInterval);
        _freezes.StateChanged += (id, state) => FreezeStateChanged?.Invoke(id, state);
        _monitor.Blocked += (_, _) => _ = EndAsync(SessionState.Blocked);
        _monitor.Start();
        _ = WatchForExitAsync();
    }

    /// <summary>Raised once, on a background thread, after the session has ended and released the game.</summary>
    public event EventHandler<SessionState>? StateChanged;

    /// <summary>Raised on the freeze loop. Handlers must not wait for <see cref="DisposeAsync"/>.</summary>
    public event Action<string, FreezeState>? FreezeStateChanged;

    public SessionState State
    {
        get
        {
            lock (_stateLock)
            {
                return _state;
            }
        }
    }

    public static async Task<TrainerSession> AttachAsync(
        AttachRequest request, SessionOptions options, CancellationToken ct)
    {
        if (!request.SinglePlayerConfirmed)
        {
            throw new ConsentRequiredException();
        }

        IProcessMemory? memory = null;
        var monitor = new AntiCheatMonitor(
            new AntiCheatGuard(options.ProcessNames), () => GetModuleNames(memory), TimeProvider.System);
        try
        {
            EnsureNoAntiCheat(monitor);
            memory = ProcessMemory.Open(request.ProcessId, monitor);
            await WaitForModuleAsync(memory, request.ModuleName, options.ModuleTimeout, ct).ConfigureAwait(false);
            EnsureNoAntiCheat(monitor); // Again, now that the game's own modules can be seen.
            return new TrainerSession(memory, monitor, options);
        }
        catch
        {
            monitor.Dispose();
            memory?.Dispose();
            throw;
        }
    }

    /// <summary>Finds and patches the code. Either every match is patched or none.</summary>
    public Task EnablePatchAsync(PatchDefinition patch, CancellationToken ct) => Task.Run(
        () =>
        {
            EnsureAttached();
            IReadOnlyList<nuint> matches = AobScanner.Scan(
                _memory, FindModule(patch.ModuleName), patch.Pattern,
                Math.Max(patch.ExpectedMatches + 1, MaxReportedMatches), ct);
            if (matches.Count != patch.ExpectedMatches)
            {
                throw new PatternMatchException(patch.ExpectedMatches, matches.Count);
            }

            PatchSite[] sites =
            [
                .. matches.Select(match => new PatchSite(
                    unchecked(match + (nuint)patch.PatchOffset), patch.ExpectedBytes, patch.PatchBytes)),
            ];

            // Under the lock, so that a session that is ending cannot miss a patch made at the same moment.
            lock (_stateLock)
            {
                EnsureAttached();
                _patches.Apply(patch.Id, sites);
            }
        },
        ct);

    public RestoreOutcome DisablePatch(string id)
    {
        lock (_stateLock)
        {
            return _state switch
            {
                SessionState.Attached => _patches.Restore(id),
                SessionState.Blocked => RestoreOutcome.Blocked,
                SessionState.Exited => RestoreOutcome.TargetExited,
                _ => RestoreOutcome.NotApplied,
            };
        }
    }

    public PointerStatus SetValue(PointerPath path, GameValue value)
    {
        PointerResolution target = Resolve(path);
        if (target.Status != PointerStatus.Ok)
        {
            return target.Status;
        }

        return _memory.TryWrite(target.Address, value.ToBytes()) ? PointerStatus.Ok : PointerStatus.Unreadable;
    }

    public (PointerStatus Status, GameValue? Value) ReadValue(PointerPath path, GameValueType type)
    {
        PointerResolution target = Resolve(path);
        if (target.Status != PointerStatus.Ok)
        {
            return (target.Status, null);
        }

        byte[] bytes = new byte[GameValue.SizeOf(type)];
        return _memory.TryRead(target.Address, bytes)
            ? (PointerStatus.Ok, GameValue.FromBytes(type, bytes))
            : (PointerStatus.Unreadable, null);
    }

    public void StartFreeze(string id, PointerPath path, GameValue value)
    {
        EnsureAttached();
        _freezes.AddOrUpdate(new FreezeEntry(id, FindModule(path.ModuleName).BaseAddress, path, value));
    }

    /// <summary>The value stays as it is (PRD D4).</summary>
    public bool StopFreeze(string id) => _freezes.Remove(id);

    public async ValueTask DisposeAsync() => await EndAsync(SessionState.Closed).ConfigureAwait(false);

    private static void EnsureNoAntiCheat(AntiCheatMonitor monitor)
    {
        GuardResult result = monitor.CheckNow();
        if (result.Status != GuardStatus.Allowed)
        {
            throw new WriteBlockedException(result);
        }
    }

    private static IReadOnlyList<string> GetModuleNames(IProcessMemory? memory)
    {
        if (memory is null)
        {
            return [];
        }

        IReadOnlyList<ModuleInfo> modules = memory.GetModules();
        return modules.Count > 0
            ? [.. modules.Select(m => m.Name)]
            : throw new InvalidOperationException("The game's modules cannot be listed.");
    }

    private static async Task WaitForModuleAsync(
        IProcessMemory memory, string name, TimeSpan timeout, CancellationToken ct)
    {
        long started = TimeProvider.System.GetTimestamp();
        while (FindModule(memory, name) is null)
        {
            if (memory.HasExited)
            {
                throw new ProcessNotFoundException(memory.ProcessId);
            }

            if (TimeProvider.System.GetElapsedTime(started) >= timeout)
            {
                throw new ModuleNotFoundException(name);
            }

            await Task.Delay(ModulePollInterval, ct).ConfigureAwait(false);
        }
    }

    private static ModuleInfo? FindModule(IProcessMemory memory, string name) =>
        memory.GetModules().FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private ModuleInfo FindModule(string name) => FindModule(_memory, name) ?? throw new ModuleNotFoundException(name);

    private PointerResolution Resolve(PointerPath path)
    {
        EnsureAttached();
        return PointerResolver.Resolve(_memory, FindModule(path.ModuleName).BaseAddress, path);
    }

    private void EnsureAttached()
    {
        SessionState state = State;
        if (state != SessionState.Attached)
        {
            throw new InvalidOperationException($"The session has ended ({state}).");
        }
    }

    private async Task WatchForExitAsync()
    {
        try
        {
            while (await _exitTimer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                if (_memory.HasExited)
                {
                    await EndAsync(SessionState.Exited).ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // The session ended for another reason at the same moment.
        }
    }

    /// <summary>The first caller ends the session. Later callers wait until that is done.</summary>
    private async Task EndAsync(SessionState reason)
    {
        bool first;
        lock (_stateLock)
        {
            first = _state == SessionState.Attached;
            if (first)
            {
                _state = reason;
            }
        }

        if (!first)
        {
            await _ended.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            _exitTimer.Dispose();
            await _freezes.DisposeAsync().ConfigureAwait(false);
            if (reason != SessionState.Blocked)
            {
                _patches.RestoreAll(); // The monitor is still running, because restoring needs an open gate.
            }
        }
        finally
        {
            _monitor.Dispose();
            _memory.Dispose();
            _ended.SetResult();
        }

        StateChanged?.Invoke(this, reason);
    }
}
