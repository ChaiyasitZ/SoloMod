using System.Collections.Concurrent;
using SoloMod.Core.Hotkeys;

namespace SoloMod.Tests.Fakes;

/// <summary>Runs everything at once on the calling thread, one call at a time.</summary>
public sealed class FakeHotkeyDevice : IHotkeyDevice
{
    private readonly object _lock = new();
    private readonly List<Hotkey> _registered = [];

    public event Action? ForegroundChanged;

    public event Action? NumLockChanged;

    public event Action<Hotkey>? Pressed;

    public int ForegroundProcessId { get; set; }

    public bool IsDisposed { get; private set; }

    public bool IsNumLockOn { get; private set; } = true;

    /// <summary>Hotkeys that belong to another program.</summary>
    public HashSet<Hotkey> Taken { get; } = [];

    /// <summary>"+F1" for registering and "-F1" for giving back, in order.</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    public IReadOnlyList<Hotkey> Registered
    {
        get
        {
            lock (_lock)
            {
                return [.. _registered];
            }
        }
    }

    public HotkeyRegistration Register(Hotkey hotkey)
    {
        Calls.Enqueue($"+{hotkey}");
        if (Taken.Contains(hotkey))
        {
            return HotkeyRegistration.TakenByOtherProgram;
        }

        Assert.DoesNotContain(hotkey, _registered);
        _registered.Add(hotkey);
        return HotkeyRegistration.Registered;
    }

    public void Unregister(Hotkey hotkey)
    {
        Calls.Enqueue($"-{hotkey}");
        Assert.True(_registered.Remove(hotkey));
    }

    public bool Post(Action action)
    {
        lock (_lock)
        {
            action();
            return true;
        }
    }

    public void BringToFront(int processId) => Post(() =>
    {
        ForegroundProcessId = processId;
        ForegroundChanged?.Invoke();
    });

    public void SetNumLock(bool on) => Post(() =>
    {
        IsNumLockOn = on;
        NumLockChanged?.Invoke();
    });

    /// <summary>Like Windows, only reports hotkeys that are registered.</summary>
    public void Press(Hotkey hotkey) => Post(() =>
    {
        if (_registered.Contains(hotkey))
        {
            Pressed?.Invoke(hotkey);
        }
    });

    public void Dispose() => IsDisposed = true;
}
