using System.Diagnostics;
using MyTrainer.Core.Safety;
using MyTrainer.Tests.Fakes;

namespace MyTrainer.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class AntiCheatGuardTests
{
    [Theory]
    [InlineData("EasyAntiCheat.exe")]
    [InlineData("easyanticheat_eos.exe")]
    [InlineData("EasyAntiCheat")]
    [InlineData("BEService_x64.exe")]
    [InlineData("vgc.exe")]
    [InlineData("VGC")]
    [InlineData("vgtray.exe")]
    [InlineData("FACEITService.exe")]
    public void Check_AntiCheatProcess_IsBlockedAndNamed(string processName)
    {
        GuardResult result = new AntiCheatGuard(new FakeProcessNameSource(processName)).Check([]);

        Assert.Equal(GuardStatus.Blocked, result.Status);
        Assert.Contains(processName, result.Detection);
    }

    [Fact]
    public void Check_AntiCheatModuleInTarget_IsBlocked()
    {
        GuardResult result = new AntiCheatGuard(new FakeProcessNameSource()).Check(["kernel32.dll", "BEClient_x64.dll"]);

        Assert.Equal(GuardStatus.Blocked, result.Status);
    }

    [Theory]
    [InlineData("vgcore.exe")]
    [InlineData("MyEasyAntiCheatNotes.exe")]
    public void Check_UnrelatedProcess_IsAllowed(string processName)
    {
        GuardResult result = new AntiCheatGuard(new FakeProcessNameSource(processName)).Check(["kernel32.dll"]);

        Assert.Equal(GuardStatus.Allowed, result.Status);
    }

    [Fact]
    public void Check_SourceThrows_IsCheckFailed()
    {
        var source = new FakeProcessNameSource { Failure = new InvalidOperationException("no access") };

        Assert.Equal(GuardStatus.CheckFailed, new AntiCheatGuard(source).Check([]).Status);
    }

    [Fact]
    public void Check_NoProcessesAtAll_IsCheckFailed()
    {
        var source = new FakeProcessNameSource();
        source.Clear();

        Assert.Equal(GuardStatus.CheckFailed, new AntiCheatGuard(source).Check([]).Status);
    }

    [Fact]
    public void SystemProcessNameSource_ListsThisProcess()
    {
        using Process self = Process.GetCurrentProcess();

        Assert.Contains(self.ProcessName, new SystemProcessNameSource().GetProcessNames());
    }
}
