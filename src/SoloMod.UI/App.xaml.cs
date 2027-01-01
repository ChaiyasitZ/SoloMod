using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using SoloMod.Core.Hotkeys;
using SoloMod.Core.Sessions;
using SoloMod.Core.Steam;
using SoloMod.UI.ViewModels;

namespace SoloMod.UI;

/// <summary>Starts everything, and makes sure that the games are put back however the program ends.</summary>
public partial class App : Application
{
    private static readonly TimeSpan OldInstanceTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Windows ends a program that takes more than five seconds to shut down.</summary>
    private static readonly TimeSpan HurriedCloseTimeout = TimeSpan.FromSeconds(4);

    private SingleInstance? _instance;
    private MainViewModel? _main;
    private AppShell? _shell;
    private string _dataDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoloMod");

    private int _crashed;
    private bool _isClosed;

    internal async void OnProgramStart(object sender, StartupEventArgs e)
    {
        DispatcherUnhandledException += OnWindowCrash;
        AppDomain.CurrentDomain.UnhandledException += OnCrash;
        if (!StartOptions.TryParse(e.Args, out StartOptions options, out string error))
        {
            Refuse(error);
            return;
        }

        if (options.WaitFor is { } old)
        {
            await WaitForAsync(old);
        }

        _instance = SingleInstance.TryAcquire(SingleInstance.AppName);
        if (_instance is null)
        {
            if (!SingleInstance.TryShowOther())
            {
                Refuse("SoloMod เปิดอยู่แล้ว");
            }

            Shutdown();
            return;
        }

        await ShowWindowAsync(options);
    }

    /// <summary>Windows is shutting down or the user is signing out.</summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        CloseInAHurry();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }

    private static async Task WaitForAsync(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            using var timeout = new CancellationTokenSource(OldInstanceTimeout);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception
                                          or OperationCanceledException)
        {
            // It has ended already, or it takes too long. Then the check for another instance says so.
        }
    }

    private void Refuse(string reason)
    {
        MessageBox.Show(reason, AppShell.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        Shutdown(1);
    }

    private async Task ShowWindowAsync(StartOptions options)
    {
        string profiles = Path.Combine(AppContext.BaseDirectory, "profiles");
        if (options.DataDirectory is { } data)
        {
            _dataDirectory = Path.GetFullPath(data);
            profiles = Path.Combine(_dataDirectory, "profiles");
        }

        var host = new TrainerHost(
            new HostOptions(_dataDirectory, profiles, SteamLibraryScanner.FindSteamDirectory()),
            new SharedProcessList(TimeProvider.System), new WindowsHotkeyDevice(), log => new CheatSounds(log),
            TimeProvider.System);
        _shell = new AppShell(
            new AdminRestart(Process.Start, options.DataDirectory), profiles, () => MainWindow?.Close());
        _main = new MainViewModel(
            host, new GameLauncher(host.Log), _shell, _shell, action => Dispatcher.BeginInvoke(action));
        var window = new MainWindow(_main);
        window.Closing += OnWindowClosing;
        MainWindow = window;
        _shell.Window = window;
        window.Show();
        await _main.StartAsync();
    }

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        e.Cancel = true;
        if (_main!.IsClosing)
        {
            return;
        }

        IReadOnlyList<string> left = await _main.CloseAsync();
        if (left.Count > 0)
        {
            _shell!.ShowProblem(
                $"คืนค่าเกมได้ไม่ครบ โค้ดที่แก้ของ cheat ต่อไปนี้ยังอยู่ในเกม: {string.Join(", ", left)}\n\nควรปิดเกมแล้วเปิดใหม่");
        }

        _isClosed = true;
        MainWindow!.Close();
        Shutdown();
    }

    private void OnWindowCrash(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        Crash(e.Exception);
    }

    private void OnCrash(object sender, UnhandledExceptionEventArgs e) =>
        Crash(e.ExceptionObject as Exception ?? new InvalidOperationException($"{e.ExceptionObject}"));

    private void Crash(Exception error)
    {
        if (Interlocked.Exchange(ref _crashed, 1) != 0)
        {
            return;
        }

        string file = Path.Combine(_dataDirectory, "crash.txt");
        bool written = CrashReport.TryWrite(file, error);
        CloseInAHurry();
        MessageBox.Show(
            $"SoloMod ต้องปิดเพราะเกิดข้อผิดพลาด: {error.Message}" + (written ? $"\n\nรายละเอียดอยู่ใน {file}" : ""),
            AppShell.Title, MessageBoxButton.OK, MessageBoxImage.Error);
        Environment.Exit(1);
    }

    /// <summary>Blocks the thread of the window, which has nothing left to do. Closing does not need it.</summary>
    private void CloseInAHurry()
    {
        if (_main is not { } main)
        {
            return;
        }

        try
        {
            Task.Run(main.CloseGamesAsync).Wait(HurriedCloseTimeout);
        }
        catch (AggregateException error)
        {
            Trace.TraceError($"The games could not be put back: {error}"); // The next start tries it again.
        }
    }
}
