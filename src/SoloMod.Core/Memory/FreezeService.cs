using System.Diagnostics;
using SoloMod.Core.Safety;

namespace SoloMod.Core.Memory;

public enum FreezeState
{
    Active,

    /// <summary>The pointer leads nowhere right now, for example in a menu. It is tried again every round.</summary>
    NotReady,

    /// <summary>There is no valid anti-cheat check right now. Nothing is written until one succeeds.</summary>
    Paused,
    Blocked,
    TargetExited,
}

public sealed record FreezeEntry(string Id, nuint ModuleBase, PointerPath Path, GameValue Value);

/// <summary>Keeps writing values from a single background loop.</summary>
public sealed class FreezeService : IAsyncDisposable
{
    private readonly IProcessMemory _memory;
    private readonly PeriodicTimer _timer;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, FreezeEntry> _entries = [];
    private readonly Dictionary<string, FreezeState> _states = [];
    private readonly Task _loop;

    public FreezeService(IProcessMemory memory, TimeSpan interval)
    {
        _memory = memory;
        _timer = new PeriodicTimer(interval);
        _loop = Task.Run(RunAsync);
    }

    /// <summary>Raised on the background loop, and only when the state of a cheat changes.</summary>
    public event Action<string, FreezeState>? StateChanged;

    public void AddOrUpdate(FreezeEntry entry)
    {
        lock (_lock)
        {
            _entries[entry.Id] = entry;
        }
    }

    /// <summary>Once this returns, the value is not written again. The current value stays in the game.</summary>
    public bool Remove(string id)
    {
        lock (_lock)
        {
            _states.Remove(id);
            return _entries.Remove(id);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _timer.Dispose();
        await _loop.ConfigureAwait(false);
    }

    private async Task RunAsync()
    {
        bool stopped = false;
        while (!stopped && await _timer.WaitForNextTickAsync().ConfigureAwait(false))
        {
            var changes = new List<(string Id, FreezeState State)>();
            lock (_lock)
            {
                stopped = WriteAll(changes);
            }

            // Outside the lock, so that handlers may call back into this class.
            foreach ((string id, FreezeState state) in changes)
            {
                try
                {
                    StateChanged?.Invoke(id, state);
                }
                catch (Exception error)
                {
                    Trace.TraceError($"A freeze state handler failed: {error}"); // Its bug must not stop the freezing.
                }
            }
        }
    }

    /// <summary>Returns true when writing is over for good.</summary>
    private bool WriteAll(List<(string Id, FreezeState State)> changes)
    {
        foreach (FreezeEntry entry in _entries.Values)
        {
            FreezeState state;
            try
            {
                state = Write(entry);
            }
            catch (WriteBlockedException blocked) when (blocked.Status != GuardStatus.Blocked)
            {
                state = _memory.HasExited ? FreezeState.TargetExited : FreezeState.Paused;
            }
            catch (WriteBlockedException)
            {
                state = FreezeState.Blocked;
            }

            if (state is FreezeState.Blocked or FreezeState.TargetExited)
            {
                foreach (string id in _entries.Keys)
                {
                    SetState(id, state, changes);
                }

                return true;
            }

            SetState(entry.Id, state, changes);
        }

        return false;
    }

    private FreezeState Write(FreezeEntry entry)
    {
        PointerResolution target = PointerResolver.Resolve(_memory, entry.ModuleBase, entry.Path);
        if (target.Status == PointerStatus.Ok && _memory.TryWrite(target.Address, entry.Value.ToBytes()))
        {
            return FreezeState.Active;
        }

        return _memory.HasExited ? FreezeState.TargetExited : FreezeState.NotReady;
    }

    private void SetState(string id, FreezeState state, List<(string Id, FreezeState State)> changes)
    {
        if (!_states.TryGetValue(id, out FreezeState previous) || previous != state)
        {
            _states[id] = state;
            changes.Add((id, state));
        }
    }
}
