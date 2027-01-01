using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MyTrainer.Core.Memory;

/// <summary>Keeps every thread of a process suspended until disposed.</summary>
internal sealed unsafe class ThreadSuspender : IDisposable
{
    private readonly List<SafeKernelHandle> _handles = [];
    private readonly List<SafeKernelHandle> _suspended = [];
    private readonly List<nuint> _instructionPointers = [];

    private ThreadSuspender()
    {
    }

    public static ThreadSuspender SuspendAll(SafeProcessHandle process)
    {
        var suspender = new ThreadSuspender();
        try
        {
            // New threads join the end of the list, so one pass also catches those started during it.
            while (suspender.OpenNext(process) is { } thread)
            {
                suspender.Suspend(thread);
            }

            return suspender;
        }
        catch
        {
            suspender.Dispose();
            throw;
        }
    }

    /// <summary>True when a thread would resume in the middle of the range. Resuming at its first byte is safe.</summary>
    public bool IsAnyThreadInside(nuint address, int length) =>
        _instructionPointers.Exists(ip => ip > address && ip < address + (nuint)length);

    public void Dispose()
    {
        _suspended.ForEach(thread => NativeMethods.ResumeThread(thread));
        _suspended.Clear();
        _handles.ForEach(thread => thread.Dispose());
        _handles.Clear();
    }

    private SafeKernelHandle? OpenNext(SafeProcessHandle process)
    {
        const uint access = NativeMethods.ThreadSuspendResume | NativeMethods.ThreadGetContext | NativeMethods.Synchronize;
        nint previous = _handles.Count == 0 ? 0 : _handles[^1].DangerousGetHandle();
        int status = NativeMethods.NtGetNextThread(process, previous, access, 0, 0, out SafeKernelHandle thread);
        if (status == 0)
        {
            _handles.Add(thread);
            return thread;
        }

        thread.Dispose();
        return status == NativeMethods.StatusNoMoreEntries
            ? null
            : throw new InvalidOperationException($"Could not list the game's threads (NTSTATUS 0x{status:X8}).");
    }

    private void Suspend(SafeKernelHandle thread)
    {
        if (NativeMethods.SuspendThread(thread) == uint.MaxValue)
        {
            int error = Marshal.GetLastPInvokeError();
            if (NativeMethods.WaitForSingleObject(thread, 0) == NativeMethods.WaitObject0)
            {
                return; // The thread has ended.
            }

            throw new Win32Exception(error);
        }

        // From here on Dispose resumes the thread, whatever happens next.
        _suspended.Add(thread);
        _instructionPointers.Add(ReadInstructionPointer(thread));
    }

    /// <summary>SuspendThread only requests the suspension. Reading the context waits until it has happened.</summary>
    private static nuint ReadInstructionPointer(SafeKernelHandle thread)
    {
        byte* context = (byte*)NativeMemory.AlignedAlloc(NativeMethods.ContextSize, NativeMethods.ContextAlignment);
        try
        {
            NativeMemory.Clear(context, NativeMethods.ContextSize);
            *(uint*)(context + NativeMethods.ContextFlagsOffset) = NativeMethods.ContextControl;
            return NativeMethods.GetThreadContext(thread, context)
                ? *(nuint*)(context + NativeMethods.ContextRipOffset)
                : throw new Win32Exception();
        }
        finally
        {
            NativeMemory.AlignedFree(context);
        }
    }
}