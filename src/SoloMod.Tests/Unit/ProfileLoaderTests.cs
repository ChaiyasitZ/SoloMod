using System.Text;
using SoloMod.Core.Profiles;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class ProfileLoaderTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ProfileLoader _loader;

    public ProfileLoaderTests() => _loader = new ProfileLoader(_directory.File("."));

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void BrokenFile_DoesNotAffectOthers()
    {
        Save("good.json", Profile("good", "Good"));
        Save("bad.json", "{ oops");

        LoadedProfiles loaded = _loader.Load();

        Assert.Equal(["good"], loaded.Profiles.Select(p => p.GameId));
        Assert.Equal("bad.json", Assert.Single(loaded.Errors).FileName);
    }

    [Fact]
    public void NotepadFile_WithBomCommentsAndTrailingComma_IsLoaded()
    {
        string json = Profile("game", "เกมทดสอบ").Replace("\"cheats\": []", "\"cheats\": [], // nothing yet\r\n");
        File.WriteAllText(_directory.File("game.json"), json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        LoadedProfiles loaded = _loader.Load();

        Assert.Empty(loaded.Errors);
        Assert.Equal("เกมทดสอบ", Assert.Single(loaded.Profiles).Title);
    }

    [Fact]
    public void Profiles_AreSortedByTitle_AndOtherFilesIgnored()
    {
        Save("a.json", Profile("a", "Zebra"));
        Save("b.json", Profile("b", "apple"));
        Save("c.json", Profile("c", "Mango"));
        Save("notes.txt", "not a profile");

        LoadedProfiles loaded = _loader.Load();

        Assert.Empty(loaded.Errors);
        Assert.Equal(["apple", "Mango", "Zebra"], loaded.Profiles.Select(p => p.Title));
    }

    [Fact]
    public void Warnings_AreCollected()
    {
        const string Cheat =
            """{ "id": "ID", "name": "n", "type": "pointer_write", "mode": "set", "hotkey": "F1", "value_type": "int32", "base_offset": "0x10", "offsets": [], "default_value": 1 }""";
        Save("game.json", Profile("game", "Game").Replace(
            "\"cheats\": []", $"\"cheats\": [{Cheat}, {Cheat.Replace("ID", "other")}]"));

        LoadedProfiles loaded = _loader.Load();

        Assert.Single(loaded.Profiles);
        Assert.Equal(("game.json", "cheats[1].hotkey"), (loaded.Warnings.Single().FileName, loaded.Warnings.Single().Field));
    }

    [Fact]
    public void MissingFolder_IsEmpty()
    {
        LoadedProfiles loaded = new ProfileLoader(_directory.File("missing")).Load();

        Assert.Empty(loaded.Profiles);
        Assert.Empty(loaded.Errors);
    }

    [Fact]
    public void LockedFile_IsAnErrorOfThatFileOnly()
    {
        Save("good.json", Profile("good", "Good"));
        Save("locked.json", Profile("locked", "Locked"));
        using FileStream locked = new(_directory.File("locked.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        LoadedProfiles loaded = _loader.Load();

        Assert.Equal(["good"], loaded.Profiles.Select(p => p.GameId));
        Assert.Equal("locked.json", Assert.Single(loaded.Errors).FileName);
    }

    [Fact]
    public void HugeFile_IsRejected()
    {
        Save("huge.json", Profile("huge", "Huge") + new string(' ', 1024 * 1024));

        LoadedProfiles loaded = _loader.Load();

        Assert.Empty(loaded.Profiles);
        Assert.Equal("huge.json", Assert.Single(loaded.Errors).FileName);
    }

    [Fact]
    public void LoadAgain_SeesNewFiles()
    {
        Assert.Empty(_loader.Load().Profiles);

        Save("game.json", Profile("game", "Game"));

        Assert.Single(_loader.Load().Profiles);
    }

    private static string Profile(string id, string title) =>
        $$"""
        {
          "schema_version": 1, "game_id": "{{id}}", "title": "{{title}}", "steam_app_id": "1", "architecture": "x64",
          "process_name": "game.exe", "default_module": "game.exe", "cheats": []
        }
        """;

    private void Save(string name, string text) => File.WriteAllText(_directory.File(name), text);
}
