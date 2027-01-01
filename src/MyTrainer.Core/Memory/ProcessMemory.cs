using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MyTrainer.Core.Safety;

namespace MyTrainer.Core.Memory;

public sealed unsafe class ProcessMemory : IProcessMemory
{
    private const uint RequiredAccess =
        NativeMethods.ProcessVmRead | NativeMethods.ProcessVmWrite | NativeMethods.ProcessVmOperation |
        NativeMethods.ProcessQueryInformation | NativeMethods.Synchronize;

    private const int MaxCodeWriteAttempts = 20;
    private const int MaxModuleListAttempts = 3;

    private readonly SafeProcessHandle _handle;
    private readonly IWriteGate _gate;

    private ProcessMemory(int processId, SafeProcessHandle handle, IWriteGate gate)
    {
        ProcessId = processId;
        _handle = handle;
        _gate = gate;
        EnsureX64();
        StartTimeUtc = ReadStartTime();
    }

    public int ProcessId { get; }

    public DateTime StartTimeUtc { get; }

    public bool HasExited => NativeMethods.WaitForSingleObject(_handle, 0) == NativeMethods.WaitObject0;

    /// <summary>Internal, so that other assemblies must go through a session, with its consent and anti-cheat checks.</summary>
    internal static ProcessMemory Open(int processId, IWriteGate gate)
    {
        SafeProcessHandle handle = NativeMethods.OpenProcess(RequiredAccess, false, processId);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw error switch
            {
                NativeMethods.ErrorAccessDenied => new ProcessAccessDeniedException(processId),
                NativeMethods.ErrorInvalidParameter => new ProcessNotFoundException(processId),
                _ => new Win32Exception(error),
            };
        }

