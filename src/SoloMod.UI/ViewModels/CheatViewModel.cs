using System.Globalization;
using System.Numerics;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;

namespace SoloMod.UI.ViewModels;

/// <summary>What is known about a cheat at one moment.</summary>
/// <param name="Value">What the user chose, or the default of the profile. Null for a patch.</param>
internal sealed record CheatState(
    bool IsOn, FreezeState? Freeze, GameValue? Value, Hotkey? Hotkey, HotkeyStatus? HotkeyStatus);

/// <summary>One line in the list of cheats.</summary>
public sealed class CheatViewModel : ViewModel
{
    private const double MaxSliderSteps = 1000;

    private readonly Services _services;
    private readonly GameProfile _profile;
    private readonly Action _refresh;
    private readonly ValueCheat? _valueCheat;

    private CheatRunner? _runner;
    private GameValue _value;
    private bool _isOn;
    private bool _isBusy;
    private bool _isRemoved;
    private string _stateText = "";
    private string? _message;
    private string _valueText = "";
    private string? _valueError;
    private double _sliderValue;

    internal CheatViewModel(Services services, GameProfile profile, Cheat cheat, CheatState state, Action refresh)
    {
        _services = services;
        _profile = profile;
        _refresh = refresh;
        _valueCheat = cheat as ValueCheat;
        Id = cheat.Id;
        Name = cheat.Name;
        IsSwitch = _valueCheat?.Mode != ValueMode.Set;
        if (_valueCheat is { Range: var range })
        {
            Minimum = ToDouble(range.Minimum);
            Maximum = ToDouble(range.Maximum);
            Step = range.Step is { } step ? ToDouble(step) : 0;
            HasSlider = Step > 0 && (Maximum - Minimum) / Step <= MaxSliderSteps;
            RangeText = $"{range.Minimum} ถึง {range.Maximum}";
            _value = state.Value ?? range.Default;
            _valueText = _value.ToString();
            _sliderValue = ToDouble(_value);
        }

        Hotkey = new HotkeyViewModel(services, profile, cheat.Id, refresh);
        SetCommand = new Command(SetOnce, isEnabled: false);
    }

    public string Id { get; }

    public string Name { get; }

    /// <summary>False for a value that is written once.</summary>
    public bool IsSwitch { get; }

    public bool IsSetOnce => !IsSwitch;

    public bool HasValue => _valueCheat is not null;

    public bool HasSlider { get; }

    public double Minimum { get; }

    public double Maximum { get; }

    public double Step { get; }

    public string RangeText { get; } = "";

    public HotkeyViewModel Hotkey { get; }

    /// <summary>Writes the value once.</summary>
    public Command SetCommand { get; }

