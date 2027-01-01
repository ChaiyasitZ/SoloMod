using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Core.Steam;
using SoloMod.Tests.Fakes;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class GameCatalogTests
{
    private static readonly SteamScan Steam = new([new SteamGame("10", "Game", @"C:\Games\Game", "777")], []);

    private readonly FakeProcessList _processes = new();

    [Theory]
    [InlineData("10", false, InstallStatus.Installed)]
    [InlineData("10", true, InstallStatus.Running)]
    [InlineData("20", false, InstallStatus.NotInstalled)]
    [InlineData("20", true, InstallStatus.Running)]
    public void Status(string appId, bool running, InstallStatus expected)
    {
        _processes.Run(running ? [42] : []);

        Assert.Equal(expected, Build(appId, null).Status);
    }

    [Theory]
    [InlineData("10", "777", "777", true)]
    [InlineData("10", "776", "777", false)]
    [InlineData("10", null, "777", true)]
    [InlineData("20", "776", null, true)]
    public void Version(string appId, string? profileVersion, string? installed, bool matches)
    {
        CatalogEntry entry = Build(appId, profileVersion);

        Assert.Equal((installed, matches), (entry.InstalledVersion, entry.VersionMatches));
    }

    [Fact]
    public void FailedSearch_StillShowsInstalledGames()
    {
        _processes.Failure = new InvalidOperationException();

        Assert.Equal(InstallStatus.Installed, Build("10", null).Status);
    }

    private CatalogEntry Build(string appId, string? version) => Assert.Single(GameCatalog.Build(
        [new GameProfile("game", "Game", appId, version, "game.exe", "game.exe", [])], Steam, _processes));
}
