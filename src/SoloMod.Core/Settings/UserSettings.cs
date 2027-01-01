using System.Text.Json;
using System.Text.Json.Serialization;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;

namespace SoloMod.Core.Settings;

/// <summary>What the user chose for a cheat, or what the profile says if they did not. Can be used from any thread.</summary>
public interface ICheatChoices
{
    /// <summary>Raised with the game ID on the thread that made the change.</summary>
    event Action<string>? HotkeysChanged;

    Hotkey? HotkeyOf(GameProfile profile, Cheat cheat);

    /// <summary>Always inside the range of the profile.</summary>
    GameValue ValueOf(GameProfile profile, ValueCheat cheat);
}

/// <summary>Keeps the user's own hotkeys and values in a file of its own, so that a new profile does not lose them.</summary>
public sealed class UserSettings : ICheatChoices
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _filePath;
    private readonly ActivityLog _log;
    private readonly Lock _lock = new();

    /// <summary>By game ID and cheat ID.</summary>
    private Dictionary<string, Dictionary<string, Choice>> _games;

    /// <summary>There is a file, but it could not be read. Writing now would lose what is in it.</summary>
    private bool _isUnread;

    /// <summary>A damaged file is renamed to "*.corrupt".</summary>
    public UserSettings(string filePath, ActivityLog log)
    {
        _filePath = filePath;
        _log = log;
        _games = Load();
    }

    public event Action<string>? HotkeysChanged;

    public Hotkey? HotkeyOf(GameProfile profile, Cheat cheat) => Find(profile, cheat.Id)?.Hotkey switch
    {
        null => cheat.Hotkey,
        "" => null,
        var text => Hotkey.TryParse(text, out Hotkey hotkey) &&
                    Hotkey.TryCreate(hotkey.Modifiers, hotkey.VirtualKey, out _) == HotkeyProblem.None
            ? hotkey
            : cheat.Hotkey,
    };

    public GameValue ValueOf(GameProfile profile, ValueCheat cheat) =>
        Find(profile, cheat.Id)?.Value is { } text &&
        GameValue.TryParse(cheat.Range.Default.Type, text, out GameValue value) && cheat.Range.Contains(value)
            ? value
            : cheat.Range.Default;

    /// <param name="hotkey">Null means that the cheat shall have no hotkey, even if the profile has one.</param>
    /// <returns>Null, or the name of the cheat that uses the hotkey already. Nothing is changed then.</returns>
    public string? SetHotkey(GameProfile profile, string cheatId, Hotkey? hotkey)
    {
        ReadAgain();
        if (hotkey is not null &&
            profile.Cheats.FirstOrDefault(c => c.Id != cheatId && HotkeyOf(profile, c) == hotkey) is { } other)
        {
            return other.Name;
        }

        Change(profile, cheatId, c => c with { Hotkey = hotkey?.ToString() ?? "" });
        HotkeysChanged?.Invoke(profile.GameId);
        return null;
    }

    /// <summary>Goes back to the hotkey of the profile.</summary>
    public void ResetHotkey(GameProfile profile, string cheatId)
    {
        ReadAgain();
        Change(profile, cheatId, c => c with { Hotkey = null });
        HotkeysChanged?.Invoke(profile.GameId);
    }

    public void SetValue(GameProfile profile, string cheatId, GameValue value)
    {
        if (profile.Cheats.FirstOrDefault(c => c.Id == cheatId) is not ValueCheat cheat || !cheat.Range.Contains(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"{value} is not a value for \"{cheatId}\".");
        }

        ReadAgain();
        Change(profile, cheatId, c => c with { Value = value.ToString() });
    }

    private Choice? Find(GameProfile profile, string cheatId)
    {
        lock (_lock)
        {
            return _games.GetValueOrDefault(profile.GameId)?.GetValueOrDefault(cheatId);
        }
    }

    private void Change(GameProfile profile, string cheatId, Func<Choice, Choice> change)
    {
        lock (_lock)
        {
            if (!_games.TryGetValue(profile.GameId, out Dictionary<string, Choice>? cheats))
            {
                _games.Add(profile.GameId, cheats = []);
            }

            cheats[cheatId] = change(cheats.GetValueOrDefault(cheatId) ?? new Choice(null, null));
            if (_isUnread)
            {
                return; // ReadAgain has just warned about it.
            }

            try
            {
                AtomicFile.Write(_filePath, stream => JsonSerializer.Serialize(stream, _games, Options));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _log.Write(LogLevel.Warning, $"Your settings only last until you close SoloMod, because they cannot be saved: {error.Message}");
            }
        }
    }

    /// <summary>If the file could not be read before, another program may have been using it. What was chosen since then wins.</summary>
    private void ReadAgain()
    {
        string[] games;
        lock (_lock)
        {
            if (!_isUnread)
            {
                return;
            }

            Dictionary<string, Dictionary<string, Choice>> chosen = _games;
            _isUnread = false;
            _games = Load();
            foreach ((string gameId, Dictionary<string, Choice> cheats) in chosen)
            {
                if (!_games.TryAdd(gameId, cheats))
                {
                    foreach ((string cheatId, Choice choice) in cheats)
                    {
                        Choice? old = _games[gameId].GetValueOrDefault(cheatId);
                        _games[gameId][cheatId] = new Choice(choice.Hotkey ?? old?.Hotkey, choice.Value ?? old?.Value);
                    }
                }
            }

            games = _isUnread ? [] : [.. _games.Keys];
        }

        foreach (string gameId in games)
        {
            HotkeysChanged?.Invoke(gameId);
        }
    }

    private Dictionary<string, Dictionary<string, Choice>> Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return [];
            }

            if (Parse(File.ReadAllBytes(_filePath)) is { } games)
            {
                return games;
            }

            File.Move(_filePath, _filePath + ".corrupt", overwrite: true);
            _log.Write(LogLevel.Warning, $"Your settings were damaged, so those of the profiles are used. The old file is {_filePath}.corrupt.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _isUnread = true;
            _log.Write(
                LogLevel.Warning,
                $"Your settings cannot be read, so those of the profiles are used and changes are not saved: {error.Message}");
        }

        return [];
    }

    /// <summary>Returns null when the file is damaged.</summary>
    private static Dictionary<string, Dictionary<string, Choice>>? Parse(byte[] json)
    {
        try
        {
            var games = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Choice>>>(json, Options);
            return games is null || games.Values.Any(cheats => cheats is null || cheats.Values.Any(c => c is null)) ? null : games;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <param name="Hotkey">Null when the user did not choose, and empty when they chose to have none.</param>
    private sealed record Choice(string? Hotkey, string? Value);
}
