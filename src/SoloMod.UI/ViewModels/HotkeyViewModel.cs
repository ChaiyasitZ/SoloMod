using SoloMod.Core.Hotkeys;
using SoloMod.Core.Profiles;

namespace SoloMod.UI.ViewModels;

/// <summary>The hotkey of one cheat, and choosing another one.</summary>
public sealed class HotkeyViewModel : ViewModel
{
    private const int Tab = 0x09;
    private const int Escape = 0x1B;
    private const int Delete = 0x2E;

    /// <summary>Shift, Ctrl, Alt and the Windows keys.</summary>
    private static readonly int[] ModifierKeys = [0x10, 0x11, 0x12, 0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5];

    private readonly Services _services;
    private readonly GameProfile _profile;
    private readonly string _cheatId;
    private readonly Action _refresh;
    private Hotkey? _hotkey;
    private HotkeyStatus? _status;
    private string? _refusal;
    private string _text = "";
    private string? _warning;
    private bool _isListening;
    private bool _isRemoved;

    internal HotkeyViewModel(Services services, GameProfile profile, string cheatId, Action refresh)
    {
        _services = services;
        _profile = profile;
        _cheatId = cheatId;
        _refresh = refresh;
        ListenCommand = new Command(() => Listen(!IsListening));
        ResetCommand = new Command(() => Save(() =>
        {
            services.Host.Settings.ResetHotkey(profile, cheatId);
            return null;
        }));
    }

    public string Text
    {
        get => _text;
        private set => Set(ref _text, value);
    }

    /// <summary>Why the hotkey does not work, or why the last key was not accepted.</summary>
    public string? Warning
    {
        get => _warning;
        private set => Set(ref _warning, value);
    }

    /// <summary>The next key that the window gets is the new hotkey.</summary>
    public bool IsListening
    {
        get => _isListening;
        private set => Set(ref _isListening, value);
    }

    /// <summary>Starts listening, or stops it without a change.</summary>
    public Command ListenCommand { get; }

    /// <summary>Goes back to the hotkey of the profile.</summary>
    public Command ResetCommand { get; }

    /// <summary>Takes a key that was pressed in the window.</summary>
    /// <returns>True when the key must not do anything else.</returns>
    public bool HandleKey(HotkeyModifiers modifiers, int virtualKey)
    {
        if (!IsListening)
        {
            return false;
        }

        if (ModifierKeys.Contains(virtualKey))
        {
            return true;
        }

        switch (virtualKey)
        {
            case Tab:
                Listen(false);
                return false;
            case Escape:
                Listen(false);
                return true;
            case Delete:
                Save(() => _services.Host.Settings.SetHotkey(_profile, _cheatId, null));
                return true;
        }

        switch (Hotkey.TryCreate(modifiers, virtualKey, out Hotkey hotkey))
        {
            case HotkeyProblem.None:
                Save(() => _services.Host.Settings.SetHotkey(_profile, _cheatId, hotkey));
                break;
            case HotkeyProblem.ShiftWithNumPad:
                Refuse("Windows ไม่ส่ง Shift+NumPad ให้โปรแกรม ใช้ Ctrl หรือ Alt แทน");
                break;
            default:
                Refuse("ใช้ได้เฉพาะ F1 ถึง F11 และ NumPad0 ถึง NumPad9");
                break;
        }

        return true;
    }

    /// <summary>Stops listening, for example because the user clicked somewhere else.</summary>
    public void Cancel() => Listen(false);

    internal void Update(Hotkey? hotkey, HotkeyStatus? status)
    {
        _hotkey = hotkey;
        _status = status;
        Show();
    }

    /// <summary>The profile was replaced, so whatever the user does here now is too late.</summary>
    internal void Remove()
    {
        Listen(false);
        _isRemoved = true;
    }

    private void Listen(bool listen)
    {
        if (_isRemoved || listen == IsListening)
        {
            return;
        }

        IsListening = listen;
        _refusal = null;
        Show();
    }

    private void Save(Func<string?> save)
    {
        Listen(false);
        if (_isRemoved)
        {
            return;
        }

        _services.Save(save, usedBy =>
        {
            Refuse(usedBy is null ? null : $"\"{usedBy}\" ใช้ปุ่มนี้อยู่แล้ว");
            _refresh();
        });
    }

    private void Refuse(string? reason)
    {
        _refusal = reason;
        Show();
    }

    private void Show()
    {
        Text = IsListening ? "กดปุ่ม…" : _hotkey?.ToString() ?? "ไม่มีปุ่ม";
        Warning = _refusal ?? _status switch
        {
            HotkeyStatus.TakenByOtherProgram => "โปรแกรมอื่นใช้ปุ่มนี้อยู่",
            HotkeyStatus.Duplicate => "cheat อื่นในเกมนี้ใช้ปุ่มนี้แล้ว",
            HotkeyStatus.NumLockOff => "NumLock ปิดอยู่",
            HotkeyStatus.Failed => "Windows ไม่ให้ใช้ปุ่มนี้",
            _ => null,
        };
    }
}
