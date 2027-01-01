using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Safety;

namespace SoloMod.Core.Sessions;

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
    private const int MaxRestoreAttempts = 10;
    private static readonly TimeSpan RestoreRetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ModulePollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ExitPollInterval = TimeSpan.FromMilliseconds(500);

    private readonly IProcessMemory _memory;
    private readonly AntiCheatMonitor _monitor;
    private readonly PatchManager _patches;
    private readonly FreezeService _freezes;
    private readonly PeriodicTimer _exitTimer = new(ExitPollInterval);
    private readonly Lock _stateLock = new();
    private readonly ConcurrentDictionary<PatchDefinition, PatchMatches> _patchMatches = new();
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SessionState _state = SessionState.Attached;
    private IReadOnlyDictionary<string, RestoreOutcome> _restoredPatches = new Dictionary<string, RestoreOutcome>();

    internal TrainerSession(IProcessMemory memory, AntiCheatMonitor monitor, SessionOptions options)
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

    /// <summary>Patches that are in the game. Whatever is left once the session has ended could not be undone.</summary>
    public IReadOnlyList<string> ActivePatches => _patches.ActiveIds;

    /// <summary>What the end of the session did to the patches that were still on. Complete once it has ended.</summary>
    public IReadOnlyDictionary<string, RestoreOutcome> RestoredPatches => Volatile.Read(ref _restoredPatches);

    public static async Task<TrainerSession> AttachAsync(
        AttachRequest request, SessionOptions options, CancellationToken ct)
    {
        if (!request.SinglePlayerConfirmed)
        {
            throw new ConsentRequiredException();
        }

        ct.ThrowIfCancellationRequested();

        IProcessMemory? memory = null;
        AntiCheatMonitor monitor = AntiCheatMonitor.ForProcess(options.ProcessNames, () => memory);
        try
        {
            monitor.CheckNowAndEnsureAllowed();
            memory = ProcessMemory.Open(request.ProcessId, monitor);
            await WaitForModuleAsync(memory, request.ModuleName, options.ModuleTimeout, ct).ConfigureAwait(false);
            monitor.CheckNowAndEnsureAllowed(); // Again, now that the game's own modules can be seen.
            return new TrainerSession(memory, monitor, options);
        }
        catch
        {
            monitor.Dispose();
            memory?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Searches for the code without changing it, so that <see cref="EnablePatchAsync"/> is fast later. It checks
    /// that the code is still there and searches again if it is not.
    /// </summary>
    public Task LocatePatchAsync(PatchDefinition patch, CancellationToken ct) => Task.Run(() => FindMatches(patch, ct), ct);

    /// <summary>Finds and patches the code. Either every match is patched or none.</summary>
    public Task EnablePatchAsync(PatchDefinition patch, CancellationToken ct) => Task.Run(
        () =>
        {
            IReadOnlyList<nuint> matches = FindMatches(patch, ct);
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

    /// <summary>Finds a pointer that moves with every game update. The result stays valid as long as the module is loaded.</summary>
    public Task<PointerPath> LocatePointerAsync(AobPointerDefinition pointer, CancellationToken ct) => Task.Run(
        () =>
        {
            EnsureAttached();
            ModuleInfo module = FindModule(pointer.ModuleName);
            nuint match = Scan(module, pointer.Pattern, expectedMatches: 1, ct)[0];
            byte[] displacement = new byte[sizeof(int)];
            if (!_memory.TryRead(match + (nuint)pointer.DisplacementOffset, displacement))
            {
                throw new PointerTargetException(match);
            }

            // Relative to the module, a target in front of it is negative instead of wrapping around.
            long offset = (long)(match - module.BaseAddress) + pointer.InstructionEnd +
                          BinaryPrimitives.ReadInt32LittleEndian(displacement);
            return offset >= 0 && offset + sizeof(ulong) <= (long)module.Size
                ? new PointerPath(pointer.ModuleName, offset, pointer.Offsets)
                : throw new PointerTargetException(match);
        },
        ct);

    /// <summary>Writes once. Throws <see cref="WriteBlockedException"/> while the anti-cheat gate is closed.</summary>
    public PointerStatus SetValue(PointerPath path, GameValue value) => WithTarget(
        path, address => _memory.TryWrite(address, value.ToBytes()));

    public (PointerStatus Status, GameValue? Value) ReadValue(PointerPath path, GameValueType type)
    {
        byte[] bytes = new byte[GameValue.SizeOf(type)];
        PointerStatus status = WithTarget(path, address => _memory.TryRead(address, bytes));
        return (status, status == PointerStatus.Ok ? GameValue.FromBytes(type, bytes) : null);
    }

    public void StartFreeze(string id, PointerPath path, GameValue value)
    {
        EnsureAttached();
        _freezes.AddOrUpdate(new FreezeEntry(id, FindModule(path.ModuleName).BaseAddress, path, value));
    }

    /// <summary>The value stays as it is (PRD D4).</summary>
    public bool StopFreeze(string id) => _freezes.Remove(id);

    public async ValueTask DisposeAsync() => await EndAsync(SessionState.Closed).ConfigureAwait(false);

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

    private IReadOnlyList<nuint> Scan(ModuleInfo module, AobPattern pattern, int expectedMatches, CancellationToken ct)
    {
        IReadOnlyList<nuint> matches = AobScanner.Scan(
            _memory, module, pattern, Math.Max(expectedMatches + 1, MaxReportedMatches), ct);
        return matches.Count == expectedMatches
            ? matches
            : throw new PatternMatchException(expectedMatches, matches.Count);
    }

    private IReadOnlyList<nuint> FindMatches(PatchDefinition patch, CancellationToken ct)
    {
        EnsureAttached();
        ModuleInfo module = FindModule(patch.ModuleName);
        if (_patchMatches.TryGetValue(patch, out PatchMatches? known) && known.Module == module &&
            known.Addresses.All(address => IsMatch(address, patch.Pattern)))
        {
            return known.Addresses;
        }

        IReadOnlyList<nuint> addresses = Scan(module, patch.Pattern, patch.ExpectedMatches, ct);
        _patchMatches[patch] = new PatchMatches(module, addresses);
        return addresses;
    }

    /// <summary>The whole pattern, because the expected bytes of a patch can be too few to recognise the code.</summary>
    private bool IsMatch(nuint address, AobPattern pattern)
    {
        byte[] code = new byte[pattern.Length];
        return _memory.TryRead(address, code) && pattern.FindAll(code, maxMatches: 1).Count == 1;
    }

    private ModuleInfo FindModule(string name) => FindModule(_memory, name) ?? throw new ModuleNotFoundException(name);

    /// <summary>Never throws because of the game: loading and closing are normal moments to be asked for a value.</summary>
    private PointerStatus WithTarget(PointerPath path, Func<nuint, bool> access)
    {
        try
        {
            if (State != SessionState.Attached)
            {
                return PointerStatus.SessionEnded;
            }

            if (FindModule(_memory, path.ModuleName) is not { } module)
            {
                return PointerStatus.Unreadable;
            }

            PointerResolution target = PointerResolver.Resolve(_memory, module.BaseAddress, path);
            return target.Status != PointerStatus.Ok || access(target.Address) ? target.Status : PointerStatus.Unreadable;
        }
        catch (ObjectDisposedException)
        {
            return PointerStatus.SessionEnded; // It ended between the check and the access.
        }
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

    /// <summary>Keeps trying for about a second: the code can be busy, and the last anti-cheat check can be out of date.</summary>
    private async Task RestorePatchesAsync()
    {
        var restored = new Dictionary<string, RestoreOutcome>();
        for (int attempt = 0; attempt < MaxRestoreAttempts && _patches.ActiveIds.Count > 0; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(RestoreRetryDelay).ConfigureAwait(false);
            }

            if (_monitor.CheckNow().Status == GuardStatus.Blocked)
            {
                break;
            }

            foreach ((string id, RestoreOutcome outcome) in _patches.RestoreAll())
            {
                if (PatchManager.IsFinal(outcome))
                {
                    restored[id] = outcome;
                }
            }
        }

        Volatile.Write(ref _restoredPatches, restored);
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
                await RestorePatchesAsync().ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            Trace.TraceError($"Ending the session failed: {error}"); // ActivePatches tells what is left.
        }
        finally
        {
            _monitor.Dispose();
            _memory.Dispose();
            _ended.SetResult();
        }

        StateChanged?.Invoke(this, reason);
    }

    /// <summary>Where a pattern was found. Useless once the module is loaded at another address.</summary>
    private sealed record PatchMatches(ModuleInfo Module, IReadOnlyList<nuint> Addresses);
}
