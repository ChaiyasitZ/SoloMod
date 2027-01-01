using System.Globalization;
using System.Text.Json;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Sessions;

namespace SoloMod.Core.Profiles;

/// <param name="Field">For example "cheats[1].patch_bytes". Empty when the message is about the whole file.</param>
public sealed record ProfileMessage(string FileName, string Field, string Text);

/// <param name="Profile">Null when there is any error.</param>
public sealed record ParsedProfile(
    GameProfile? Profile, IReadOnlyList<ProfileMessage> Errors, IReadOnlyList<ProfileMessage> Warnings);

/// <summary>Turns the text of one profile file into a checked profile, following PRD section 4.</summary>
public static class ProfileParser
{
    private const int SchemaVersion = 1;
    private const int MaxMatches = 16;
    private const int MaxPatchOffset = 4096;
    private const int MaxPatchLength = 64;
    private const int DisplacementSize = sizeof(int);

    private static readonly JsonDocumentOptions Options = new()
    {
        AllowDuplicateProperties = false,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly Dictionary<string, GameValueType> ValueTypes = new()
    {
        ["byte"] = GameValueType.Byte,
        ["int32"] = GameValueType.Int32,
        ["int64"] = GameValueType.Int64,
        ["float"] = GameValueType.Float,
        ["double"] = GameValueType.Double,
    };

    private static readonly Dictionary<string, ValueMode> Modes = new()
    {
        ["set"] = ValueMode.Set,
        ["freeze"] = ValueMode.Freeze,
    };

    public static ParsedProfile Parse(string fileName, string json)
    {
        var errors = new List<ProfileMessage>();
        var warnings = new List<ProfileMessage>();
        GameProfile? profile = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, Options);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                profile = ReadProfile(fileName, document.RootElement, errors, warnings);
            }
            else
            {
                errors.Add(new ProfileMessage(fileName, "", "The file must contain one object in curly brackets."));
            }
        }
        catch (JsonException error)
        {
            string line = error.LineNumber is { } number ? $"Line {number + 1}: " : "";
            errors.Add(new ProfileMessage(fileName, "", $"{line}{error.Message}"));
        }
        catch (InvalidOperationException error)
        {
            errors.Add(new ProfileMessage(fileName, "", error.Message)); // Text with an invalid \u escape.
        }

        return new ParsedProfile(errors.Count == 0 ? profile : null, errors, warnings);
    }

    private static GameProfile? ReadProfile(
        string fileName, JsonElement root, List<ProfileMessage> errors, List<ProfileMessage> warnings)
    {
        var fields = new FieldReader(fileName, "", root, errors);
        fields.ReadInteger("schema_version", SchemaVersion, SchemaVersion);
        string? gameId = ReadGameId(fields, fileName);
        string? title = fields.ReadText("title");
        string? steamAppId = fields.ReadText("steam_app_id");
        if (steamAppId?.All(char.IsAsciiDigit) == false)
        {
            fields.AddError("steam_app_id", "This must contain digits only.");
        }

        string? gameVersion = fields.ReadText("game_version", required: false);
        if (fields.ReadText("architecture") is { } architecture && architecture != "x64")
        {
            fields.AddError("architecture", "Only \"x64\" games are supported.");
        }

        string? processName = ReadFileName(fields, "process_name");
        string? defaultModule = ReadFileName(fields, "default_module");
        List<Cheat> cheats = ReadCheats(fields, fileName, defaultModule ?? "", errors, warnings);
        fields.RejectUnknownFields();

        return gameId is null || title is null || steamAppId is null || processName is null || defaultModule is null
            ? null
            : new GameProfile(gameId, title, steamAppId, gameVersion, processName, defaultModule, cheats);
    }

    private static string? ReadGameId(FieldReader fields, string fileName)
    {
        string? gameId = fields.ReadText("game_id");
        if (gameId is null)
        {
            return null;
        }

        if (!gameId.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
        {
            fields.AddError("game_id", "Only a-z, 0-9 and _ are allowed.");
        }
        else if (!gameId.Equals(Path.GetFileNameWithoutExtension(fileName), StringComparison.OrdinalIgnoreCase))
        {
            fields.AddError("game_id", $"This must match the file name, so the file should be \"{gameId}.json\".");
        }

        return gameId;
    }

    /// <summary>A path would never match, because Windows reports only the names of processes and modules.</summary>
    private static string? ReadFileName(FieldReader fields, string field, bool required = true)
    {
        string? name = fields.ReadText(field, required);
        if (name?.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            fields.AddError(field, "This must be a file name without a folder.");
        }

        return name;
    }

    private static List<Cheat> ReadCheats(
        FieldReader fields, string fileName, string defaultModule, List<ProfileMessage> errors,
        List<ProfileMessage> warnings)
    {
        var cheats = new List<Cheat>();
        var ids = new HashSet<string>();
        var hotkeys = new Dictionary<Hotkey, string>();
        IReadOnlyList<JsonElement> elements = fields.ReadArray("cheats") ?? [];
        for (int i = 0; i < elements.Count; i++)
        {
            if (elements[i].ValueKind != JsonValueKind.Object)
            {
                fields.AddError($"cheats[{i}]", "This must be an object in curly brackets.");
                continue;
            }

            var cheatFields = new FieldReader(fileName, $"cheats[{i}]", elements[i], errors);
            string? id = cheatFields.ReadText("id");
            if (id is not null && !ids.Add(id))
            {
                cheatFields.AddError("id", $"Another cheat already has the id \"{id}\".");
            }

            Hotkey? hotkey = ReadHotkey(cheatFields);
            if (hotkey is { } numPad && Hotkey.TryCreate(numPad.Modifiers, numPad.VirtualKey, out _) == HotkeyProblem.ShiftWithNumPad)
            {
                // With NumLock on, Windows turns Shift+NumPad1 into End, so the hotkey would never arrive.
                warnings.Add(cheatFields.Message("hotkey", $"{numPad} cannot work in Windows. Use Ctrl or Alt, or an F key."));
                hotkey = null;
            }

            if (hotkey is { } key && !hotkeys.TryAdd(key, id ?? ""))
            {
                warnings.Add(cheatFields.Message("hotkey", $"{key} is already used by \"{hotkeys[key]}\"."));
            }

            if (ReadCheat(cheatFields, id ?? "", hotkey, defaultModule) is { } cheat)
            {
                cheats.Add(cheat);
            }
        }

        return cheats;
    }

    private static Hotkey? ReadHotkey(FieldReader fields)
    {
        if (fields.ReadText("hotkey", required: false) is not { } text)
        {
            return null;
        }

        if (Hotkey.TryParse(text, out Hotkey hotkey))
        {
            return hotkey;
        }

        fields.AddError("hotkey", "Use F1-F11 or NumPad0-NumPad9, optionally with Ctrl+, Alt+ or Shift+ in front.");
        return null;
    }

    /// <summary>Returns null after an error.</summary>
    private static Cheat? ReadCheat(FieldReader fields, string id, Hotkey? hotkey, string defaultModule)
    {
        string name = fields.ReadText("name") ?? "";
        string module = ReadFileName(fields, "module", required: false) ?? defaultModule;
        Cheat? cheat;
        switch (fields.ReadText("type"))
        {
            case "aob_patch":
                cheat = ReadPatch(fields, id, name, hotkey, module);
                break;
            case "pointer_write":
                cheat = ReadPointer(fields, id, name, hotkey, module);
                break;
            case "aob_pointer":
                cheat = ReadAobPointer(fields, id, name, hotkey, module);
                break;
            case null:
                return null;
            default:
                // Which fields belong here is unknown, so looking for misspelled ones would only add noise.
                fields.AddError("type", "This must be \"aob_patch\", \"pointer_write\" or \"aob_pointer\".");
                return null;
        }

        fields.RejectUnknownFields();
        return cheat;
    }

    private static PatchCheat? ReadPatch(FieldReader fields, string id, string name, Hotkey? hotkey, string module)
    {
        AobPattern? pattern = ReadPattern(fields);
        int? matches = fields.ReadInteger("expected_matches", 1, MaxMatches, fallback: 1);
        int? offset = fields.ReadInteger("patch_offset", -MaxPatchOffset, MaxPatchOffset);
        byte[]? expected = ReadBytes(fields, "expected_bytes");
        byte[]? replacement = ReadBytes(fields, "patch_bytes");
        if (expected is not null && replacement is not null && expected.Length != replacement.Length)
        {
            fields.AddError(
                "patch_bytes", $"This has {replacement.Length} bytes, but expected_bytes has {expected.Length}.");
        }

        return pattern is null || matches is null || offset is null || expected is null || replacement is null
            ? null
            : new PatchCheat(id, name, hotkey, new PatchDefinition(
                id, module, pattern, matches.Value, offset.Value, expected, replacement));
    }

    private static PointerCheat? ReadPointer(FieldReader fields, string id, string name, Hotkey? hotkey, string module)
    {
        ValueMode? mode = ReadChoice(fields, "mode", Modes);
        ValueRange? range = ReadRange(fields);
        long? baseOffset = null;
        if (fields.ReadText("base_offset") is { } text)
        {
            baseOffset = ParseOffset(text);
            if (baseOffset is null or < 0)
            {
                fields.AddError("base_offset", "This must be a hexadecimal number such as \"0x1A2B\".");
            }
        }

        IReadOnlyList<long>? offsets = ReadOffsets(fields);
        return mode is null || range is null || baseOffset is null || offsets is null
            ? null
            : new PointerCheat(id, name, hotkey, mode.Value, range, new PointerPath(module, baseOffset.Value, offsets));
    }

    private static AobPointerCheat? ReadAobPointer(
        FieldReader fields, string id, string name, Hotkey? hotkey, string module)
    {
        ValueMode? mode = ReadChoice(fields, "mode", Modes);
        ValueRange? range = ReadRange(fields);
        AobPattern? pattern = ReadPattern(fields);
        fields.ReadInteger("expected_matches", 1, 1, fallback: 1);
        int? displacement = fields.ReadInteger("displacement_offset", 0, int.MaxValue - DisplacementSize);
        int? end = fields.ReadInteger("instruction_end", DisplacementSize, int.MaxValue);
        if (end > pattern?.Length)
        {
            fields.AddError("instruction_end", $"The pattern has only {pattern.Length} bytes.");
        }
        else if (displacement + DisplacementSize > end)
        {
            fields.AddError("displacement_offset", "The 4 bytes of the displacement must end before instruction_end.");
        }

        IReadOnlyList<long>? offsets = ReadOffsets(fields);
        return mode is null || range is null || pattern is null || displacement is null || end is null || offsets is null
            ? null
            : new AobPointerCheat(id, name, hotkey, mode.Value, range, new AobPointerDefinition(
                module, pattern, displacement.Value, end.Value, offsets));
    }

    private static AobPattern? ReadPattern(FieldReader fields)
    {
        if (fields.ReadText("pattern") is not { } text)
        {
            return null;
        }

        try
        {
            return AobPattern.Parse(text);
        }
        catch (FormatException error)
        {
            fields.AddError("pattern", error.Message);
            return null;
        }
    }

    private static byte[]? ReadBytes(FieldReader fields, string field)
    {
        if (fields.ReadText(field) is not { } text)
        {
            return null;
        }

        string[] tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > MaxPatchLength || !tokens.All(t => t.Length == 2 && t.All(char.IsAsciiHexDigit)))
        {
            fields.AddError(field, $"This must be 1 to {MaxPatchLength} bytes such as \"90 90\", without wildcards.");
            return null;
        }

        return Convert.FromHexString(string.Concat(tokens));
    }

    private static T? ReadChoice<T>(FieldReader fields, string field, Dictionary<string, T> choices)
        where T : struct
    {
        if (fields.ReadText(field) is not { } text)
        {
            return null;
        }

        if (choices.TryGetValue(text, out T value))
        {
            return value;
        }

        fields.AddError(field, $"This must be one of: {string.Join(", ", choices.Keys)}.");
        return null;
    }

    private static List<long>? ReadOffsets(FieldReader fields)
    {
        if (fields.ReadArray("offsets") is not { } elements)
        {
            return null;
        }

        var offsets = new List<long>();
        for (int i = 0; i < elements.Count; i++)
        {
            if (elements[i].ValueKind == JsonValueKind.String && ParseOffset(elements[i].GetString()!) is { } offset)
            {
                offsets.Add(offset);
            }
            else
            {
                fields.AddError($"offsets[{i}]", "This must be a hexadecimal number such as \"0x10\" or \"-0x10\".");
            }
        }

        return offsets;
    }

    private static long? ParseOffset(string text)
    {
        bool negative = text.StartsWith('-');
        string digits = negative ? text[1..] : text;
        return digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
               ulong.TryParse(digits.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong value) &&
               value <= long.MaxValue
            ? negative ? -(long)value : (long)value
            : null;
    }

    private static ValueRange? ReadRange(FieldReader fields)
    {
        GameValueType? type = ReadChoice(fields, "value_type", ValueTypes);
        GameValue? defaultValue = ReadValue(fields, "default_value", type, required: true);
        GameValue? minimum = ReadValue(fields, "min", type, required: false);
        GameValue? maximum = ReadValue(fields, "max", type, required: false);
        GameValue? step = ReadValue(fields, "step", type, required: false);
        if (type is null)
        {
            return null;
        }

        (GameValue lowest, GameValue highest) = GameValue.LimitsOf(type.Value);
        GameValue zero = GameValue.FromBytes(type.Value, new byte[sizeof(long)]);
        var range = new ValueRange(defaultValue ?? zero, minimum ?? lowest, maximum ?? highest, step);
        if (range.Minimum.CompareTo(range.Maximum) > 0)
        {
            fields.AddError("min", "This must not be greater than max.");
        }
        else if (defaultValue is not null && !range.Contains(range.Default))
        {
            fields.AddError("default_value", $"This must be from {range.Minimum} to {range.Maximum}.");
        }

        if (step?.CompareTo(zero) <= 0)
        {
            fields.AddError("step", "This must be greater than 0.");
        }

        return range;
    }

    /// <summary>Uses the number exactly as written in the file, so large int64 values stay exact.</summary>
    private static GameValue? ReadValue(FieldReader fields, string field, GameValueType? type, bool required)
    {
        if (fields.Read(field, required) is not { } element || type is null)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Number &&
            GameValue.TryParse(type.Value, element.GetRawText(), out GameValue value))
        {
            return value;
        }

        fields.AddError(field, $"This must be a number that fits into {type.Value.ToString().ToLowerInvariant()}.");
        return null;
    }
}