    /// <summary>What is really the case in the game. Setting it only asks for a change, which can fail.</summary>
    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (value != _isOn)
            {
                Switch(value);
                Raise(nameof(IsOn)); // Moves the switch back until it has happened.
            }
        }
    }

    /// <summary>The game is attached and nothing else is being done with this cheat.</summary>
    public bool CanUse => _runner is not null && !_isBusy && !_isRemoved;

    /// <summary>Whether a freeze really works.</summary>
    public string StateText
    {
        get => _stateText;
        private set => Set(ref _stateText, value);
    }

    /// <summary>The result of the last thing that the user did here, if there is something to say.</summary>
    public string? Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    /// <summary>What is in the text box. It is used after <see cref="CommitValue"/>, and only if it is valid.</summary>
    public string ValueText
    {
        get => _valueText;
        set
        {
            if (_valueCheat is null || !Set(ref _valueText, value))
            {
                return;
            }

            ValueError = Check(_valueCheat.Range, value, out GameValue parsed);
            if (ValueError is null)
            {
                Set(ref _sliderValue, ToDouble(parsed), nameof(SliderValue));
            }
        }
    }

    public string? ValueError
    {
        get => _valueError;
        private set => Set(ref _valueError, value);
    }

    /// <summary>The last valid value.</summary>
    public double SliderValue
    {
        get => _sliderValue;
        set
        {
            if (_valueCheat is { Range.Default.Type: var type } && value != _sliderValue)
            {
                // The slider adds up steps, which gives numbers like 0.30000000000000004.
                ValueText = type is GameValueType.Float or GameValueType.Double
                    ? Math.Round(value, 6).ToString("0.######", CultureInfo.InvariantCulture)
                    : Math.Round(value).ToString("0", CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>
    /// The user is done with the text or the slider. A valid value is remembered, and used at once if the freeze is on.
    /// Otherwise the last valid one stays in use.
    /// </summary>
    public void CommitValue()
    {
        if (_isRemoved || _valueCheat is null || Check(_valueCheat.Range, ValueText, out GameValue value) is not null)
        {
            return;
        }

        ValueText = value.ToString();
        if (value == _value)
        {
            return;
        }

        _value = value;
        _services.Save(
            () =>
            {
                _services.Host.Settings.SetValue(_profile, Id, value);
                return true;
            },
            _ => { });
        if (IsSwitch && IsOn)
        {
            Switch(true);
        }
    }

    internal void Update(CheatRunner? runner, CheatState state)
    {
        if (runner != _runner)
        {
            _runner = runner;
            Message = null;
            ShowWhetherUsable();
        }

        if (!_isBusy)
        {
            ShowIsOn(state.IsOn); // While busy this may be from before the change.
        }

        StateText = state switch
        {
            { IsOn: false } => "",
            { Freeze: FreezeState.Active } => "ทำงานอยู่",
            { Freeze: FreezeState.NotReady } => "รอค่า",
            { Freeze: FreezeState.Paused } => "หยุดชั่วคราว",
            _ => "",
        };
        Hotkey.Update(state.Hotkey, state.HotkeyStatus);
    }

    /// <summary>A hotkey was used for this cheat.</summary>
    internal void ShowTriggered(TriggerResult result) =>
        Message = result == TriggerResult.Failed ? "กดปุ่มแล้วแต่ไม่สำเร็จ ดูสาเหตุใน Log" : null;

    /// <summary>The profile was replaced, so whatever the user does here now is too late.</summary>
    internal void Remove()
    {
        _isRemoved = true;
        Hotkey.Remove();
        ShowWhetherUsable();
    }

    /// <summary>Returns what is wrong with the text, or null.</summary>
    private static string? Check(ValueRange range, string text, out GameValue value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return "กรอกตัวเลข";
        }

        GameValueType type = range.Default.Type;
        bool isNumber = GameValue.TryParse(type, text, out value);
        if (isNumber && range.Contains(value))
        {
            return null;
        }

        CultureInfo culture = CultureInfo.InvariantCulture;
        bool isFraction = type is GameValueType.Float or GameValueType.Double;
        bool isTooLarge = isFraction
            ? double.TryParse(text, NumberStyles.Float, culture, out double number) && !double.IsNaN(number)
            : BigInteger.TryParse(text, NumberStyles.Integer, culture, out _);
        return isNumber || isTooLarge ? $"ต้องอยู่ในช่วง {range.Minimum} ถึง {range.Maximum}"
            : isFraction ? "ต้องเป็นตัวเลข และใช้จุดเป็นทศนิยม เช่น 12.5"
            : "ต้องเป็นจำนวนเต็ม เช่น 100";
    }

    private static double ToDouble(GameValue value) => double.Parse(value.ToString(), CultureInfo.InvariantCulture);

    private void Switch(bool on)
    {
        if (!CanUse || !IsSwitch)
        {
            return;
        }

        CheatRunner runner = _runner!;
        GameValue value = _value;
        Work(
            runner,
            async () =>
            {
                if (on)
                {
                    await runner.EnableAsync(Id, HasValue ? value : null, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    runner.Disable(Id);
                }

                return runner.ActiveCheats.Contains(Id);
            },
            (isOn, error) =>
            {
                ShowIsOn(error is null ? isOn : IsOn);
                Message = error is null && isOn == on ? null
                    : on ? "เปิดไม่สำเร็จ ดูสาเหตุใน Log"
                    : "ปิดไม่สำเร็จ โค้ดที่แก้ยังอยู่ในเกม ลองอีกครั้ง";
                if (on && isOn && HasValue && value != _value)
                {
                    Switch(true); // The user chose another value in the meantime.
                }
            });
    }

    private void SetOnce()
    {
        CommitValue();
        if (!CanUse || !IsSetOnce || ValueError is not null)
        {
            return;
        }

        CheatRunner runner = _runner!;
        GameValue value = _value;
        Work(
            runner,
            () => runner.SetAsync(Id, value, CancellationToken.None),
            (status, error) => Message =
                error is not null ? "ตั้งค่าไม่สำเร็จ ดูสาเหตุใน Log"
                : status == PointerStatus.Ok ? $"ตั้งเป็น {value} แล้ว"
                : "ค่านี้ยังไม่พร้อม ลองใหม่เมื่ออยู่ในฉากที่เล่นได้");
    }

    private void Work<T>(CheatRunner runner, Func<Task<T>> work, Action<T?, Exception?> done)
    {
        _isBusy = true;
        Message = null;
        ShowWhetherUsable();
        _services.Run(work, (result, error) =>
        {
            _isBusy = false;
            if (runner == _runner)
            {
                done(result, error); // Otherwise the game was closed in the meantime.
            }

            ShowWhetherUsable();
            _refresh();
        });
    }

    private void ShowIsOn(bool isOn) => Set(ref _isOn, isOn, nameof(IsOn));

    private void ShowWhetherUsable()
    {
        SetCommand.IsEnabled = CanUse;
        Raise(nameof(CanUse));
    }
}
