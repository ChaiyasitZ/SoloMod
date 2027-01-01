using SoloMod.Core.Hotkeys;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class HotkeyTests
{
    [Theory]
    [InlineData("F1", HotkeyModifiers.None, 0x70, "F1")]
    [InlineData("F11", HotkeyModifiers.None, 0x7A, "F11")]
    [InlineData("NumPad0", HotkeyModifiers.None, 0x60, "NumPad0")]
    [InlineData("numpad9", HotkeyModifiers.None, 0x69, "NumPad9")]
    [InlineData("Ctrl+Shift+F5", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x74, "Ctrl+Shift+F5")]
    [InlineData("shift + alt + NumPad1", HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x61, "Alt+Shift+NumPad1")]
    public void TryParse_Supported(string text, HotkeyModifiers modifiers, int key, string normalized)
    {
        Assert.True(Hotkey.TryParse(text, out Hotkey hotkey));

        Assert.Equal(new Hotkey(modifiers, key), hotkey);
        Assert.Equal(normalized, hotkey.ToString());
        Assert.True(Hotkey.TryParse(hotkey.ToString(), out Hotkey again));
        Assert.Equal(hotkey, again);
    }

    [Theory]
    [InlineData("F12")]
    [InlineData("F13")]
    [InlineData("F01")]
    [InlineData("A")]
    [InlineData("NumPad10")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Ctrl+F1")]
    [InlineData("F1+F2")]
    [InlineData("F1+Ctrl")]
    [InlineData("")]
    public void TryParse_Unsupported(string text) => Assert.False(Hotkey.TryParse(text, out _));
}
