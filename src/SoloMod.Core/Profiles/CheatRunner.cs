using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Sessions;

namespace SoloMod.Core.Profiles;

public enum TriggerResult
{
    On,
    Off,

    /// <summary>The value was written once.</summary>
    Applied,

    /// <summary>The value is not available right now, or the patch could not be undone.</summary>
    Failed,
}

/// <summary>Switches the cheats of one profile in one attached game. One operation runs at a time.</summary>
public sealed class CheatRunner
{
    private readonly TrainerSession _session;
    private readonly GameProfile _profile;
    private readonly ActivityLog _log;
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly Dictionary<string, PointerPath> _locatedPaths = [];
    private readonly Lock _frozenLock = new();

    /// <summary>The freezes that are on. The state is null until the first attempt to write.</summary>
    private readonly Dictionary<string, FreezeState?> _frozen = [];
    private bool _retired;

    public CheatRunner(TrainerSession session, GameProfile profile, ActivityLog log)
    {
        _session = session;
        _profile = profile;
        _log = log;
        session.FreezeStateChanged += OnFreezeStateChanged;
    }

    /// <summary>Tells whether a freeze really writes. Raised on the freeze loop, so handlers must not wait for the session to end.</summary>
    public event Action<string, FreezeState>? FreezeStateChanged;

    /// <summary>The patches that are in the game and the values that are being frozen.</summary>
    public IReadOnlyCollection<string> ActiveCheats
    {
        get
        {
            IReadOnlyList<string> patches = _session.ActivePatches;
            lock (_frozenLock)
            {
                return _session.State == SessionState.Attached ? [.. patches, .. _frozen.Keys] : patches;
            }
        }
    }

    /// <summary>Null when the freeze is off or has not tried to write yet.</summary>
    public FreezeState? FreezeStateOf(string cheatId)
    {
        lock (_frozenLock)
        {
            return _session.State == SessionState.Attached ? _frozen.GetValueOrDefault(cheatId) : null;
        }
    }

    /// <summary>Writes the value once. Only for cheats with the mode "set".</summary>
    public async Task<PointerStatus> SetAsync(string cheatId, GameValue value, CancellationToken ct)
    {
        if (Find(cheatId) is not ValueCheat { Mode: ValueMode.Set } cheat)
        {
            throw new ArgumentException($"\"{cheatId}\" cannot be set once.", nameof(cheatId));
        }

        PointerStatus status = await RunAsync(cheat, async () =>
        {
            EnsureInRange(cheat, value);
            try
            {
                return _session.SetValue(await GetPathAsync(cheat, ct).ConfigureAwait(false), value);
            }
            catch (InvalidOperationException) when (_session.State != SessionState.Attached)
            {
                return PointerStatus.SessionEnded;
            }
        }, ct).ConfigureAwait(false);

        if (status == PointerStatus.Ok)
        {
            _log.Write(LogLevel.Info, $"{cheat.Name}: set to {value}.");
        }
        else
        {
            _log.Write(LogLevel.Warning, $"{cheat.Name}: not set, because the value is not available ({status}).");
        }

        return status;
    }

    /// <summary>Switches a patch or a freeze on. Calling it again changes the value of a freeze.</summary>
    /// <param name="value">For a freeze. Null means the default of the profile.</param>
    public async Task EnableAsync(string cheatId, GameValue? value, CancellationToken ct)
    {
        switch (Find(cheatId))
        {
            case PatchCheat patch:
                await RunAsync(patch, () => EnablePatchAsync(patch, ct), ct).ConfigureAwait(false);
                break;
            case ValueCheat { Mode: ValueMode.Freeze } freeze:
                await RunAsync(freeze, () => EnableFreezeAsync(freeze, value ?? freeze.Range.Default, ct), ct)
                    .ConfigureAwait(false);
                break;
            default:
                throw new ArgumentException($"\"{cheatId}\" cannot be switched on.", nameof(cheatId));
        }
    }

