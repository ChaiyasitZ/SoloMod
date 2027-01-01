using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Sessions;

namespace SoloMod.Core.Profiles;

/// <summary>Switches the cheats of one profile in one attached game. One operation runs at a time.</summary>
public sealed class CheatRunner(TrainerSession session, GameProfile profile, ActivityLog log)
{
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly Dictionary<string, PointerPath> _locatedPaths = [];
    private readonly Lock _frozenLock = new();
    private readonly HashSet<string> _frozen = [];
    private bool _retired;

    /// <summary>The patches that are in the game and the values that are being frozen.</summary>
    public IReadOnlyCollection<string> ActiveCheats
    {
        get
        {
            IReadOnlyList<string> patches = session.ActivePatches;
            lock (_frozenLock)
            {
                return session.State == SessionState.Attached ? [.. patches, .. _frozen] : patches;
            }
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
                return session.SetValue(await GetPathAsync(cheat, ct).ConfigureAwait(false), value);
            }
            catch (InvalidOperationException) when (session.State != SessionState.Attached)
            {
                return PointerStatus.SessionEnded;
            }
        }, ct).ConfigureAwait(false);

        if (status == PointerStatus.Ok)
        {
            log.Write(LogLevel.Info, $"{cheat.Name}: set to {value}.");
        }
        else
        {
            log.Write(LogLevel.Warning, $"{cheat.Name}: not set, because the value is not available ({status}).");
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
        profile.Cheats.FirstOrDefault(c => c.Id == cheatId) ??
        throw new ArgumentException($"There is no cheat \"{cheatId}\".", nameof(cheatId));

    private async Task<bool> EnablePatchAsync(PatchCheat cheat, CancellationToken ct)
    {
        if (session.ActivePatches.Contains(cheat.Id))
        {
            return false;
        }

        await session.EnablePatchAsync(cheat.Patch, ct).ConfigureAwait(false);
        log.Write(LogLevel.Info, $"{cheat.Name}: on.");
        return true;
    }

    private async Task<bool> EnableFreezeAsync(ValueCheat cheat, GameValue value, CancellationToken ct)
    {
        EnsureInRange(cheat, value);
        session.StartFreeze(cheat.Id, await GetPathAsync(cheat, ct).ConfigureAwait(false), value);
        lock (_frozenLock)
        {
            _frozen.Add(cheat.Id);
        }

        log.Write(LogLevel.Info, $"{cheat.Name}: frozen at {value}.");
        return true;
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
            session.StopFreeze(cheat.Id);
            log.Write(LogLevel.Info, $"{cheat.Name}: off. The current value stays.");
            return true;
        }

        if (!session.ActivePatches.Contains(cheat.Id))
        {
            return true;
        }

        RestoreOutcome outcome = session.DisablePatch(cheat.Id);
        if (session.ActivePatches.Contains(cheat.Id))
        {
            log.Write(LogLevel.Error, $"{cheat.Name}: still on, because the code could not be put back ({outcome}).");
            return false;
        }

        log.Write(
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
            path = await session.LocatePointerAsync(((AobPointerCheat)cheat).Pointer, ct).ConfigureAwait(false);
            _locatedPaths.Add(cheat.Id, path);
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
            log.Write(LogLevel.Error, $"{cheat.Name}: {error.Message}");
            throw;
        }
        finally
        {
            _operation.Release();
        }
    }
}
