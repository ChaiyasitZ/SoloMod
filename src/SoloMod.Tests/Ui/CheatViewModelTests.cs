using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Tests.Fakes;
using SoloMod.UI.ViewModels;

namespace SoloMod.Tests.Ui;

[Trait("Category", "Unit")]
public sealed class CheatViewModelTests : IAsyncLifetime
{
    private const int Escape = 0x1B;
    private const int Delete = 0x2E;

    private readonly TestHost _test = new();

    private CheatViewModel Health => _test.Cheat("health");

    private CheatViewModel Gold => _test.Cheat("gold");

    private CheatViewModel Stamina => _test.Cheat("stamina");

    private double StaminaInGame => BitConverter.ToDouble(_test.Game.Memory.Peek(FakeGame.Base + 0x900, 8));

    private int GoldInGame => BitConverter.ToInt32(_test.Game.Memory.Peek(FakeGame.Base + 0x800, 4));

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _test.DisposeAsync();

    [Fact]
    public async Task Controls_FitTheKindOfCheat()
    {
        await _test.StartAsync();
        _test.WaitFor(() => _test.View.Cheats.Count == 3);

        Assert.Equal((true, false, false), (Health.IsSwitch, Health.HasValue, Health.HasSlider));
        Assert.Equal((false, true, false), (Gold.IsSwitch, Gold.HasValue, Gold.HasSlider)); // 100,000 steps
        Assert.Equal((true, true, true), (Stamina.IsSwitch, Stamina.HasValue, Stamina.HasSlider));
        Assert.Equal((0d, 10d, 0.1), (Stamina.Minimum, Stamina.Maximum, Stamina.Step));
        Assert.Equal(("5", "5"), (Gold.ValueText, Stamina.ValueText));
        Assert.All(_test.View.Cheats, c => Assert.False(c.CanUse));
    }

    [Fact]
    public async Task Switch_ShowsWhatReallyHappened()
    {
        await _test.StartAttachedAsync();

        Health.IsOn = true;
        Assert.False(Health.IsOn); // Not yet.
        _test.WaitFor(() => Health.IsOn && Health.CanUse);
        Assert.Equal(0x90, _test.Game.Memory.Peek(TestHost.Code, 1)[0]);

        Health.IsOn = false;
        _test.WaitFor(() => !Health.IsOn && Health.CanUse);
        Assert.Equal(1, _test.Game.Memory.Peek(TestHost.Code, 1)[0]);
        Assert.Null(Health.Message);
    }

    [Fact]
    public async Task Switch_Failed_GoesBackAndExplains()
    {
        await _test.StartAttachedAsync();
        _test.Game.Memory.BusyCode.Add(TestHost.Code);
        Health.IsOn = true;
        _test.WaitFor(() => Health.Message is not null);
        Assert.False(Health.IsOn);
        Assert.Contains("Log", Health.Message);

        _test.Game.Memory.BusyCode.Clear();
        Health.IsOn = true;
        _test.WaitFor(() => Health.IsOn && Health.CanUse);
        Assert.Null(Health.Message);

        _test.Game.Memory.BusyCode.Add(TestHost.Code);
        Health.IsOn = false;
        _test.WaitFor(() => Health.Message is not null);
        Assert.True(Health.IsOn);
    }

    [Fact]
    public async Task Switch_ThreeTimesDuringASearch_IsOneOrder()
    {
        await _test.StartAttachedAsync();
        await _test.SettleAsync(); // The early search for the hotkeys is over.
        using var go = new ManualResetEventSlim();
        _test.Game.Memory.BeforeWriteCode = go.Wait;

        for (int i = 0; i < 3; i++)
        {
            Health.IsOn = !Health.IsOn;
            Assert.False(Health.CanUse);
        }

        go.Set();
        _test.WaitFor(() => Health.CanUse);
        await _test.SettleAsync();
        Assert.True(Health.IsOn);
        Assert.Equal(1, _test.Game.Memory.CodeWriteCount);
    }