    /// <summary>
    /// What a hotkey does: switches the cheat to its other state, or writes the value once. A freeze whose value is
    /// not available stays off, because whoever presses a key in a game cannot see that it would only wait.
    /// </summary>
    /// <param name="value">For cheats with a value. Null means the default of the profile.</param>
    public async Task<TriggerResult> TriggerAsync(string cheatId, GameValue? value, CancellationToken ct)
    {
        Cheat cheat = Find(cheatId);
        if (cheat is ValueCheat { Mode: ValueMode.Set } set)
        {
            PointerStatus status = await SetAsync(cheatId, value ?? set.Range.Default, ct).ConfigureAwait(false);
            return status == PointerStatus.Ok ? TriggerResult.Applied : TriggerResult.Failed;
        }

        return await RunAsync(cheat, async () =>
        {
            if (ActiveCheats.Contains(cheatId))
            {
                return DisableCore(cheat) ? TriggerResult.Off : TriggerResult.Failed;
            }

            if (cheat is ValueCheat waiting && !await IsAvailableAsync(waiting, ct).ConfigureAwait(false))
            {
                return TriggerResult.Failed;
            }

            await (cheat switch
            {
                PatchCheat patch => EnablePatchAsync(patch, ct),
                ValueCheat freeze => EnableFreezeAsync(freeze, value ?? freeze.Range.Default, ct),
                _ => throw new ArgumentException($"\"{cheatId}\" cannot be switched on.", nameof(cheatId)),
            }).ConfigureAwait(false);
            return TriggerResult.On;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Searches the patterns of the cheats that have a hotkey, so that the first press does not have to wait for it.
    /// Changes nothing in the game. A pattern that is missing is searched again when the cheat is used.
    /// </summary>
    public async Task PrepareAsync(IReadOnlyCollection<string> cheatIds, CancellationToken ct)
    {
        foreach (Cheat cheat in _profile.Cheats.Where(c => cheatIds.Contains(c.Id)))
        {
            await _operation.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_retired || _session.State != SessionState.Attached)
                {
                    return;
                }

                await (cheat switch
                {
                    PatchCheat patch => _session.LocatePatchAsync(patch.Patch, ct),
                    ValueCheat value => GetPathAsync(value, ct),
                    _ => Task.CompletedTask,
                }).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (_session.State == SessionState.Attached)
                {
                    _log.Write(LogLevel.Warning, $"{cheat.Name}: may not work. {error.Message}");
                }
            }
            finally
            {
                _operation.Release();
            }
        }
    }

    /// <summary>Returns false when the patch is still in the game. Waits for an operation that is running.</summary>
    public bool Disable(string cheatId)
    {
        Cheat cheat = Find(cheatId);
        _operation.Wait();
        try
        {
            return DisableCore(cheat);
        }
        finally
        {
            _operation.Release();
        }
    }

    /// <summary>Returns the cheats whose patches are still in the game.</summary>
    public IReadOnlyList<string> DisableAll() => DisableAll(retire: false);

    /// <summary>
    /// Like <see cref="DisableAll()"/>, but if nothing is left, no cheat can be switched on here again. Someone may
    /// still hold this object after its profile was replaced.
    /// </summary>
    internal IReadOnlyList<string> Retire() => DisableAll(retire: true);

    private static void EnsureInRange(ValueCheat cheat, GameValue value)
    {
        if (!cheat.Range.Contains(value))
        {
            throw new ArgumentOutOfRangeException(
                null, $"{value} ({value.Type}) is not a {cheat.Range.Minimum.Type} from {cheat.Range.Minimum} to {cheat.Range.Maximum}.");
        }
    }

    private IReadOnlyList<string> DisableAll(bool retire)
    {
        _operation.Wait();
        try
        {
            string[] left = [.. ActiveCheats.Where(id => !DisableCore(Find(id)))];
            _retired |= retire && left.Length == 0;
            return left;
        }
        finally
        {
            _operation.Release();
        }
    }

    private Cheat Find(string cheatId) =>
        _profile.Cheats.FirstOrDefault(c => c.Id == cheatId) ??
        throw new ArgumentException($"There is no cheat \"{cheatId}\".", nameof(cheatId));

    private async Task<bool> EnablePatchAsync(PatchCheat cheat, CancellationToken ct)
    {
        if (_session.ActivePatches.Contains(cheat.Id))
        {
            return false;
        }

        await _session.EnablePatchAsync(cheat.Patch, ct).ConfigureAwait(false);
        _log.Write(LogLevel.Info, $"{cheat.Name}: on.");
        return true;
    }

    private async Task<bool> EnableFreezeAsync(ValueCheat cheat, GameValue value, CancellationToken ct)
    {
        EnsureInRange(cheat, value);
        PointerPath path = await GetPathAsync(cheat, ct).ConfigureAwait(false);

        // Before the start, because the first state can arrive at once.
        bool added;
        lock (_frozenLock)
        {
            added = _frozen.TryAdd(cheat.Id, null);
        }

        try
        {
            _session.StartFreeze(cheat.Id, path, value);
        }
        catch when (added)
        {
            lock (_frozenLock)
            {
                _frozen.Remove(cheat.Id);
            }

            throw;
        }

        _log.Write(LogLevel.Info, $"{cheat.Name}: on, to be kept at {value}.");
        return true;
    }

    private async Task<bool> IsAvailableAsync(ValueCheat cheat, CancellationToken ct)
    {
        PointerPath path = await GetPathAsync(cheat, ct).ConfigureAwait(false);
        PointerStatus status = _session.ReadValue(path, cheat.Range.Default.Type).Status;
        if (status != PointerStatus.Ok)
        {
            _log.Write(LogLevel.Warning, $"{cheat.Name}: not on, because the value is not available ({status}).");
        }

        return status == PointerStatus.Ok;
    }

    private void OnFreezeStateChanged(string cheatId, FreezeState state)
    {
        FreezeState? previous;
        lock (_frozenLock)
        {
            if (!_frozen.TryGetValue(cheatId, out previous))
            {
                return; // Switched off in the meantime, or it belongs to the runner of a newer profile.
            }

            _frozen[cheatId] = state;
        }

        // The end of the session is logged by whoever owns it.
        string name = Find(cheatId).Name;
        switch (state)
        {
            case FreezeState.NotReady:
                _log.Write(LogLevel.Warning, $"{name}: waiting, because the value is not available right now.");
                break;
            case FreezeState.Paused:
                _log.Write(LogLevel.Warning, $"{name}: paused, because the anti-cheat check did not succeed.");
                break;
            case FreezeState.Active when previous is not null:
                _log.Write(LogLevel.Info, $"{name}: works again.");
                break;
        }

        FreezeStateChanged?.Invoke(cheatId, state);
    }

    private bool DisableCore(Cheat cheat)
    {
        bool wasFrozen;
        lock (_frozenLock)
        {
            wasFrozen = _frozen.Remove(cheat.Id);
        }

        if (wasFrozen)
        {
            _session.StopFreeze(cheat.Id);
            _log.Write(LogLevel.Info, $"{cheat.Name}: off. The current value stays.");
            return true;
        }

        if (!_session.ActivePatches.Contains(cheat.Id))
        {
            return true;
        }

        RestoreOutcome outcome = _session.DisablePatch(cheat.Id);
        if (_session.ActivePatches.Contains(cheat.Id))
        {
            _log.Write(LogLevel.Error, $"{cheat.Name}: still on, because the code could not be put back ({outcome}).");
            return false;
        }

        _log.Write(
            outcome == RestoreOutcome.Conflict ? LogLevel.Warning : LogLevel.Info,
            outcome == RestoreOutcome.Conflict
                ? $"{cheat.Name}: off, but something else had changed the code, so it was left alone."
                : $"{cheat.Name}: off ({outcome}).");
        return true;
    }

    /// <summary>A pattern is searched once per session, because the code does not move while the game runs.</summary>
    private async Task<PointerPath> GetPathAsync(ValueCheat cheat, CancellationToken ct)
    {
        if (cheat is PointerCheat pointer)
        {
            return pointer.Path;
        }

        if (!_locatedPaths.TryGetValue(cheat.Id, out PointerPath? path))
        {
            path = await _session.LocatePointerAsync(((AobPointerCheat)cheat).Pointer, ct).ConfigureAwait(false);
            _locatedPaths.Add(cheat.Id, path);
            _log.Write(LogLevel.Info, FormattableString.Invariant($"{cheat.Name}: found at {path.ModuleName}+0x{path.BaseOffset:X}."));
        }

        return path;
    }

    private async Task<T> RunAsync<T>(Cheat cheat, Func<Task<T>> action, CancellationToken ct)
    {
        await _operation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return _retired
                ? throw new InvalidOperationException("The profile was loaded again. Use the new list of cheats.")
                : await action().ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _log.Write(LogLevel.Error, $"{cheat.Name}: {error.Message}");
            throw;
        }
        finally
        {
            _operation.Release();
        }
    }
}
