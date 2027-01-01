using System.Diagnostics;
using SoloMod.Core.Steam;
using SoloMod.Tests.Harness;
using SoloMod.Tests.Integration;

namespace SoloMod.Tests.Desktop;

/// <summary>
/// A game with administrator rights. The user has to accept two questions of Windows, so these tests have their own switch:
/// SOLOMOD_ADMIN_TESTS. Run only <see cref="RestartAsAdministrator_ReachesTheGame"/>, which starts the other one.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(TimingCollection.Name)]
public sealed class AdminDesktopTests : IDisposable
{
    private static readonly TimeSpan UserTimeout = TimeSpan.FromSeconds(90);

    private readonly TempDirectory _directory = new();

    [AdminFact]
    public void RestartAsAdministrator_ReachesTheGame()
    {
        Assert.False(Elevation.IsElevated);
        string root = DummyGameProcess.FindRepositoryRoot();
        string data = _directory.File("data");
        Directory.CreateDirectory(Path.Combine(data, "profiles"));
        File.Copy(Path.Combine(root, "profiles", "dummy_target.json"), Path.Combine(data, "profiles", "dummy_target.json"));
        string log = _directory.File("administrator.txt");
        string command =
            $"$env:SOLOMOD_ADMIN_TESTS = '1'; Set-Location '{root}'; dotnet test SoloMod.slnx --no-build " +
            $"--filter FullyQualifiedName~{nameof(AdministratorPart)} *> '{log}'; exit $LASTEXITCODE";
        using Process other = Process.Start(new ProcessStartInfo("powershell.exe")
        {
            Arguments = $"-NoProfile -NonInteractive -Command \"{command}\"",
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        })!;
        WaitFor(() => other.HasExited || Process.GetProcessesByName("DummyGame").Length > 0);
        if (other.HasExited)
        {
            Assert.Fail(ReadLog()); // Until it has ended, it still writes the log.
        }

        using (SoloModApp app = SoloModApp.Start(data))
        {
            app.Connect("เกมน่าจะรันเป็น Admin");
            app.Press("restart-as-admin");
            app.WaitForExit(UserTimeout);
        }

        Assert.True(other.WaitForExit(UserTimeout), "The part with administrator rights did not end.");
        if (other.ExitCode != 0)
        {
            Assert.Fail(ReadLog());
        }

        string ReadLog() => File.Exists(log) ? File.ReadAllText(log) : "There is no log.";
    }

    [AdminFact]
    public void AdministratorPart()
    {
        if (!Elevation.IsElevated)
        {
            return; // Started together with the other one, which starts it again with the rights that it needs.
        }

        string result = _directory.File("rights.txt");
        string script =
            "([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent())" +
            $".IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) | Out-File '{result}.tmp'; " +
            $"Move-Item '{result}.tmp' '{result}'";
        GameLauncher.OpenThroughDesktop("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"", hidden: true);
        Assert.True(SpinWait.SpinUntil(() => File.Exists(result), TimeSpan.FromSeconds(20)));
        Assert.Equal("False", File.ReadAllText(result).Trim());

        using DummyGameProcess game = DummyGameProcess.Start();
        int first = WaitForProgram(0);
        using SoloModApp app = SoloModApp.Attach(WaitForProgram(first));
        app.Connect();
        app.Switch("unlimited_health.switch", on: true);
        float hp = game.Status().Hp;
        Assert.Equal(hp, game.Send("damage 1").Hp);
        app.Close();
        Assert.Equal(hp - 1, game.Send("damage 1").Hp);
    }

    public void Dispose() => _directory.Dispose();

    private static void WaitFor(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, UserTimeout));

    private static int WaitForProgram(int not)
    {
        int id = 0;
        WaitFor(() => (id = Process.GetProcessesByName("SoloMod").Select(p => p.Id).FirstOrDefault(p => p != not)) != 0);
        return id;
    }

    private sealed class AdminFactAttribute : FactAttribute
    {
        public AdminFactAttribute() => Skip = Environment.GetEnvironmentVariable("SOLOMOD_ADMIN_TESTS") == "1"
            ? null
            : "Asks for administrator rights. Set SOLOMOD_ADMIN_TESTS to 1 to run it.";
    }
}
