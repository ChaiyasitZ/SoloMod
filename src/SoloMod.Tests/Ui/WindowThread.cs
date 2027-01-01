using System.Windows;
using System.Windows.Threading;
using SoloMod.UI;

namespace SoloMod.Tests.Ui;

/// <summary>
/// The thread for everything that needs WPF, with the resources of the app. There is only one, because a process can have
/// only one <see cref="Application"/>. The app itself is never started.
/// </summary>
public static class WindowThread
{
    private static readonly Lazy<Dispatcher> Window = new(Start);

    public static async Task RunAsync(Func<Task> action) => await await Window.Value.InvokeAsync(action);

    public static Task RunAsync(Action action) => RunAsync(() =>
    {
        action();
        return Task.CompletedTask;
    });

    private static Dispatcher Start()
    {
        var started = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            try
            {
                new App { ShutdownMode = ShutdownMode.OnExplicitShutdown }.InitializeComponent();
                started.SetResult(Dispatcher.CurrentDispatcher);
            }
            catch (Exception error)
            {
                started.SetException(error);
                return;
            }

            Dispatcher.Run();
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return started.Task.GetAwaiter().GetResult();
    }
}
