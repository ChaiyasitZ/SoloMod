using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SoloMod.Core.Memory;

/// <summary>A thread handle.</summary>
internal sealed class SafeKernelHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);
}

/// <summary>Every P/Invoke of the project. Structures use the x64 layout.</summary>
internal static unsafe partial class NativeMethods
{
    public const uint ProcessVmOperation = 0x0008;
    public const uint ProcessVmRead = 0x0010;
    public const uint ProcessVmWrite = 0x0020;
    public const uint ProcessQueryInformation = 0x0400;
    public const uint Synchronize = 0x00100000;

    public const int ErrorAccessDenied = 5;
    public const int ErrorInvalidParameter = 87;
    public const int ErrorPartialCopy = 299;

    public const ushort ImageFileMachineUnknown = 0;
    public const ushort ImageFileMachineAmd64 = 0x8664;

    public const uint ListModules64Bit = 0x02;
    public const uint MemCommit = 0x1000;
    public const uint WaitObject0 = 0;

    public const uint PageGuard = 0x100;
    public const uint PageReadOnly = 0x02;
    public const uint PageReadWrite = 0x04;
    public const uint PageWriteCopy = 0x08;
    public const uint PageExecute = 0x10;
    public const uint PageExecuteRead = 0x20;
    public const uint PageExecuteReadWrite = 0x40;
    public const uint PageExecuteWriteCopy = 0x80;

    public const int StatusNoMoreEntries = unchecked((int)0x8000001A);
    public const uint ThreadSuspendResume = 0x0002;
    public const uint ThreadGetContext = 0x0008;

    // The x64 CONTEXT structure. Only the flags and RIP are used.
    public const uint ContextControl = 0x00100001;
    public const int ContextSize = 1232;
    public const int ContextAlignment = 16;
    public const int ContextFlagsOffset = 0x30;
    public const int ContextRipOffset = 0xF8;

    public const uint SoundAsync = 0x0001;
    public const uint SoundNoDefault = 0x0002;
    public const uint SoundMemory = 0x0004;

    public const int ErrorHotkeyAlreadyRegistered = 1409;
    public const uint ModNoRepeat = 0x4000;
    public const int VirtualKeyNumLock = 0x90;
    public const uint EventSystemForeground = 0x0003;
    public const uint WmTimer = 0x0113;
    public const uint WmHotkey = 0x0312;
    public const uint WmApp = 0x8000;

    /// <summary>MSG</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ModuleInformation
    {
        public nuint BaseOfDll;
        public uint SizeOfImage;
        public nuint EntryPoint;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryBasicInformation
    {
        public nuint BaseAddress;
        public nuint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial SafeProcessHandle OpenProcess(
        uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadProcessMemory(
        SafeProcessHandle process, nuint baseAddress, byte* buffer, nuint size, out nuint bytesRead);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WriteProcessMemory(
        SafeProcessHandle process, nuint baseAddress, byte* buffer, nuint size, out nuint bytesWritten);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nuint VirtualQueryEx(
        SafeProcessHandle process, nuint address, out MemoryBasicInformation information, nuint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWow64Process2(
        SafeProcessHandle process, out ushort processMachine, out ushort nativeMachine);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetProcessTimes(
        SafeProcessHandle process, out long creationTime, out long exitTime, out long kernelTime, out long userTime);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint WaitForSingleObject(SafeHandle handle, uint milliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool VirtualProtectEx(
        SafeProcessHandle process, nuint address, nuint size, uint newProtect, out uint oldProtect);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FlushInstructionCache(SafeProcessHandle process, nuint baseAddress, nuint size);

    /// <summary>
    /// Walks the threads of one process, oldest first. Not officially documented, but the documented
    /// Toolhelp snapshot covers the whole machine and would freeze the game for tens of milliseconds.
    /// </summary>
    [LibraryImport("ntdll.dll")]
    public static partial int NtGetNextThread(
        SafeProcessHandle process, nint previousThread, uint desiredAccess, uint attributes, uint flags,
        out SafeKernelHandle thread);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint SuspendThread(SafeKernelHandle thread);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint ResumeThread(SafeKernelHandle thread);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetThreadContext(SafeKernelHandle thread, byte* context);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "K32EnumProcessModulesEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumProcessModulesEx(
        SafeProcessHandle process, nint* modules, uint size, out uint sizeNeeded, uint filter);

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetModuleBaseNameW", SetLastError = true)]
    public static partial uint GetModuleBaseName(SafeProcessHandle process, nint module, char* name, uint length);

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetModuleInformation", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetModuleInformation(
        SafeProcessHandle process, nint module, out ModuleInformation information, uint size);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RegisterHotKey(nint window, int id, uint modifiers, uint virtualKey);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterHotKey(nint window, int id);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)]
    public static partial int GetMessage(out Message message, nint window, uint first, uint last);

    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PeekMessage(out Message message, nint window, uint first, uint last, uint remove);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PostThreadMessage(uint threadId, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nuint SetTimer(nint window, nuint id, uint milliseconds, nint callback);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool KillTimer(nint window, nuint id);

    [LibraryImport("user32.dll")]
    public static partial nint SetWinEventHook(
        uint first, uint last, nint module,
        delegate* unmanaged[Stdcall]<nint, uint, nint, int, int, uint, uint, void> callback, uint processId, uint threadId,
        uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnhookWinEvent(nint hook);

    [LibraryImport("user32.dll")]
    public static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShowWindowAsync(nint window, int command);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    /// <summary>Only for NumLock. Nothing here may look at keys that were not registered.</summary>
    [LibraryImport("user32.dll")]
    public static partial short GetKeyState(int virtualKey);

    [LibraryImport("winmm.dll", EntryPoint = "PlaySoundW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PlaySound(nint sound, nint module, uint flags);
}
