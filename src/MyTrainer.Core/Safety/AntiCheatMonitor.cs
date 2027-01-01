using MyTrainer.Core.Memory;

namespace MyTrainer.Core.Safety;

/// <summary>
/// Repeats the anti-cheat check while attached and keeps the write gate closed unless the latest check
/// is both clean and recent. Once something is detected the gate never opens again.
/// </summary>
public sealed class AntiCheatMonitor(AntiCheatGuard guard, Func<IReadOnlyList<string>> targetModules, TimeProvider time)
    : IWriteGate, IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ResultLifetime = TimeSpan.FromSeconds(2);

    private readonly Lock _checkLock = new();
    private readonly Lock _stateLock = new();
    private GuardResult _latest = new(GuardStatus.NotChecked, null);
    private long _checkedAt;
    private ITimer? _timer;

    /// <summary>Raised once, on the thread that ran the check.</summary>
    public event EventHandler<GuardResult>? Blocked;

    public void Start() => _timer ??= time.CreateTimer(_ => CheckNow(), null, CheckInterval, CheckInterval);

    public GuardResult CheckNow()
    {
        GuardResult result;
        lock (_checkLock)
        {
            lock (_stateLock)
            {
                if (_latest.Status == GuardStatus.Blocked)
                {
                    return _latest;
                }
            }

            // Taken before the check, so a slow check shortens the lifetime of its result.
            long startedAt = time.GetTimestamp();
            result = Check();
            lock (_stateLock)
            {
                _latest = result;
                _checkedAt = startedAt;
            }
        }

        if (result.Status == GuardStatus.Blocked)
        {
            Blocked?.Invoke(this, result);
        }

        return result;
    }

    public void EnsureAllowed()
    {
        GuardResult latest;
        lock (_stateLock)
        {
            latest = _latest;
            if (latest.Status == GuardStatus.Allowed && time.GetElapsedTime(_checkedAt) > ResultLifetime)
            {
                latest = new GuardResult(GuardStatus.Stale, null);
            }
        }

        if (latest.Status != GuardStatus.Allowed)
        {
            throw new WriteBlockedException(latest);
        }
    }

    public void Dispose() => _timer?.Dispose();

    private GuardResult Check()
    {
        IReadOnlyList<string> modules;
        try
        {
            modules = targetModules();
        }
        catch (Exception error)
        {
            return new GuardResult(GuardStatus.CheckFailed, error.Message);
        }

        return guard.Check(modules);
    }
}
