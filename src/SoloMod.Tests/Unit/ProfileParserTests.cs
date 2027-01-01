using System.Text.Json.Nodes;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Unit;

/// <summary>Every case starts from the example in PRD section 4, so the document and the parser cannot drift apart.</summary>
[Trait("Category", "Unit")]
public sealed class ProfileParserTests
{
    private const string FileName = "example_game.json";
    private static readonly string Example = ReadExample();

    [Fact]
    public void Example_IsReadCompletely()
    {
        ParsedProfile parsed = ProfileParser.Parse(FileName, Example);

        Assert.Empty(parsed.Errors);
        Assert.Empty(parsed.Warnings);
        GameProfile profile = parsed.Profile!;
        Assert.Equal("example_game", profile.GameId);
        Assert.Equal("Example Single-Player Game", profile.Title);
        Assert.Equal("123456", profile.SteamAppId);
        Assert.Equal("9876543", profile.GameVersion);
        Assert.Equal("GameName-Win64-Shipping.exe", profile.ProcessName);
        Assert.Equal("GameName-Win64-Shipping.exe", profile.DefaultModule);
        Assert.Equal(3, profile.Cheats.Count);
    }

    [Fact]
    public void Example_Patch()
    {
        var cheat = Assert.IsType<PatchCheat>(ParseExample().Cheats[0]);

        Assert.Equal(("unlimited_health", "Unlimited Health"), (cheat.Id, cheat.Name));
        Assert.Equal(new Hotkey(HotkeyModifiers.None, 0x61), cheat.Hotkey);
        Assert.Equal("unlimited_health", cheat.Patch.Id);
        Assert.Equal("GameName-Win64-Shipping.exe", cheat.Patch.ModuleName);
        Assert.Equal(12, cheat.Patch.Pattern.Length);
        Assert.Equal((1, 0), (cheat.Patch.ExpectedMatches, cheat.Patch.PatchOffset));
        Assert.Equal([0xF3, 0x0F, 0x11, 0x43, 0x10], cheat.Patch.ExpectedBytes);
        Assert.Equal([0x90, 0x90, 0x90, 0x90, 0x90], cheat.Patch.PatchBytes);
    }

    [Fact]
    public void Example_Pointer()
    {
        var cheat = Assert.IsType<PointerCheat>(ParseExample().Cheats[1]);

        Assert.Equal(ValueMode.Set, cheat.Mode);
        Assert.Equal("GameName-Win64-Shipping.exe", cheat.Path.ModuleName);
        Assert.Equal(0x01A2B3C0, cheat.Path.BaseOffset);
        Assert.Equal([0x10, 0x48, 0x120], cheat.Path.Offsets);
        Assert.Equal(
            new ValueRange(
                GameValue.FromInt32(99999), GameValue.FromInt32(0), GameValue.FromInt32(9999999), GameValue.FromInt32(100)),
            cheat.Range);
    }

    [Fact]
    public void Example_AobPointer()
    {
        var cheat = Assert.IsType<AobPointerCheat>(ParseExample().Cheats[2]);

        Assert.Equal(ValueMode.Freeze, cheat.Mode);
        Assert.Null(cheat.Hotkey);
        Assert.Equal("GameName-Win64-Shipping.exe", cheat.Pointer.ModuleName);
        Assert.Equal(10, cheat.Pointer.Pattern.Length);
        Assert.Equal((3, 7), (cheat.Pointer.DisplacementOffset, cheat.Pointer.InstructionEnd));
        Assert.Equal([0x10, 0x50], cheat.Pointer.Offsets);
        Assert.Equal(
            new ValueRange(GameValue.FromFloat(100), GameValue.FromFloat(0), GameValue.FromFloat(100), GameValue.FromFloat(1)),
            cheat.Range);
    }

