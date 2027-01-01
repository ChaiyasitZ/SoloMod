using System.Collections.Concurrent;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Memory;

namespace SoloMod.Tests.Integration;

/// <summary>Uses the real Windows functions with a key that nobody uses. No key is pressed here.</summary>
[Trait("Category", "Integration")]
public sealed class WindowsHotkeyDeviceTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly Hotkey Key =
        new(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 0x7A);

    private readonly WindowsHotkeyDevice _device = new();

    public void Dispose() => _device.Dispose();

    [Fact]
    public async Task Key_BelongsToOneDeviceAtATime()
    {
        using var other = new WindowsHotkeyDevice();

        Assert.Equal(HotkeyRegistration.Registered, await RunAsync(_device, () => _device.Register(Key)));
        Assert.Equal(HotkeyRegistration.TakenByOtherProgram, await RunAsync(other, () => other.Register(Key)));

        await RunAsync(_device, () => _device.Unregister(Key));
        Assert.Equal(HotkeyRegistration.Registered, await RunAsync(other, () => other.Register(Key)));
    }

    [Fact]
    public async Task Dispose_GivesTheKeyBack()
    {
        using (var other = new WindowsHotkeyDevice())
        {
            Assert.Equal(HotkeyRegistration.Registered, await RunAsync(other, () => other.Register(Key)));
        }

        Assert.Equal(HotkeyRegistration.Registered, await RunAsync(_device, () => _device.Register(Key)));
    }

    [Fact]
    public async Task Message_IsReportedAsTheSameHotkey()
    {
        var pressed = new TaskCompletionSource<Hotkey>();
        _device.Pressed += pressed.SetResult;

        SendHotkeyMessage();

        Assert.Equal(Key, await pressed.Task.WaitAsync(Timeout));
    }

    [Fact]
    public async Task ThrowingHandlers_DoNotEndTheThread()
    {
        _device.Pressed += _ => throw new InvalidOperationException("bug");

        SendHotkeyMessage();
        _device.Post(() => throw new InvalidOperationException("bug"));

        Assert.Equal(1, await RunAsync(_device, () => 1));
    }

    [Fact]
    public async Task Post_FromManyThreads_RunsEverythingOnOneThread()
    {
        var threads = new ConcurrentBag<int>();
        using var done = new CountdownEvent(8000);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 1000; i++)
            {
                Assert.True(_device.Post(() =>
                {
                    threads.Add(Environment.CurrentManagedThreadId);
                    done.Signal();
                }));
            }
        })));

        Assert.True(done.Wait(Timeout));
        Assert.Single(threads.Distinct());
    }

    [Fact]
    public async Task Dispose_RunsWhatWasAcceptedAndRefusesTheRest()
    {
        var ran = new TaskCompletionSource();
        using var go = new ManualResetEventSlim();
        _device.Post(go.Wait);
        Assert.True(_device.Post(ran.SetResult));

        Task dispose = Task.Run(_device.Dispose);
        Assert.True(SpinWait.SpinUntil(() => !_device.Post(() => { }), Timeout));
        go.Set();

        await dispose.WaitAsync(Timeout);
        Assert.True(ran.Task.IsCompleted);
    }

    [Fact]
    public async Task Dispose_OnItsOwnThread_DoesNotWaitForItself()
    {
        var disposed = new TaskCompletionSource();
        _device.Post(() =>
        {
            _device.Dispose();
            disposed.SetResult();
        });

        await disposed.Task.WaitAsync(Timeout);
        Assert.False(_device.Post(() => { }));
    }

    [Fact]
    public void Foreground_IsAProcess() =>
        Assert.True(SpinWait.SpinUntil(() => _device.ForegroundProcessId > 0, Timeout)); // Briefly nothing is in front.

    [Fact]
    public void Register_OnAnotherThread_IsRefused() =>
        Assert.Throws<InvalidOperationException>(() => _device.Register(Key));

    /// <summary>What Windows does when the key is pressed.</summary>
    private void SendHotkeyMessage() => Assert.True(NativeMethods.PostThreadMessage(
        _device.ThreadId, NativeMethods.WmHotkey, 1, (Key.VirtualKey << 16) | (int)Key.Modifiers));

    private static async Task<T> RunAsync<T>(WindowsHotkeyDevice device, Func<T> function)
    {
        var result = new TaskCompletionSource<T>();
        Assert.True(device.Post(() => result.SetResult(function())));
        return await result.Task.WaitAsync(Timeout);
    }

    private static Task RunAsync(WindowsHotkeyDevice device, Action action) => RunAsync(device, () =>
    {
        action();
        return true;
    });
}
