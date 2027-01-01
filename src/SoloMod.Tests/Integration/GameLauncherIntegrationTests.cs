using System.Diagnostics;
using System.Globalization;
using SoloMod.Core.Steam;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class GameLauncherIntegrationTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    /// <summary>What Explorer starts has the rights of Explorer, no matter which rights the trainer has.</summary>
    [Fact]
    public void OpenThroughDesktop_MakesExplorerTheParent()
    {
        string result = _directory.File("parent.txt");
        string script =
            $"(Get-CimInstance Win32_Process -Filter ('ProcessId=' + $PID)).ParentProcessId | Out-File '{result}.tmp'; " +
            $"Move-Item '{result}.tmp' '{result}'";

        GameLauncher.OpenThroughDesktop("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"", hidden: true);

        Assert.True(SpinWait.SpinUntil(() => File.Exists(result), TimeSpan.FromSeconds(20)));
        using var parent = Process.GetProcessById(int.Parse(File.ReadAllText(result), CultureInfo.InvariantCulture));
        Assert.Equal("explorer", parent.ProcessName, ignoreCase: true);
    }
}