    [Fact]
    public async Task Hotkey_MovesTheSwitch()
    {
        await _test.StartAttachedAsync();
        _test.Device.BringToFront(TestHost.ProcessId);

        _test.Device.Press(TestHost.F1);
        _test.WaitFor(() => Health.IsOn);

        _test.Game.Memory.BusyCode.Add(TestHost.Code);
        _test.Device.Press(TestHost.F1);
        _test.WaitFor(() => Health.Message is not null);
        Assert.True(Health.IsOn);

        _test.Game.Memory.BusyCode.Clear();
        _test.Device.Press(TestHost.F1);
        _test.WaitFor(() => !Health.IsOn && Health.Message is null);
    }

    [Fact]
    public async Task Freeze_TellsWhetherItWorks()
    {
        await _test.StartAttachedAsync();
        Stamina.IsOn = true;
        _test.WaitFor(() => Stamina.StateText == "ทำงานอยู่");

        _test.Game.Memory.Gate = Core.Safety.GuardStatus.CheckFailed;
        _test.WaitFor(() => Stamina.StateText == "หยุดชั่วคราว");
        _test.Game.Memory.Gate = Core.Safety.GuardStatus.Allowed;
        _test.WaitFor(() => Stamina.StateText == "ทำงานอยู่");

        _test.Game.Memory.RemoveRegion(FakeGame.Base);
        _test.WaitFor(() => Stamina.StateText == "รอค่า");
        Assert.True(Stamina.IsOn);

        Stamina.IsOn = false;
        _test.WaitFor(() => Stamina.StateText == "" && !Stamina.IsOn);
    }

    [Theory]
    [InlineData("gold", "")]
    [InlineData("gold", "abc")]
    [InlineData("gold", "12,5")]
    [InlineData("gold", "12.5")]
    [InlineData("gold", "-1")]
    [InlineData("gold", "10000000")]
    [InlineData("gold", "99999999999999999999")]
    [InlineData("stamina", "")]
    [InlineData("stamina", "2,5")]
    [InlineData("stamina", "10.1")]
    [InlineData("stamina", "NaN")]
    [InlineData("stamina", "1e999")]
    public async Task InvalidValue_IsExplainedAndNeverUsed(string id, string text)
    {
        await _test.StartAttachedAsync();
        _test.Device.BringToFront(TestHost.ProcessId);
        CheatViewModel cheat = _test.Cheat(id);
        cheat.ValueText = "7";
        cheat.CommitValue();

        cheat.ValueText = text;
        cheat.CommitValue();
        cheat.SetCommand.Execute(null);

        Assert.NotNull(cheat.ValueError);
        Assert.Equal(text, cheat.ValueText);
        await _test.SettleAsync();
        Assert.Equal((0, 0d), (GoldInGame, StaminaInGame));

        _test.Device.Press(id == "gold" ? TestHost.NumPad1 : TestHost.F2);
        _test.WaitFor(() => id == "gold" ? GoldInGame == 7 : StaminaInGame == 7);

        cheat.ValueText = "8";
        Assert.Null(cheat.ValueError);
    }

    [Theory]
    [InlineData("gold", "10000000", "0 ถึง 9999999")]
    [InlineData("gold", "99999999999999999999", "0 ถึง 9999999")]
    [InlineData("gold", "12.5", "จำนวนเต็ม")]
    [InlineData("stamina", "2,5", "จุด")]
    [InlineData("stamina", "11", "0 ถึง 10")]
    [InlineData("stamina", " ", "กรอกตัวเลข")]
    public async Task InvalidValue_TellsHowToFixIt(string id, string text, string expected)
    {
        await _test.StartAsync();
        _test.WaitFor(() => _test.View.Cheats.Count == 3);

        _test.Cheat(id).ValueText = text;

        Assert.Contains(expected, _test.Cheat(id).ValueError);
    }

