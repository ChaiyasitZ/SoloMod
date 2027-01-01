using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Sessions;

namespace SoloMod.Core.Profiles;

/// <summary>A checked game profile (PRD section 4). Only <see cref="ProfileParser"/> creates these from files.</summary>
public sealed record GameProfile(
    string GameId, string Title, string SteamAppId, string? GameVersion, string ProcessName, string DefaultModule,
    IReadOnlyList<Cheat> Cheats);

public abstract record Cheat(string Id, string Name, Hotkey? Hotkey);

/// <summary>Replaces code while it is on.</summary>
public sealed record PatchCheat(string Id, string Name, Hotkey? Hotkey, PatchDefinition Patch) : Cheat(Id, Name, Hotkey);

public enum ValueMode
{
    /// <summary>Written once, when the user asks for it.</summary>
    Set,

    /// <summary>Written again and again while it is on.</summary>
    Freeze,
}

/// <summary>All values have the same type.</summary>
public sealed record ValueRange(GameValue Default, GameValue Minimum, GameValue Maximum, GameValue? Step)
{
    /// <summary>A value of another type is never inside the range.</summary>
    public bool Contains(GameValue value) =>
        value.Type == Minimum.Type && value.CompareTo(Minimum) >= 0 && value.CompareTo(Maximum) <= 0;
}

public abstract record ValueCheat(string Id, string Name, Hotkey? Hotkey, ValueMode Mode, ValueRange Range)
    : Cheat(Id, Name, Hotkey);

public sealed record PointerCheat(
    string Id, string Name, Hotkey? Hotkey, ValueMode Mode, ValueRange Range, PointerPath Path)
    : ValueCheat(Id, Name, Hotkey, Mode, Range);

public sealed record AobPointerCheat(
    string Id, string Name, Hotkey? Hotkey, ValueMode Mode, ValueRange Range, AobPointerDefinition Pointer)
    : ValueCheat(Id, Name, Hotkey, Mode, Range);

/// <summary>Finds a pointer through an instruction that refers to it relative to its own position.</summary>
/// <param name="DisplacementOffset">Where the 32-bit displacement starts, counted from the start of the match.</param>
/// <param name="InstructionEnd">Where the instruction ends. The displacement counts from there.</param>
/// <param name="Offsets">Followed from the pointer, as in <see cref="PointerPath"/>.</param>
public sealed record AobPointerDefinition(
    string ModuleName, AobPattern Pattern, int DisplacementOffset, int InstructionEnd, IReadOnlyList<long> Offsets);