    [Theory]
    [InlineData("schema_version", "2")]
    [InlineData("schema_version", null)]
    [InlineData("game_id", "\"other_game\"")]
    [InlineData("game_id", "\"Example_Game\"")]
    [InlineData("title", "\" \"")]
    [InlineData("steam_app_id", "\"12a\"")]
    [InlineData("steam_app_id", "123456")]
    [InlineData("architecture", "\"x86\"")]
    [InlineData("process_name", "\"C:\\\\Games\\\\game.exe\"")]
    [InlineData("default_module", null)]
    [InlineData("game_versoin", "\"1\"")]
    [InlineData("cheats", "{}")]
    [InlineData("cheats[0]", "1")]
    [InlineData("cheats[1].id", "\"unlimited_health\"")]
    [InlineData("cheats[0].name", null)]
    [InlineData("cheats[0].type", "\"magic\"")]
    [InlineData("cheats[0].hotkey", "\"F12\"")]
    [InlineData("cheats[0].patern", "\"90\"")]
    [InlineData("cheats[0].pattern", "\"F3 0F 1\"")]
    [InlineData("cheats[0].expected_matches", "0")]
    [InlineData("cheats[0].expected_matches", "17")]
    [InlineData("cheats[0].expected_matches", "1.5")]
    [InlineData("cheats[0].patch_offset", "4097")]
    [InlineData("cheats[0].patch_offset", null)]
    [InlineData("cheats[0].patch_bytes", "\"90 90\"")]
    [InlineData("cheats[0].patch_bytes", "\"90 90 ?? 90 90\"")]
    [InlineData("cheats[0].patch_bytes", "\"\"")]
    [InlineData("cheats[1].mode", "\"toggle\"")]
    [InlineData("cheats[1].value_type", "\"int16\"")]
    [InlineData("cheats[1].base_offset", "\"1A2B\"")]
    [InlineData("cheats[1].base_offset", "\"-0x10\"")]
    [InlineData("cheats[1].base_offset", "\"0xFFFFFFFFFFFFFFFF\"")]
    [InlineData("cheats[1].offsets", "\"0x10\"")]
    [InlineData("cheats[1].offsets[1]", "\"48\"")]
    [InlineData("cheats[1].default_value", "10000000")]
    [InlineData("cheats[1].default_value", "\"5\"")]
    [InlineData("cheats[1].default_value", "1.5")]
    [InlineData("cheats[1].default_value", null)]
    [InlineData("cheats[1].min", "10000000")]
    [InlineData("cheats[1].step", "0")]
    [InlineData("cheats[2].expected_matches", "2")]
    [InlineData("cheats[2].displacement_offset", "4")]
    [InlineData("cheats[2].displacement_offset", "-1")]
    [InlineData("cheats[2].instruction_end", "11")]
    public void InvalidField_IsReportedByFileAndPath(string path, string? json)
    {
        ParsedProfile parsed = ProfileParser.Parse(FileName, Change(path, json));

        Assert.Null(parsed.Profile);
        ProfileMessage error = Assert.Single(parsed.Errors);
        Assert.Equal((FileName, path), (error.FileName, error.Field));
        Assert.NotEmpty(error.Text);
    }

    [Fact]
    public void Patch_LongerThan64Bytes_IsRejected()
    {
        string bytes = $"\"{string.Join(' ', Enumerable.Repeat("90", 65))}\"";

        ParsedProfile parsed = ProfileParser.Parse(
            FileName, Change("cheats[0].patch_bytes", bytes, Change("cheats[0].expected_bytes", bytes)));

        Assert.Equal(["cheats[0].expected_bytes", "cheats[0].patch_bytes"], parsed.Errors.Select(e => e.Field));
    }

    [Fact]
    public void Value_OutsideItsType_IsRejected()
    {
        ParsedProfile parsed = ProfileParser.Parse(
            FileName, Change("cheats[1].default_value", "256", Change("cheats[1].value_type", "\"byte\"")));

        Assert.Equal(["cheats[1].default_value", "cheats[1].max"], parsed.Errors.Select(e => e.Field));
    }

    [Fact]
    public void AllErrors_AreReportedTogether()
    {
        ParsedProfile parsed = ProfileParser.Parse(
            FileName, Change("architecture", "\"x86\"", Change("cheats[0].pattern", "\"zz\"", Change("cheats[2].mode", null))));

        Assert.Equal(["architecture", "cheats[0].pattern", "cheats[2].mode"], parsed.Errors.Select(e => e.Field));
    }

    [Fact]
    public void Int64_KeepsFullPrecision()
    {
        string json = Change("cheats[1].value_type", "\"int64\"");
        json = Change("cheats[1].max", "9223372036854775807", Change("cheats[1].default_value", "9223372036854775807", json));

        var cheat = Assert.IsType<PointerCheat>(ProfileParser.Parse(FileName, json).Profile!.Cheats[1]);

        Assert.Equal(GameValue.FromInt64(long.MaxValue), cheat.Range.Default);
    }

    [Theory]
    [InlineData("byte", "0", "255")]
    [InlineData("int32", "-2147483648", "2147483647")]
    [InlineData("int64", "-9223372036854775808", "9223372036854775807")]
    [InlineData("float", "-3.4028235E+38", "3.4028235E+38")]
    [InlineData("double", "-1.7976931348623157E+308", "1.7976931348623157E+308")]
    public void WithoutLimits_TheWholeTypeIsAllowed(string type, string minimum, string maximum)
    {
        string json = Change("cheats[1].value_type", $"\"{type}\"", Change("cheats[1].default_value", "5"));
        json = Change("cheats[1].min", null, Change("cheats[1].max", null, Change("cheats[1].step", null, json)));

        var cheat = Assert.IsType<PointerCheat>(ProfileParser.Parse(FileName, json).Profile!.Cheats[1]);

        Assert.Equal((minimum, maximum), (cheat.Range.Minimum.ToString(), cheat.Range.Maximum.ToString()));
        Assert.Null(cheat.Range.Step);
    }

