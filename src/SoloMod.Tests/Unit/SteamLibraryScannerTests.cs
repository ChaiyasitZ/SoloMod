using SoloMod.Core.Steam;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class SteamLibraryScannerTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public SteamLibraryScannerTests() => Directory.CreateDirectory(Path.Combine(Main, "steamapps"));

    private string Main => _directory.File("Steam");

    private string Second => _directory.File("Games");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Games_ComeFromEveryLibrary()
    {
        SaveLibraries(Main, Second);
        SaveGame(Main, "10", "First Game", "First");
        SaveGame(Second, "20", "Second Game", "Second");

        SteamScan scan = SteamLibraryScanner.Scan(Main);

        Assert.Empty(scan.Problems);
        Assert.Equal(
            [
                new SteamGame("10", "First Game", Path.Combine(Main, "steamapps", "common", "First"), "777"),
                new SteamGame("20", "Second Game", Path.Combine(Second, "steamapps", "common", "Second"), "777"),
            ],
            scan.Games);
    }

    [Fact]
    public void OldLibraryFormat_IsRead()
    {
        SaveVdf($"\"LibraryFolders\" {{ \"TimeNextStatsReport\" \"123\" \"1\" \"{Escape(Second)}\" }}");
        SaveGame(Second, "20", "Second Game", "Second");

        SteamScan scan = SteamLibraryScanner.Scan(Main);

        Assert.Empty(scan.Problems);
        Assert.Equal(["20"], scan.Games.Select(g => g.AppId));
    }

    [Fact]
    public void SameLibraryTwice_DoesNotRepeatGames()
    {
        // The registry has forward slashes and lower case, libraryfolders.vdf has neither.
        SaveLibraries(Main, Second, Second.ToUpperInvariant() + "\\");
        SaveGame(Main, "10", "First Game", "First");
        SaveGame(Second, "20", "Second Game", "Second");

        SteamScan scan = SteamLibraryScanner.Scan(Main.Replace('\\', '/').ToLowerInvariant());

        Assert.Equal(["10", "20"], scan.Games.Select(g => g.AppId));
    }

    [Fact]
    public void MissingLibrary_IsAProblemButOthersStay()
    {
        string unplugged = _directory.File("unplugged");
        SaveLibraries(Main, unplugged, Second);
        SaveGame(Main, "10", "First Game", "First");
        SaveGame(Second, "20", "Second Game", "Second");

        SteamScan scan = SteamLibraryScanner.Scan(Main);

        Assert.Equal(["10", "20"], scan.Games.Select(g => g.AppId));
        Assert.Contains(unplugged, Assert.Single(scan.Problems));
    }

    [Theory]
    [InlineData("\"AppState\" { \"appid\"")]
    [InlineData("\"AppState\" { \"appid\" \"30\" }")]
    [InlineData("")]
    public void BrokenManifest_IsAProblemButOthersStay(string manifest)
    {
        SaveLibraries(Main);
        SaveGame(Main, "10", "First Game", "First");
        File.WriteAllText(Path.Combine(Main, "steamapps", "appmanifest_30.acf"), manifest);

        SteamScan scan = SteamLibraryScanner.Scan(Main);

        Assert.Equal(["10"], scan.Games.Select(g => g.AppId));
        Assert.Contains("appmanifest_30.acf", Assert.Single(scan.Problems));
    }

    [Theory]
    [InlineData("4", true)]
    [InlineData("6", true)]
    [InlineData("1026", false)]
    public void OnlyFullyInstalledGames_AreListed(string stateFlags, bool listed)
    {
        SaveLibraries(Main);
        SaveGame(Main, "10", "First Game", "First", stateFlags);

        SteamScan scan = SteamLibraryScanner.Scan(Main);

        Assert.Equal(listed ? 1 : 0, scan.Games.Count);
        Assert.Empty(scan.Problems);
    }

    [Fact]
    public void BrokenLibraryList_StillScansTheMainFolder()
    {
        SaveVdf("\"libraryfolders\" {");
        SaveGame(Main, "10", "First Game", "First");

        SteamScan scan = SteamLibraryScanner.Scan(Main);

        Assert.Equal(["10"], scan.Games.Select(g => g.AppId));
        Assert.Contains("libraryfolders.vdf", Assert.Single(scan.Problems));
    }

    [Fact]
    public void BrokenLibraryEntry_IsAProblemButOthersStay()
    {
        SaveVdf($"\"libraryfolders\" {{ \"0\" {{ \"path\" \"{Escape(Main)}\" }} \"1\" {{ \"label\" \"\" }} \"2\" {{ \"path\" \"{Escape(Second)}\" }} }}");
        SaveGame(Main, "10", "First Game", "First");
        SaveGame(Second, "20", "Second Game", "Second");

        SteamScan scan = SteamLibraryScanner.Scan(Main);

        Assert.Equal(["10", "20"], scan.Games.Select(g => g.AppId));
        Assert.Contains("libraryfolders.vdf", Assert.Single(scan.Problems));
    }

    [Fact]
    public void WithoutSteam_ThereIsOnlyAProblem()
    {
        Assert.Single(SteamLibraryScanner.Scan(null).Problems);

        SteamScan scan = SteamLibraryScanner.Scan(_directory.File("not-there"));
        Assert.Empty(scan.Games);
        Assert.NotEmpty(scan.Problems);
    }

    private static string Escape(string path) => path.Replace("\\", "\\\\");

    private static void SaveGame(string library, string appId, string name, string folder, string stateFlags = "4")
    {
        string apps = Path.Combine(library, "steamapps");
        Directory.CreateDirectory(apps);
        File.WriteAllText(
            Path.Combine(apps, $"appmanifest_{appId}.acf"),
            $$"""
            "AppState"
            {
                "appid"      "{{appId}}"
                "name"       "{{name}}"
                "StateFlags" "{{stateFlags}}"
                "installdir" "{{folder}}"
                "buildid"    "777"
            }
            """);
    }

    private void SaveLibraries(params string[] libraries) => SaveVdf(
        $"\"libraryfolders\" {{ {string.Concat(libraries.Select((l, i) => $"\"{i}\" {{ \"path\" \"{Escape(l)}\" }} "))} }}");

    private void SaveVdf(string text) => File.WriteAllText(Path.Combine(Main, "steamapps", "libraryfolders.vdf"), text);
}
