using System.ComponentModel;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Steam;

namespace SoloMod.Tests.Unit;

/// <summary>Nothing is really opened here.</summary>
[Trait("Category", "Unit")]
public sealed class GameLauncherTests
{
    private readonly ActivityLog _log = new(TimeProvider.System);
    private readonly List<string> _direct = [];
    private readonly List<string> _desktop = [];

    [Fact]
    public void NormalRights_OpenDirectly()
    {
        Assert.True(Create(elevated: false).LaunchSteamGame("123456"));

        Assert.Equal(["steam://rungameid/123456"], _direct);
        Assert.Empty(_desktop);
    }

    /// <summary>Otherwise the game would also run as administrator.</summary>
    [Fact]
    public void Elevated_OpensThroughTheDesktop()
    {
        Assert.True(Create(elevated: true).LaunchSteamGame("123456"));

        Assert.Equal(["steam://rungameid/123456"], _desktop);
        Assert.Empty(_direct);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("000")]
    [InlineData("12a")]
    [InlineData("-1")]
    [InlineData("1/../../install/2")]
    [InlineData("1 2")]
    [InlineData("๑๒")]
    public void AnythingButANumber_IsRefused(string id)
    {
        Assert.False(Create(elevated: false).LaunchSteamGame(id));

        Assert.Empty(_direct);
        Assert.Equal(LogLevel.Error, Assert.Single(_log.Entries).Level);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failure_IsLoggedAndNeverTriedInAnotherWay(bool elevated)
    {
        var launcher = new GameLauncher(
            _log, () => elevated, target => Fail(_direct, target), target => Fail(_desktop, target));

        Assert.False(launcher.LaunchSteamGame("1"));

        Assert.Equal(elevated ? 0 : 1, _direct.Count);
        Assert.Equal(elevated ? 1 : 0, _desktop.Count);
        Assert.Contains("no handler", Assert.Single(_log.Entries).Message);
    }

    private static void Fail(List<string> calls, string target)
    {
        calls.Add(target);
        throw new Win32Exception(1155, "no handler");
    }

    private GameLauncher Create(bool elevated) => new(_log, () => elevated, _direct.Add, _desktop.Add);
}