    [Fact]
    public void OptionalFields_CanBeLeftOutOrSet()
    {
        string json = Change("game_version", null, Change("cheats[0].expected_matches", null));
        json = Change("cheats[0].module", "\"engine.dll\"", Change("cheats[1].offsets[0]", "\"-0x10\"", json));

        GameProfile profile = ProfileParser.Parse(FileName, json).Profile!;

        Assert.Null(profile.GameVersion);
        PatchDefinition patch = Assert.IsType<PatchCheat>(profile.Cheats[0]).Patch;
        Assert.Equal(("engine.dll", 1), (patch.ModuleName, patch.ExpectedMatches));
        Assert.Equal(-0x10, Assert.IsType<PointerCheat>(profile.Cheats[1]).Path.Offsets[0]);
    }

    [Fact]
    public void RepeatedHotkey_IsOnlyAWarning()
    {
        ParsedProfile parsed = ProfileParser.Parse(FileName, Change("cheats[1].hotkey", "\"numpad1\""));

        Assert.NotNull(parsed.Profile);
        Assert.Equal("cheats[1].hotkey", Assert.Single(parsed.Warnings).Field);
    }

    [Theory]
    [InlineData("Shift+NumPad1", false)]
    [InlineData("Ctrl+Shift+NumPad1", false)]
    [InlineData("Ctrl+NumPad1", true)]
    [InlineData("Alt+NumPad1", true)]
    [InlineData("Shift+F1", true)]
    public void ShiftWithTheNumPad_IsLeftOutWithAWarning(string text, bool works)
    {
        ParsedProfile parsed = ProfileParser.Parse(FileName, Change("cheats[0].hotkey", $"\"{text}\""));

        Assert.Equal(works, parsed.Profile!.Cheats[0].Hotkey is not null);
        Assert.Equal(works ? [] : ["cheats[0].hotkey"], parsed.Warnings.Select(w => w.Field));
    }

    [Theory]
    [InlineData("{\n  \"schema_version\": 1,\n  oops\n}", "line 3")]
    [InlineData("", "line 1")]
    public void BrokenJson_IsOneErrorWithTheLine(string json, string line)
    {
        ParsedProfile parsed = ProfileParser.Parse(FileName, json);

        Assert.Null(parsed.Profile);
        Assert.Contains(line, Assert.Single(parsed.Errors).Text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{ \"schema_version\": 1, \"schema_version\": 1 }")]
    [InlineData("{ \"title\": \"\\uD800\" }")]
    public void OddJson_IsAnErrorAndDoesNotThrow(string json)
    {
        ParsedProfile parsed = ProfileParser.Parse(FileName, json);

        Assert.Null(parsed.Profile);
        Assert.NotEmpty(parsed.Errors);
    }

    [Fact]
    public void Range_Contains_ChecksLimitsAndType()
    {
        var range = new ValueRange(GameValue.FromFloat(1), GameValue.FromFloat(-2.5f), GameValue.FromFloat(10), null);

        Assert.True(range.Contains(GameValue.FromFloat(-2.5f)));
        Assert.True(range.Contains(GameValue.FromFloat(10)));
        Assert.False(range.Contains(GameValue.FromFloat(-2.6f)));
        Assert.False(range.Contains(GameValue.FromFloat(10.1f)));
        Assert.False(range.Contains(GameValue.FromFloat(float.NaN)));
        Assert.False(range.Contains(GameValue.FromInt32(5)));
    }

    private static GameProfile ParseExample() => ProfileParser.Parse(FileName, Example).Profile!;

    private static string ReadExample()
    {
        string prd = File.ReadAllText(Path.Combine(DummyGameProcess.FindRepositoryRoot(), "PRD.md"));
        int start = prd.IndexOf("```json", StringComparison.Ordinal) + "```json".Length;
        return prd[start..prd.IndexOf("```", start, StringComparison.Ordinal)];
    }

    /// <summary>Sets one value, or removes it when <paramref name="value"/> is null.</summary>
    private static string Change(string path, string? value, string? json = null)
    {
        JsonNode root = JsonNode.Parse(json ?? Example)!;
        string[] parts = path.Replace("[", ".[").Split('.');
        JsonNode parent = parts[..^1].Aggregate(root, (node, part) => part[0] == '[' ? node[Index(part)]! : node[part]!);
        string last = parts[^1];
        if (last[0] == '[')
        {
            parent[Index(last)] = JsonNode.Parse(value!);
        }
        else if (value is null)
        {
            Assert.True(parent.AsObject().Remove(last));
        }
        else
        {
            parent[last] = JsonNode.Parse(value);
        }

        return root.ToJsonString();
    }

    private static int Index(string part) => int.Parse(part.AsSpan(1, part.Length - 2));
}
