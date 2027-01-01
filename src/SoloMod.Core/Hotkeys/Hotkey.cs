using System.Globalization;

namespace SoloMod.Core.Hotkeys;

/// <summary>The values are those of MOD_ALT, MOD_CONTROL and MOD_SHIFT in Windows.</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
}

public enum HotkeyProblem
{
    None,
    UnsupportedKey,

    /// <summary>Windows turns it into another key while NumLock is on, so it would never arrive.</summary>
    ShiftWithNumPad,
}

/// <summary>A key such as "F1" or "Ctrl+NumPad1". F12 is left out because Windows reserves it for debuggers.</summary>
public readonly record struct Hotkey(HotkeyModifiers Modifiers, int VirtualKey)
{
    private const int FirstFunctionKey = 0x70;
    private const int FirstNumPadKey = 0x60;

    private static readonly (string Name, HotkeyModifiers Modifier)[] ModifierNames =
        [("Ctrl", HotkeyModifiers.Control), ("Alt", HotkeyModifiers.Alt), ("Shift", HotkeyModifiers.Shift)];

    private static readonly (string Name, int VirtualKey)[] KeyNames =
    [
        .. Enumerable.Range(1, 11).Select(i => ($"F{i}", FirstFunctionKey + i - 1)),
        .. Enumerable.Range(0, 10).Select(i => ($"NumPad{i}", FirstNumPadKey + i)),
    ];

    public bool IsNumPad => VirtualKey is >= FirstNumPadKey and < FirstNumPadKey + 10;

    /// <summary>Checks that a hotkey can really work. <see cref="TryParse"/> only checks that it can be written down.</summary>
    public static HotkeyProblem TryCreate(HotkeyModifiers modifiers, int virtualKey, out Hotkey hotkey)
    {
        var candidate = new Hotkey(modifiers, virtualKey);
        HotkeyProblem problem =
            Array.TrueForAll(KeyNames, k => k.VirtualKey != virtualKey) ? HotkeyProblem.UnsupportedKey
            : candidate.IsNumPad && modifiers.HasFlag(HotkeyModifiers.Shift) ? HotkeyProblem.ShiftWithNumPad
            : HotkeyProblem.None;
        hotkey = problem == HotkeyProblem.None ? candidate : default;
        return problem;
    }

    /// <summary>Reads any number of modifiers followed by one key, separated by "+".</summary>
    public static bool TryParse(string text, out Hotkey hotkey)
    {
        hotkey = default;
        string[] parts = text.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = HotkeyModifiers.None;
        foreach (string part in parts[..^1])
        {
            HotkeyModifiers modifier = ModifierNames.FirstOrDefault(m => IsSame(m.Name, part)).Modifier;
            if (modifier == HotkeyModifiers.None || modifiers.HasFlag(modifier))
            {
                return false;
            }

            modifiers |= modifier;
        }

        int key = KeyNames.FirstOrDefault(k => IsSame(k.Name, parts[^1])).VirtualKey;
        hotkey = new Hotkey(modifiers, key);
        return key != 0;
    }

    /// <summary>Returns the form that <see cref="TryParse"/> reads.</summary>
    public override string ToString()
    {
        HotkeyModifiers modifiers = Modifiers;
        int key = VirtualKey;
        string keyName = KeyNames.FirstOrDefault(k => k.VirtualKey == key).Name ??
                         string.Create(CultureInfo.InvariantCulture, $"0x{key:X2}");
        return string.Join('+', ModifierNames.Where(m => modifiers.HasFlag(m.Modifier)).Select(m => m.Name).Append(keyName));
    }

    private static bool IsSame(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