    [Fact]
    public async Task Set_WritesOnce()
    {
        await _test.StartAttachedAsync();
        Gold.ValueText = "123";

        Gold.SetCommand.Execute(null);

        _test.WaitFor(() => Gold.Message is not null && Gold.CanUse);
        Assert.Equal(123, GoldInGame);
        Assert.Equal("ตั้งเป็น 123 แล้ว", Gold.Message);
        _test.Game.Memory.RemoveRegion(FakeGame.Base);
        Gold.SetCommand.Execute(null);
        _test.WaitFor(() => Gold.Message?.Contains("ไม่พร้อม") == true);
    }

    [Fact]
    public async Task NewValue_OfAFreezeThatIsOn_IsUsedWhenItIsCommitted()
    {
        await _test.StartAttachedAsync();
        Stamina.IsOn = true;
        _test.WaitFor(() => StaminaInGame == 5 && Stamina.CanUse);

        Stamina.ValueText = "8";
        await _test.SettleAsync();
        Assert.Equal(5, StaminaInGame);
        Stamina.CommitValue();

        _test.WaitFor(() => StaminaInGame == 8 && Stamina.CanUse);
        Assert.True(Stamina.IsOn);
    }

    /// <summary>The second value arrives while the first one is still being switched on.</summary>
    [Fact]
    public async Task NewValue_WhileBusy_IsNotLost()
    {
        await _test.StartAttachedAsync();
        Stamina.IsOn = true;
        Stamina.ValueText = "9";
        Stamina.CommitValue();

        _test.WaitFor(() => StaminaInGame == 9);
    }

    [Fact]
    public async Task Slider_AndTextBelongTogether()
    {
        await _test.StartAsync();
        _test.WaitFor(() => _test.View.Cheats.Count == 3);

        Stamina.SliderValue = 0.30000000000000004;
        Assert.Equal("0.3", Stamina.ValueText);
        Stamina.ValueText = "7.5";
        Assert.Equal(7.5, Stamina.SliderValue);
        Stamina.ValueText = "nothing";
        Assert.Equal(7.5, Stamina.SliderValue);
    }

    [Fact]
    public async Task Value_IsRemembered()
    {
        await _test.StartAsync();
        _test.WaitFor(() => _test.View.Cheats.Count == 3);
        Gold.ValueText = " 0042 ";
        Gold.CommitValue();
        Assert.Equal("42", Gold.ValueText);

        _test.Main.ReloadCommand.Execute(null);
        CheatViewModel old = Gold;

        _test.WaitFor(() => Gold != old);
        Assert.Equal("42", Gold.ValueText);
    }

    [Fact]
    public async Task OwnHotkey_IsTheNextKey()
    {
        await _test.StartAttachedAsync();
        HotkeyViewModel hotkey = Health.Hotkey;
        Assert.Equal("F1", hotkey.Text);
        Assert.False(hotkey.HandleKey(HotkeyModifiers.None, TestHost.F3.VirtualKey)); // Not listening.

        hotkey.ListenCommand.Execute(null);
        Assert.True(hotkey.IsListening);
        Assert.True(hotkey.HandleKey(HotkeyModifiers.Control, 0xA2)); // Ctrl alone is only the beginning.
        Assert.True(hotkey.IsListening);
        Assert.True(hotkey.HandleKey(HotkeyModifiers.Control, TestHost.F3.VirtualKey));

        Assert.False(hotkey.IsListening);
        _test.WaitFor(() => hotkey.Text == "Ctrl+F3");
        Assert.Null(hotkey.Warning);

        hotkey.ListenCommand.Execute(null);
        Assert.True(hotkey.HandleKey(HotkeyModifiers.None, Delete));
        _test.WaitFor(() => hotkey.Text == "ไม่มีปุ่ม");

        hotkey.ResetCommand.Execute(null);
        _test.WaitFor(() => hotkey.Text == "F1");
    }

