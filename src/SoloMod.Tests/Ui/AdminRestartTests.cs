using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SoloMod.UI;

namespace SoloMod.Tests.Ui;

[Trait("Category", "Unit")]
public sealed class AdminRestartTests
{
    private ProcessStartInfo? _started;

    [Fact]
    public void NewProcess_AsksForAdministratorAndWaitsForThisOne()
    {
        Assert.True(Create().TryStart());

        Assert.Equal("runas", _started!.Verb);
        Assert.True(_started.UseShellExecute);
        Assert.Equal(Environment.ProcessPath, _started.FileName);
        Assert.Equal(["--wait-for", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)], _started.ArgumentList);
    }

    /// <summary>A process with other rights can start in another folder.</summary>
    [Fact]
    public void DataFolder_IsPassedOnAsAFullPath()
    {
        Assert.True(Create("my data").TryStart());

        Assert.Equal(["--data", Path.GetFullPath("my data")], _started!.ArgumentList.Skip(2));
    }

    [Fact]
    public void UserSaysNo_IsNotAnError() =>
        Assert.False(new AdminRestart(_ => throw new Win32Exception(1223), null).TryStart());

    [Fact]
    public void OtherFailure_IsNotHidden() =>
        Assert.Throws<Win32Exception>(() => new AdminRestart(_ => throw new Win32Exception(2), null).TryStart());

    [Fact]
    public void App_StartsWithNormalRights()
    {
        string app = Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "SoloMod.exe")));

        Match level = Assert.Single(Regex.Matches(app, "<requestedExecutionLevel[^>]*>"));
        Assert.Contains("level=\"asInvoker\"", level.Value);
        Assert.Contains("uiAccess=\"false\"", level.Value);
    }

    private AdminRestart Create(string? data = null) => new(
        info =>
        {
            _started = info;
            return null;
        },
        data);
}
