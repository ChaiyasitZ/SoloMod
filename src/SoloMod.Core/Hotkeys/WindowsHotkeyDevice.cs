using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SoloMod.Core.Memory;

namespace SoloMod.Core.Hotkeys;

/// <summary>
/// Windows ties hotkeys to the thread that registered them, so everything happens on one thread with a message loop.
/// </summary>
public sealed class WindowsHotkeyDevice : IHotkeyDevice
{
    private const uint CheckInterval = 1000;

    /// <summary>
    /// Windows announces a new window in front a little before <see cref="ForegroundProcessId"/> can see it, so after an
    /// announcement it is checked often for about half a second.
    /// </summary>
    private const uint FastCheckInterval = 10;
    private const int FastChecks = 35;

    [ThreadStatic]
    private static WindowsHotkeyDevice? t_current;

    private readonly Thread _thread;
    private readonly ConcurrentQueue<Action> _actions = new();
    private readonly Lock _lock = new();
    private bool _closed;
    private bool _wakePending;

    // Only on the thread.
    private readonly HashSet<Hotkey> _registered = [];
    private int _lastForeground;
    private nuint _timer;
    private int _fastChecksLeft;

    private volatile bool _isNumLockOn;

    public WindowsHotkeyDevice()
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Hotkeys" };
        _thread.Start();
        ready.Wait();
    }

    public event Action? ForegroundChanged;

    public event Action? NumLockChanged;

    public event Action<Hotkey>? Pressed;

    public int ForegroundProcessId
    {
        get
        {
            _ = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out uint processId);
            return (int)processId;
        }
    }

    public bool IsNumLockOn => _isNumLockOn;

    internal uint ThreadId { get; private set; }

    public HotkeyRegistration Register(Hotkey hotkey)
    {
        EnsureOwnThread();
        if (NativeMethods.RegisterHotKey(
                0, IdOf(hotkey), (uint)hotkey.Modifiers | NativeMethods.ModNoRepeat, (uint)hotkey.VirtualKey))
        {
            _registered.Add(hotkey);
            return HotkeyRegistration.Registered;
        }

        return Marshal.GetLastPInvokeError() == NativeMethods.ErrorHotkeyAlreadyRegistered
            ? HotkeyRegistration.TakenByOtherProgram
            : HotkeyRegistration.Failed;
    }

    public void Unregister(Hotkey hotkey)
    {
        EnsureOwnThread();
        if (_registered.Remove(hotkey) && !NativeMethods.UnregisterHotKey(0, IdOf(hotkey)))
        {
            Trace.TraceError($"{hotkey} could not be given back: error {Marshal.GetLastPInvokeError()}.");
        }
    }

    public bool Post(Action action)
    {
        lock (_lock)
        {
            if (_closed)
            {
                return false;
            }

            Enqueue(action);
            return true;
        }
    }

    /// <summary>Runs what was accepted, gives the keys back and waits for that, unless it is called on the thread itself.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (!_closed)
            {
                _closed = true;
                Enqueue(() => { });
            }
        }

        if (Thread.CurrentThread != _thread)
        {
            _thread.Join();
        }
    }

    private static int IdOf(Hotkey hotkey) => ((int)hotkey.Modifiers << 8) | hotkey.VirtualKey;

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            Trace.TraceError($"A hotkey handler failed: {error}"); // Its bug must not end the thread.
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnForegroundEvent(
        nint hook, uint eventType, nint window, int objectId, int childId, uint threadId, uint time) =>
        t_current?.OnForegroundAnnounced();

    /// <summary>Call this under the lock. One message is enough for many actions; the queue of Windows is limited.</summary>
    private void Enqueue(Action action)
    {
        _actions.Enqueue(action);
        if (!_wakePending)
        {
            _wakePending = NativeMethods.PostThreadMessage(ThreadId, NativeMethods.WmApp, 0, 0);
        }
    }

    private unsafe void Run(ManualResetEventSlim ready)
    {
        t_current = this;
        ThreadId = NativeMethods.GetCurrentThreadId();
        NativeMethods.PeekMessage(out _, 0, 0, 0, 0); // Creates the message queue.
        nint hook = NativeMethods.SetWinEventHook(
            NativeMethods.EventSystemForeground, NativeMethods.EventSystemForeground, 0, &OnForegroundEvent, 0, 0, 0);
        _timer = NativeMethods.SetTimer(0, 0, CheckInterval, 0);
        _isNumLockOn = ReadNumLock();
        _lastForeground = ForegroundProcessId;
        ready.Set();

        while (!IsFinished() && NativeMethods.GetMessage(out NativeMethods.Message message, 0, 0, 0) > 0)
        {
            switch (message.Id)
            {
                case NativeMethods.WmHotkey:
                    var modifiers = (HotkeyModifiers)(message.LParam & 0xFFFF);
                    int key = (int)((message.LParam >> 16) & 0xFFFF);
                    Guard(() => Pressed?.Invoke(new Hotkey(modifiers, key)));
                    break;
                case NativeMethods.WmTimer:
                    ReportNumLock();
                    if (ForegroundProcessId != _lastForeground)
                    {
                        ReportForeground();
                    }

                    if (_fastChecksLeft > 0 && --_fastChecksLeft == 0)
                    {
                        _timer = NativeMethods.SetTimer(0, _timer, CheckInterval, 0);
                    }

                    RunActions();
                    break;
                case NativeMethods.WmApp:
                    RunActions();
                    break;
            }
        }

        foreach (Hotkey hotkey in _registered.ToList())
        {
            Unregister(hotkey);
        }

        NativeMethods.KillTimer(0, _timer);
        NativeMethods.UnhookWinEvent(hook);
        t_current = null;
    }

    private bool IsFinished()
    {
        lock (_lock)
        {
            return _closed && _actions.IsEmpty;
        }
    }

    private void RunActions()
    {
        lock (_lock)
        {
            _wakePending = false;
        }

        while (_actions.TryDequeue(out Action? action))
        {
            Guard(action);
        }
    }

    private void OnForegroundAnnounced()
    {
        _fastChecksLeft = FastChecks;
        _timer = NativeMethods.SetTimer(0, _timer, FastCheckInterval, 0);
        ReportForeground();
    }

    private void ReportForeground()
    {
        _lastForeground = ForegroundProcessId;
        ReportNumLock();
        Guard(() => ForegroundChanged?.Invoke());
    }

    private void ReportNumLock()
    {
        bool isOn = ReadNumLock();
        if (isOn != _isNumLockOn)
        {
            _isNumLockOn = isOn;
            Guard(() => NumLockChanged?.Invoke());
        }
    }

    private static bool ReadNumLock() => (NativeMethods.GetKeyState(NativeMethods.VirtualKeyNumLock) & 1) != 0;

    private void EnsureOwnThread()
    {
        if (Thread.CurrentThread != _thread)
        {
            throw new InvalidOperationException("Hotkeys belong to the thread of the device. Use Post.");
        }
    }
}
