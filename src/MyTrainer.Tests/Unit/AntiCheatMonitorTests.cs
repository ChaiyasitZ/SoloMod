using MyTrainer.Core.Memory;
using MyTrainer.Core.Safety;
using MyTrainer.Tests.Fakes;

namespace MyTrainer.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class AntiCheatMonitorTests : IDisposable
{
    private readonly FakeProcessNameSource _processes = new();
    private readonly FakeTimeProvider _time = new();
    private readonly AntiCheatMonitor _monitor;

    public AntiCheatMonitorTests() => _monitor = new AntiCheatMonitor(new AntiCheatGuard(_processes), () => [], _time);

    public void Dispose() => _monitor.Dispose();

    [Fact]
    public void EnsureAllowed_BeforeFirstCheck_Throws() => AssertBlocked(GuardStatus.NotChecked);

    [Fact]
    public void EnsureAllowed_ResultExpiresAfterTwoSeconds()
    {
        _monitor.CheckNow();

        _time.Advance(TimeSpan.FromSeconds(1.9));
        _monitor.EnsureAllowed();

        _time.Advance(TimeSpan.FromSeconds(0.2));
        AssertBlocked(GuardStatus.Stale);
    }

    [Fact]
    public void Start_ChecksEverySecond()
    {
        _monitor.CheckNow();
        _monitor.Start();

        _time.Advance(TimeSpan.FromSeconds(10));
        _monitor.EnsureAllowed();

        _processes.Add("BEService.exe");
        _time.Advance(TimeSpan.FromSeconds(1));
        AssertBlocked(GuardStatus.Blocked);
    }

    [Fact]
    public void Blocked_StaysBlockedAndNotifiesOnce()
    {
        int notifications = 0;
        _monitor.Blocked += (_, _) => notifications++;
        _processes.Add("vgc.exe");
        _monitor.CheckNow();

        _processes.Clear();
        _processes.Add("explorer.exe");
        _monitor.CheckNow();

        AssertBlocked(GuardStatus.Blocked);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public void CheckFailed_BlocksUntilNextSuccessfulCheck()
    {
        _processes.Failure = new InvalidOperationException();
        _monitor.CheckNow();
        AssertBlocked(GuardStatus.CheckFailed);

        _processes.Failure = null;
        _monitor.CheckNow();
        _monitor.EnsureAllowed();
    }

    [Fact]
    public void TargetModules_AreCheckedAndFailuresFailClosed()
    {
        using var detects = new AntiCheatMonitor(new AntiCheatGuard(_processes), () => ["EasyAntiCheat_x64.dll"], _time);
        using var fails = new AntiCheatMonitor(
            new AntiCheatGuard(_processes), () => throw new InvalidOperationException(), _time);

        Assert.Equal(GuardStatus.Blocked, detects.CheckNow().Status);
        Assert.Equal(GuardStatus.CheckFailed, fails.CheckNow().Status);
    }

    private void AssertBlocked(GuardStatus expected) =>
        Assert.Equal(expected, Assert.Throws<WriteBlockedException>(_monitor.EnsureAllowed).Status);
}
