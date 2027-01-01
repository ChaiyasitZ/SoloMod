using SoloMod.Core.Diagnostics;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Settings;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class UserSettingsTests : IDisposable
{
    private static readonly Hotkey F1 = new(HotkeyModifiers.None, 0x70);
    private static readonly Hotkey F2 = new(HotkeyModifiers.None, 0x71);
    private static readonly Hotkey F3 = new(HotkeyModifiers.Control, 0x72);

    private static readonly GameProfile Profile = CreateProfile("game", GameValue.FromInt32(0), GameValue.FromInt32(5), GameValue.FromInt32(10));

    private readonly TempDirectory _directory = new();
    private readonly ActivityLog _log = new(TimeProvider.System);

    private string FilePath => _directory.File("settings.json");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Nothing_Chosen_UsesTheProfile()
    {
        UserSettings settings = Open();

        Assert.Equal(F1, HotkeyOf(settings, "gold"));
        Assert.Null(HotkeyOf(settings, "food"));
        Assert.Equal(GameValue.FromInt32(5), ValueOf(settings));
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Choices_SurviveARestart()
    {
        UserSettings settings = Open();
        Assert.Null(settings.SetHotkey(Profile, "gold", F3));
        settings.SetValue(Profile, "gold", GameValue.FromInt32(7));

        settings = Open();

        Assert.Equal(F3, HotkeyOf(settings, "gold"));
        Assert.Equal(GameValue.FromInt32(7), ValueOf(settings));
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public void NoHotkey_IsAlsoAChoice()
    {
        Open().SetHotkey(Profile, "gold", null);
        UserSettings settings = Open();
        Assert.Null(HotkeyOf(settings, "gold"));

        settings.ResetHotkey(Profile, "gold");

        Assert.Equal(F1, HotkeyOf(settings, "gold"));
        Assert.Equal(F1, HotkeyOf(Open(), "gold"));
    }

    [Fact]
    public void UsedHotkey_IsRefusedWithTheNameOfTheCheat()
    {
        UserSettings settings = Open();
        int changes = 0;
        settings.HotkeysChanged += _ => changes++;

        Assert.Equal("Gold", settings.SetHotkey(Profile, "food", F1));
        Assert.Null(HotkeyOf(settings, "food"));
        Assert.Equal(0, changes);

        // Once the first cheat gives it up it is free, and in another game it always was.
        Assert.Null(settings.SetHotkey(Profile, "gold", F2));
        Assert.Null(settings.SetHotkey(Profile, "food", F1));
        Assert.Null(settings.SetHotkey(CreateProfile("other", GameValue.FromInt32(0), GameValue.FromInt32(0), GameValue.FromInt32(1)), "food", F2));
        Assert.Equal(3, changes);
    }

    [Fact]
    public void SameHotkeyAgain_IsAccepted() => Assert.Null(Open().SetHotkey(Profile, "gold", F1));

    [Fact]
    public void Reset_IntoAConflict_IsLeftToTheWarningOfTheService()
    {
        UserSettings settings = Open();
        settings.SetHotkey(Profile, "gold", F2);
        settings.SetHotkey(Profile, "food", F1);

        settings.ResetHotkey(Profile, "gold");

        Assert.Equal(F1, HotkeyOf(settings, "gold"));
        Assert.Equal(F1, HotkeyOf(settings, "food"));
    }

    [Fact]
    public void ValueThatNoLongerFits_IsIgnoredButKept()
    {
        Open().SetValue(Profile, "gold", GameValue.FromInt32(9));
        UserSettings settings = Open();
        GameProfile narrow = CreateProfile("game", GameValue.FromInt32(0), GameValue.FromInt32(2), GameValue.FromInt32(3));
        Assert.Equal(GameValue.FromInt32(2), ValueOf(settings, narrow));

        Assert.Equal(GameValue.FromInt32(9), ValueOf(settings));
    }

    [Fact]
    public void ValueOfAnotherType_IsIgnored()
    {
        GameProfile floats = CreateProfile("game", GameValue.FromFloat(0), GameValue.FromFloat(1), GameValue.FromFloat(10));
        Open().SetValue(floats, "gold", GameValue.FromFloat(2.5f));

        Assert.Equal(GameValue.FromFloat(2.5f), ValueOf(Open(), floats));
        Assert.Equal(GameValue.FromInt32(5), ValueOf(Open()));
    }

    [Fact]
    public void ValueOutsideTheRange_IsRefused() => Assert.Throws<ArgumentOutOfRangeException>(
        () => Open().SetValue(Profile, "gold", GameValue.FromInt32(11)));

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{ "game": null }""")]
    [InlineData("""{ "game": { "gold": null } }""")]
    public void DamagedFile_IsPutAside(string json)
    {
        File.WriteAllText(FilePath, json);

        UserSettings settings = Open();

        Assert.Equal(F1, HotkeyOf(settings, "gold"));
        Assert.Equal(LogLevel.Warning, Assert.Single(_log.Entries).Level);
        Assert.Equal(json, File.ReadAllText(FilePath + ".corrupt"));
        settings.SetHotkey(Profile, "gold", F2);
        Assert.Equal(F2, HotkeyOf(Open(), "gold"));
    }

    [Theory]
    [InlineData("F12")]
    [InlineData("Shift+NumPad1")]
    public void HotkeyThatCannotWork_IsIgnored(string text)
    {
        File.WriteAllText(FilePath, $$"""{ "game": { "gold": { "Hotkey": "{{text}}" } } }""");

        Assert.Equal(F1, HotkeyOf(Open(), "gold"));
    }

    [Fact]
    public void FileThatCannotBeWritten_IsAWarningAndTheChoiceStays()
    {
        Directory.CreateDirectory(FilePath); // A folder is in the way.
        UserSettings settings = Open();

        settings.SetHotkey(Profile, "gold", F2);
        settings.SetValue(Profile, "gold", GameValue.FromInt32(6));

        Assert.Equal(F2, HotkeyOf(settings, "gold"));
        Assert.Equal(GameValue.FromInt32(6), ValueOf(settings));
        Assert.All(_log.Entries, e => Assert.Equal(LogLevel.Warning, e.Level));
        Assert.NotEmpty(_log.Entries);
    }

    /// <summary>Another program, such as a backup, can have the file open while SoloMod starts.</summary>
    [Fact]
    public void FileThatCannotBeReadAtFirst_KeepsWhatIsInIt()
    {
        UserSettings earlier = Open();
        earlier.SetValue(Profile, "gold", GameValue.FromInt32(9));
        earlier.SetHotkey(Profile, "gold", F2);
        earlier.SetHotkey(Profile, "food", F3);
        string before = File.ReadAllText(FilePath);
        UserSettings settings;
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            settings = Open();
            settings.SetHotkey(Profile, "gold", null);
            Assert.Null(HotkeyOf(settings, "gold"));
        }

        Assert.Equal(before, File.ReadAllText(FilePath));
        var changed = new List<string>();
        settings.HotkeysChanged += changed.Add;

        settings.SetValue(Profile, "gold", GameValue.FromInt32(7));

        Assert.Contains("game", changed); // The hotkeys from the file count from now on.
        Assert.All([settings, Open()], s =>
        {
            Assert.Equal(GameValue.FromInt32(7), ValueOf(s));
            Assert.Null(HotkeyOf(s, "gold"));
            Assert.Equal(F3, HotkeyOf(s, "food"));
        });
    }

    private static Hotkey? HotkeyOf(UserSettings settings, string id) =>
        settings.HotkeyOf(Profile, Profile.Cheats.Single(c => c.Id == id));

    private static GameValue ValueOf(UserSettings settings, GameProfile? profile = null) =>
        settings.ValueOf(profile ?? Profile, (ValueCheat)(profile ?? Profile).Cheats[0]);

    private static GameProfile CreateProfile(string id, GameValue minimum, GameValue value, GameValue maximum)
    {
        var range = new ValueRange(value, minimum, maximum, null);
        var path = new PointerPath("game.exe", 0, []);
        return new GameProfile(id, "Game", "1", null, "game.exe", "game.exe",
        [
            new PointerCheat("gold", "Gold", F1, ValueMode.Set, range, path),
            new PointerCheat("food", "Food", null, ValueMode.Set, range, path),
        ]);
    }

    private UserSettings Open() => new(FilePath, _log);
}