    [Fact]
    public async Task OwnHotkey_EscapeChangesNothing()
    {
        await _test.StartAttachedAsync();
        Health.Hotkey.ListenCommand.Execute(null);

        Assert.True(Health.Hotkey.HandleKey(HotkeyModifiers.None, Escape));

        Assert.False(Health.Hotkey.IsListening);
        await _test.SettleAsync();
        Assert.Equal("F1", Health.Hotkey.Text);
    }

    [Theory]
    [InlineData(HotkeyModifiers.None, 0x41, "F1")] // A
    [InlineData(HotkeyModifiers.Shift, 0x61, "Shift+NumPad")]
    public async Task OwnHotkey_ThatCannotWork_IsExplainedAndListensOn(HotkeyModifiers modifiers, int key, string expected)
    {
        await _test.StartAttachedAsync();
        Health.Hotkey.ListenCommand.Execute(null);

        Assert.True(Health.Hotkey.HandleKey(modifiers, key));

        Assert.Contains(expected, Health.Hotkey.Warning);
        Assert.True(Health.Hotkey.IsListening);
    }

    [Fact]
    public async Task OwnHotkey_OfAnotherCheat_IsRefused()
    {
        await _test.StartAttachedAsync();
        Health.Hotkey.ListenCommand.Execute(null);

        Health.Hotkey.HandleKey(HotkeyModifiers.None, TestHost.F2.VirtualKey);

        _test.WaitFor(() => Health.Hotkey.Warning is not null);
        Assert.Contains("Stamina", Health.Hotkey.Warning);
        Assert.Equal("F1", Health.Hotkey.Text);
    }

    [Fact]
    public async Task HotkeyProblems_AreExplained()
    {
        _test.Device.Taken.Add(TestHost.F1);
        await _test.StartAttachedAsync();
        _test.Device.BringToFront(TestHost.ProcessId);
        _test.Device.SetNumLock(false);

        _test.WaitFor(() => Health.Hotkey.Warning is not null && Gold.Hotkey.Warning is not null);

        Assert.Equal("โปรแกรมอื่นใช้ปุ่มนี้อยู่", Health.Hotkey.Warning);
        Assert.Equal("NumLock ปิดอยู่", Gold.Hotkey.Warning);
        Assert.Null(Stamina.Hotkey.Warning);
    }

    [Fact]
    public async Task Reload_WhileEditing_ChangesNoOtherCheat()
    {
        await _test.StartAttachedAsync();
        CheatViewModel old = Gold;
        old.ValueText = "77";
        old.Hotkey.ListenCommand.Execute(null);
        // The id now belongs to something else.
        _test.Save("game", cheats:
            """
            { "id": "gold", "name": "Level", "type": "pointer_write", "mode": "set", "hotkey": "F3", "value_type": "int32",
              "base_offset": "0x800", "offsets": [], "default_value": 1, "min": 0, "max": 100 }
            """);

        _test.Main.ReloadCommand.Execute(null);
        _test.WaitFor(() => _test.View.Cheats.Count == 1);
        old.CommitValue();
        old.SetCommand.Execute(null);
        old.IsOn = true;
        Assert.False(old.Hotkey.HandleKey(HotkeyModifiers.None, TestHost.F2.VirtualKey));
        await _test.SettleAsync();

        Assert.Equal(("1", "F3"), (Gold.ValueText, Gold.Hotkey.Text));
        GameProfile profile = _test.Host.Games[0].Connector.Profile;
        Assert.Equal(GameValue.FromInt32(1), _test.Host.Settings.ValueOf(profile, (ValueCheat)profile.Cheats[0]));
        Assert.Equal(TestHost.F3, _test.Host.Settings.HotkeyOf(profile, profile.Cheats[0]));
        Assert.Equal(0, GoldInGame);
    }
}
