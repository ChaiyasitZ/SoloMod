using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Automation;

namespace SoloMod.Tests.Harness;

/// <summary>Starts the real program with its own data folder, and operates it in the way that a screen reader does.</summary>
public sealed class SoloModApp : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly Process _process;

    private SoloModApp(Process process) => _process = process;

    public int ProcessId => _process.Id;

    public TimeSpan ProcessorTime
    {
        get
        {
            _process.Refresh();
            return _process.TotalProcessorTime;
        }
    }

    public string Status => Find("status").Current.Name;

    private AutomationElement Window
    {
        get
        {
            _process.Refresh();
            return AutomationElement.FromHandle(_process.MainWindowHandle);
        }
    }

    /// <summary>The program can only run once, so the tests cannot run next to the one of the user.</summary>
    public static SoloModApp Start(string dataDirectory)
    {
        Process[] others = Process.GetProcessesByName("SoloMod");
        if (others.Length > 0)
        {
            throw new InvalidOperationException("SoloMod is open. Close it before running these tests.");
        }

        return StartSecond(dataDirectory).WithWindow();
    }

    /// <summary>A program that this test has caused to start.</summary>
    public static SoloModApp Attach(int processId) => new SoloModApp(Process.GetProcessById(processId)).WithWindow();

    public static SoloModApp StartSecond(string dataDirectory)
    {
        string path = Path.Combine(
            AppContext.BaseDirectory.Replace("SoloMod.Tests", "SoloMod.UI", StringComparison.Ordinal), "SoloMod.exe");
        return new SoloModApp(Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            ArgumentList = { "--data", dataDirectory },
        })!);
    }

    public bool Has(string id) => TryFind(id) is not null;

    public void Press(string id)
    {
        WaitFor(() => TryFind(id) is { Current.IsEnabled: true }, $"{id} cannot be pressed.");
        ((InvokePattern)Find(id).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    public bool IsOn(string id) =>
        ((TogglePattern)Find(id).GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState == ToggleState.On;

    /// <summary>Returns when the cheat really is on or off.</summary>
    public void Switch(string id, bool on)
    {
        WaitFor(() => Find(id).Current.IsEnabled, $"{id} cannot be used.");
        Assert.NotEqual(on, IsOn(id));
        ((TogglePattern)Find(id).GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        WaitFor(() => IsOn(id) == on && Find(id).Current.IsEnabled, $"{id} did not become {(on ? "on" : "off")}.");
    }

    public void Type(string id, string text) =>
        ((ValuePattern)Find(id).GetCurrentPattern(ValuePattern.Pattern)).SetValue(text);

    /// <summary>The games in the list, in the order on the screen.</summary>
    public string[] Games() =>
    [
        .. Find("games").FindAll(TreeScope.Children, new PropertyCondition(
            AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>().Select(e => e.Current.Name),
    ];

    public void WaitForStatus(string status) =>
        WaitFor(() => TryFind("status")?.Current.Name == status, $"The status did not become \"{status}\".");

    /// <summary>Connects to the game, including the question whether it is played alone.</summary>
    /// <returns>The time from the answer until the game is connected.</returns>
    public TimeSpan Connect(string result = "เชื่อมต่อแล้ว")
    {
        WaitForStatus("พบเกมแล้ว");
        Press("connect");
        WaitFor(() => Has("confirm-yes"), "There was no question.");
        Press("confirm-yes");
        long answered = Stopwatch.GetTimestamp();
        WaitForStatus(result);
        return Stopwatch.GetElapsedTime(answered);
    }

    public void Minimize() =>
        ((WindowPattern)Window.GetCurrentPattern(WindowPattern.Pattern)).SetWindowVisualState(WindowVisualState.Minimized);

    /// <summary>Like the close button. Returns when the program has ended.</summary>
    public void Close()
    {
        ((WindowPattern)Window.GetCurrentPattern(WindowPattern.Pattern)).Close();
        WaitForExit();
    }

    public void WaitForExit(TimeSpan? timeout = null) =>
        Assert.True(_process.WaitForExit(timeout ?? Timeout), "SoloMod did not end.");

    /// <summary>Like a crash: nothing is put back.</summary>
    public void Kill()
    {
        _process.Kill();
        _process.WaitForExit();
    }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
            {
                Kill();
            }
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            // It has just ended.
        }

        _process.Dispose();
    }

    private SoloModApp WithWindow()
    {
        try
        {
            WaitFor(() => _process.MainWindowHandle != 0 && Has("reload"), "The window did not open.");
            return this;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private AutomationElement Find(string id) =>
        TryFind(id) ?? throw new InvalidOperationException($"There is no {id} in the window.");

    /// <summary>Looks in every window of the program, because the question has its own.</summary>
    private AutomationElement? TryFind(string id)
    {
        try
        {
            return AutomationElement.RootElement
                .FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, _process.Id))
                .Cast<AutomationElement>()
                .Select(w => w.FindFirst(
                    TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id)))
                .FirstOrDefault(e => e is { Current.IsOffscreen: false });
        }
        catch (ElementNotAvailableException)
        {
            return null; // The window has just changed.
        }
    }

    private void WaitFor(Func<bool> condition, string problem)
    {
        long start = Stopwatch.GetTimestamp();
        while (!Check())
        {
            _process.Refresh();
            if (Stopwatch.GetElapsedTime(start) > Timeout)
            {
                Assert.Fail($"{problem} {Describe()}");
            }

            Thread.Sleep(10);
        }

        bool Check()
        {
            try
            {
                return condition();
            }
            catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException)
            {
                return false;
            }
        }
    }

    private string Describe()
    {
        try
        {
            return _process.HasExited
                ? $"SoloMod has ended with code {_process.ExitCode}."
                : string.Join(Environment.NewLine, Find("log").FindAll(TreeScope.Descendants, new PropertyCondition(
                    AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>().Select(e => e.Current.Name));
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException)
        {
            return error.Message;
        }
    }
}