        try
        {
            return new ProcessMemory(processId, handle, gate);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public bool TryRead(nuint address, Span<byte> destination)
    {
        fixed (byte* buffer = destination)
        {
            return NativeMethods.ReadProcessMemory(_handle, address, buffer, (nuint)destination.Length, out nuint read) &&
                   read == (nuint)destination.Length;
        }
    }

    public bool TryWrite(nuint address, ReadOnlySpan<byte> source)
    {
        _gate.EnsureAllowed();
        return Write(address, source);
    }

    public void WriteCode(nuint address, ReadOnlySpan<byte> expected, ReadOnlySpan<byte> replacement)
    {
        if (expected.IsEmpty || expected.Length != replacement.Length)
        {
            throw new ArgumentException("Expected and replacement code must have the same, non-zero length.");
        }

        for (int attempt = 0; attempt < MaxCodeWriteAttempts; attempt++)
        {
            _gate.EnsureAllowed();
            using (ThreadSuspender? threads = ThreadSuspender.TrySuspendAll(_handle))
            {
                if (threads is not null && !threads.IsAnyThreadInside(address, expected.Length))
                {
                    ReplaceCode(address, expected, replacement);
                    return;
                }
            }

            Thread.Sleep(1);
        }

        throw new CodeBusyException(address);
    }

    public IReadOnlyList<ModuleInfo> GetModules()
    {
        // A module that is being unloaded makes the list incomplete for a moment.
        for (int attempt = 0; attempt < MaxModuleListAttempts; attempt++)
        {
            if (TryListModules() is { } modules)
            {
                return modules;
            }
        }

        return [];
    }

    /// <summary>Returns null instead of an incomplete list, because the anti-cheat guard relies on seeing everything.</summary>
    private List<ModuleInfo>? TryListModules()
    {
        nint[] handles = new nint[256];
        uint needed;
        while (true)
        {
            fixed (nint* buffer = handles)
            {
                // Fails with ERROR_PARTIAL_COPY while the process is starting or closing.
                if (!NativeMethods.EnumProcessModulesEx(
                        _handle, buffer, (uint)(handles.Length * sizeof(nint)), out needed, NativeMethods.ListModules64Bit))
                {
                    return null;
                }
            }

            if (needed <= handles.Length * sizeof(nint))
            {
                break;
            }

            handles = new nint[needed / sizeof(nint) + 16];
        }

        var modules = new List<ModuleInfo>();
        char* name = stackalloc char[260];
        foreach (nint module in handles.AsSpan(0, (int)(needed / sizeof(nint))))
        {
            uint length = NativeMethods.GetModuleBaseName(_handle, module, name, 260);
            if (length == 0 || !NativeMethods.GetModuleInformation(
                    _handle, module, out NativeMethods.ModuleInformation info, (uint)sizeof(NativeMethods.ModuleInformation)))
            {
                return null;
            }

            modules.Add(new ModuleInfo(new string(name, 0, (int)length), info.BaseOfDll, info.SizeOfImage));
        }

        return modules;
    }

    public IReadOnlyList<MemoryRegion> GetRegions(nuint start, nuint size)
    {
        var regions = new List<MemoryRegion>();
        nuint end = start + size;
        nuint address = start;
        while (address < end && NativeMethods.VirtualQueryEx(
                   _handle, address, out NativeMethods.MemoryBasicInformation info,
                   (nuint)sizeof(NativeMethods.MemoryBasicInformation)) != 0)
        {
            nuint regionEnd = info.BaseAddress + info.RegionSize;
            if (regionEnd <= address)
            {
                break;
            }

            if (info.State == NativeMethods.MemCommit)
            {
                nuint clippedEnd = regionEnd < end ? regionEnd : end;
                regions.Add(new MemoryRegion(
                    address, clippedEnd - address, info.Protect, IsReadable(info.Protect), IsExecutable(info.Protect)));
            }

            address = regionEnd;
        }

        return regions;
    }

    public void Dispose() => _handle.Dispose();

    private static bool IsReadable(uint protect) =>
        (protect & NativeMethods.PageGuard) == 0 &&
        (protect & (NativeMethods.PageReadOnly | NativeMethods.PageReadWrite | NativeMethods.PageWriteCopy |
                    NativeMethods.PageExecuteRead | NativeMethods.PageExecuteReadWrite |
                    NativeMethods.PageExecuteWriteCopy)) != 0;

    private static bool IsExecutable(uint protect) =>
        (protect & (NativeMethods.PageExecute | NativeMethods.PageExecuteRead | NativeMethods.PageExecuteReadWrite |
                    NativeMethods.PageExecuteWriteCopy)) != 0;

    private bool Write(nuint address, ReadOnlySpan<byte> source)
    {
        fixed (byte* buffer = source)
        {
            return NativeMethods.WriteProcessMemory(_handle, address, buffer, (nuint)source.Length, out nuint written) &&
                   written == (nuint)source.Length;
        }
    }

    private void ReplaceCode(nuint address, ReadOnlySpan<byte> expected, ReadOnlySpan<byte> replacement)
    {
        byte[] current = new byte[expected.Length];
        if (!TryRead(address, current))
        {
            throw new Win32Exception();
        }

        if (!expected.SequenceEqual(current))
        {
            throw new CodeMismatchException(address);
        }

        // Each region is unlocked separately, so each gets its own protection back.
        var unlocked = new List<MemoryRegion>();
        try
        {
            foreach (MemoryRegion region in GetRegions(address, (nuint)expected.Length))
            {
                if (!NativeMethods.VirtualProtectEx(
                        _handle, region.BaseAddress, region.Size, NativeMethods.PageExecuteReadWrite, out _))
                {
                    throw new Win32Exception();
                }

                unlocked.Add(region);
            }

            if (!Write(address, replacement))
            {
                var error = new Win32Exception();
                Write(address, expected);
                throw error;
            }
        }
        finally
        {
            foreach (MemoryRegion region in unlocked)
            {
                NativeMethods.VirtualProtectEx(_handle, region.BaseAddress, region.Size, region.Protect, out _);
            }

            NativeMethods.FlushInstructionCache(_handle, address, (nuint)expected.Length);
        }
    }

    private void EnsureX64()
    {
        if (!NativeMethods.IsWow64Process2(_handle, out ushort process, out ushort native))
        {
            throw new Win32Exception();
        }

        // "Unknown" means the process is not emulated, so it has the machine type of Windows itself.
        if (process != NativeMethods.ImageFileMachineUnknown || native != NativeMethods.ImageFileMachineAmd64)
        {
            throw new UnsupportedArchitectureException(ProcessId);
        }
    }

    private DateTime ReadStartTime() =>
        NativeMethods.GetProcessTimes(_handle, out long created, out _, out _, out _)
            ? DateTime.FromFileTimeUtc(created)
            : throw new Win32Exception();
}
