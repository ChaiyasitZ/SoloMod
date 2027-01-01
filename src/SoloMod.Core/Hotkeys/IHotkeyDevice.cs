namespace SoloMod.Core.Hotkeys;

public enum HotkeyRegistration
{
    Registered,
    TakenByOtherProgram,
    Failed,
}

/// <summary>
/// What Windows offers for hotkeys. It has one thread of its own. All events are raised on it, and
/// <see cref="Register"/> and <see cref="Unregister"/> may only be called on it.
/// </summary>
public interface IHotkeyDevice : IDisposable
{
    event Action? ForegroundChanged;

    event Action? NumLockChanged;

    /// <summary>Only for registered hotkeys. Other keys are never seen.</summary>
    event Action<Hotkey>? Pressed;

    /// <summary>The process of the window in front right now, or 0.</summary>
    int ForegroundProcessId { get; }

    bool IsNumLockOn { get; }

    HotkeyRegistration Register(Hotkey hotkey);

    void Unregister(Hotkey hotkey);

    /// <summary>
    /// Runs the action on the thread of the device. Can be called from any thread. Returns false after the device was
    /// disposed; an action that was accepted always runs.
    /// </summary>
    bool Post(Action action);
}

public enum CheatSound
{
    On,
    Off,
    Error,
}

public interface ICheatSounds
{
    /// <summary>Returns before the sound has ended and never throws.</summary>
    void Play(CheatSound sound);
}
