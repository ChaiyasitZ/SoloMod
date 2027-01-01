using System.Runtime.InteropServices;
using SoloMod.Core.Memory;

namespace SoloMod.Tests.Harness;

/// <summary>A key by its position on the keyboard, as a real keyboard reports it.</summary>
public enum PhysicalKey
{
    LeftCtrl = 0x1D,
    LeftShift = 0x2A,
    NumPad1 = 0x4F,
}

/// <summary>
/// Presses real keys. They go to whatever window is in front, so every press first checks that it is a test window.
/// </summary>
public static class RealKeyboard
{
    private const uint InputKeyboard = 1;
    private const uint ExtendedKey = 0x1;
    private const uint KeyUp = 0x2;
    private const uint ScanCode = 0x8;
    private const ushort NumLockScanCode = 0x45;

    public static void Press(PhysicalKey key, int expectedProcessId)
    {
        Down(key, expectedProcessId);
        Up(key);
    }

    public static void Down(PhysicalKey key, int expectedProcessId)
    {
        _ = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out uint processId);
        if (processId != expectedProcessId)
        {
            throw new InvalidOperationException("The test window is not in front, so no key was pressed.");
        }

        Send(0, (ushort)key, ScanCode);
    }

    /// <summary>Without a check, because a key must never stay down. Releasing a key types nothing.</summary>
    public static void Up(PhysicalKey key) => Send(0, (ushort)key, ScanCode | KeyUp);

    /// <summary>Without a check, because it types nothing and has to be undone in any case.</summary>
    public static void ToggleNumLock()
    {
        Send(NativeMethods.VirtualKeyNumLock, NumLockScanCode, ExtendedKey);
        Send(NativeMethods.VirtualKeyNumLock, NumLockScanCode, ExtendedKey | KeyUp);
    }

    private static void Send(ushort virtualKey, ushort scanCode, uint flags)
    {
        var input = new Input { Type = InputKeyboard, VirtualKey = virtualKey, ScanCode = scanCode, Flags = flags };
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
        {
            throw new InvalidOperationException($"Windows did not accept the key: error {Marshal.GetLastPInvokeError()}.");
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    /// <summary>INPUT with a KEYBDINPUT inside, in the x64 layout.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)]
        public uint Type;

        [FieldOffset(8)]
        public ushort VirtualKey;

        [FieldOffset(10)]
        public ushort ScanCode;

        [FieldOffset(12)]
        public uint Flags;
    }
}
