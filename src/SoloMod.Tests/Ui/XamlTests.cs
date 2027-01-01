using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SoloMod.Core.Memory;
using SoloMod.Core.Sessions;
using SoloMod.UI;
using SoloMod.UI.Views;
using ToggleSwitch = Wpf.Ui.Controls.ToggleSwitch;

namespace SoloMod.Tests.Ui;

/// <summary>Draws the window without showing it.</summary>
/// <remarks>Set SOLOMOD_SCREENSHOTS to a folder to keep the pictures.</remarks>
[Trait("Category", "Unit")]
public sealed class XamlTests
{
    private static readonly Size WindowSize = new(1000, 700);

    [Theory]
    [InlineData("1-empty")]
    [InlineData("2-installed")]
    [InlineData("3-found")]
    [InlineData("4-attaching")]
    [InlineData("5-attached")]
    [InlineData("6-problems")]
    [InlineData("7-blocked")]
    [InlineData("8-access-denied")]
    [InlineData("9-failed")]
    public Task MainWindow_EveryState(string state) => WindowThread.RunAsync(async () =>
    {
        await using var test = new TestHost();
        await PrepareAsync(test, state);
        using var errors = new BindingErrors();
        var window = new MainWindow(test.Main);

        FrameworkElement content = await DrawAsync(window, state);

        Assert.Equal("", string.Join(Environment.NewLine, errors.Messages));
        AssertAccessible(content);
        string[] ids = [.. Visible<FrameworkElement>(content).Select(AutomationProperties.GetAutomationId).Where(id => id.Length > 0)];
        Assert.Equal(state != "1-empty", ids.Contains("status"));
        if (state == "5-attached")
        {
            string[] expected =
            [
                "games", "reload", "profile-folder", "log", "copy-log", "health.switch", "health.hotkey", "gold.value", "gold.set",
                "gold.hotkey", "stamina.switch", "stamina.value", "stamina.slider", "stamina.hotkey",
            ];
            Assert.Empty(expected.Except(ids));
            Assert.All(Visible<ToggleSwitch>(content), s => Assert.True(s.IsChecked));
        }
    });

    [Fact]
    public Task Switch_ShowsTheCheat_NotThePress() => WindowThread.RunAsync(async () =>
    {
        await using var test = new TestHost();
        await PrepareAsync(test, "5-attached");
        test.Game.Memory.BusyCode.Add(TestHost.Code); // It cannot be taken out of the game.
        FrameworkElement content = await DrawAsync(new MainWindow(test.Main), "12-switch");
        ToggleSwitch health = Visible<ToggleSwitch>(content).Single(s => AutomationProperties.GetAutomationId(s) == "health.switch");

        health.IsChecked = false;
        test.WaitFor(() => test.Cheat("health").Message is not null && test.Cheat("health").CanUse);

        Assert.True(test.Cheat("health").IsOn);
        Assert.True(health.IsChecked);
    });

    [Fact]
    public Task Log_FollowsTheNewestLine_UnlessTheUserReads() => WindowThread.RunAsync(async () =>
    {
        await using var test = new TestHost();
        await PrepareAsync(test, "3-found");
        FrameworkElement content = await DrawAsync(new MainWindow(test.Main), "13-log");
        ListBox log = Visible<ListBox>(content).Single(l => AutomationProperties.GetAutomationId(l) == "log");
        ScrollViewer viewer = Visible<ScrollViewer>(log).First();

        WriteLines();
        Assert.True(viewer.ScrollableHeight > 0);
        Assert.Equal(viewer.ScrollableHeight, viewer.VerticalOffset, 1d);

        WriteLines(3000); // The log is full, so the number of lines stays the same.
        WriteLines();
        Assert.Equal(viewer.ScrollableHeight, viewer.VerticalOffset, 1d);

        viewer.ScrollToTop();
        content.UpdateLayout();
        WriteLines();
        Assert.Equal(0, viewer.VerticalOffset);

        void WriteLines(int count = 40)
        {
            for (int i = 0; i < count; i++)
            {
                test.Host.Log.Write(SoloMod.Core.Diagnostics.LogLevel.Info, $"Line {i}");
            }

            test.WaitFor(() => test.Main.Log.Lines[^1].Text == $"Line {count - 1}");
            content.UpdateLayout();
            content.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            content.UpdateLayout();
        }
    });

    [Fact]
    public Task ConfirmDialog_BeginsAtNo() => WindowThread.RunAsync(async () =>
    {
        using var errors = new BindingErrors();
        var dialog = new ConfirmDialog("Example Game");

        FrameworkElement content = await DrawAsync(dialog, "10-confirm", new Size(460, 260));

        Assert.Equal("", string.Join(Environment.NewLine, errors.Messages));
        AssertAccessible(content);
        string text = string.Concat(Visible<TextBlock>(content).Select(t => t.Text));
        Assert.Contains("Example Game", text);
        Assert.Contains("เล่นคนเดียวและไม่ได้เชื่อมต่อออนไลน์", text);
        Button[] buttons = [.. Visible<Button>(content).Where(b => AutomationProperties.GetAutomationId(b).StartsWith("confirm-"))];
        Assert.Equal(["confirm-no", "confirm-yes"], buttons.Select(AutomationProperties.GetAutomationId).Order());
        Button no = buttons.Single(b => b.IsCancel);
        Assert.Equal("confirm-no", AutomationProperties.GetAutomationId(no));
        Assert.Same(no, FocusManager.GetFocusedElement(dialog));
        Assert.DoesNotContain(buttons, b => b.IsDefault); // Enter must not mean yes.
        Assert.False(dialog.Confirmed);
    });

    [Fact]
    public Task Window_IsUsableAtItsSmallestSize() => WindowThread.RunAsync(async () =>
    {
        await using var test = new TestHost();
        await PrepareAsync(test, "6-problems");
        var window = new MainWindow(test.Main);
        Assert.Equal((900d, 600d), (window.MinWidth, window.MinHeight));

        FrameworkElement content = await DrawAsync(window, "11-smallest", new Size(900, 600));

        foreach (ButtonBase button in Visible<ButtonBase>(content).Where(b => AutomationProperties.GetAutomationId(b).Contains('.')))
        {
            Rect place = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize));
            Assert.True(place.Right <= 900 - 20 - 16, $"{AutomationProperties.GetAutomationId(button)} ends at {place.Right}.");
        }
    });

    private static async Task PrepareAsync(TestHost test, string state)
    {
        switch (state)
        {
            case "1-empty":
                await test.Main.StartAsync();
                test.WaitFor(() => test.Main.IsEmpty);
                return;
            case "2-installed":
                test.InstallGame("778");
                test.Save("game", title: "Example Game");
                test.Save("other", title: "Other Game");
                await test.StartAsync();
                test.WaitFor(() => test.View.CanPlay && test.View.Cheats.Count == 3);
                return;
            case "3-found":
                await test.StartWithGameAsync();
                return;
            case "4-attaching":
                test.Attach = async ct =>
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return test.Game.Session;
                };
                await test.StartWithGameAsync();
                test.Connect();
                test.WaitFor(() => test.View.CanCancel);
                return;
            case "5-attached":
                await test.StartAttachedAsync();
                test.Cheat("health").IsOn = true;
                test.Cheat("stamina").IsOn = true;
                test.WaitFor(() => test.Cheat("health").IsOn && test.Cheat("stamina").StateText.Length > 0 &&
                                   test.View.Cheats.All(c => c.CanUse));
                return;
            case "6-problems":
                test.Device.Taken.Add(TestHost.F1);
                await test.StartAttachedAsync();
                test.Device.BringToFront(TestHost.ProcessId);
                test.Device.SetNumLock(false);
                test.Cheat("gold").ValueText = "12,5";
                test.Cheat("stamina").Hotkey.ListenCommand.Execute(null);
                test.Game.Memory.BusyCode.Add(TestHost.Code);
                test.Cheat("health").IsOn = true;
                test.WaitFor(() => test.Cheat("health").Message is not null && test.Cheat("health").Hotkey.Warning is not null &&
                                   test.Cheat("gold").Hotkey.Warning is not null);
                return;
            case "7-blocked":
                await test.StartAttachedAsync();
                test.Cheat("health").IsOn = true;
                test.WaitFor(() => test.Cheat("health").IsOn);
                test.Game.Processes.Add("EasyAntiCheat.exe");
                test.Game.CheckAntiCheat();
                test.WaitFor(() => test.View.State == ConnectionState.Blocked);
                return;
            case "8-access-denied":
                test.Attach = _ => throw new ProcessAccessDeniedException(TestHost.ProcessId);
                break;
            case "9-failed":
                test.Attach = _ => throw new ModuleNotFoundException("game.exe");
                break;
        }

        await test.StartWithGameAsync();
        test.Connect();
        test.WaitFor(() => test.View.State is ConnectionState.AccessDenied or ConnectionState.Failed);
    }

    /// <summary>Takes the content out of the window, because a window only gets a size when it is shown.</summary>
    private static async Task<FrameworkElement> DrawAsync(Window window, string name, Size? size = null)
    {
        Size area = size ?? WindowSize;
        var content = (FrameworkElement)window.Content;
        window.Content = null;
        var root = new Border
        {
            Child = content,
            Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)),
            DataContext = window.DataContext,
            Resources = window.Resources, // The templates of the games and cheats.
        };
        TextElementProperties.Copy(window, root);
        root.Measure(area);
        root.Arrange(new Rect(area));
        root.UpdateLayout();
        root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
        root.UpdateLayout();
        if (Environment.GetEnvironmentVariable("SOLOMOD_SCREENSHOTS") is { Length: > 0 } folder)
        {
            await Task.Delay(400); // The switches move slowly.
            var bitmap = new RenderTargetBitmap((int)area.Width, (int)area.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
            using FileStream file = File.Create(Path.Combine(folder, $"{name}.png"));
            encoder.Save(file);
        }

        return root;
    }

    private static IEnumerable<T> Visible<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
            }

            if (child is T match)
            {
                yield return match;
            }

            foreach (T inner in Visible<T>(child))
            {
                yield return inner;
            }
        }
    }

    /// <summary>Everything that the user can operate can be found by tests, and has a name for screen readers.</summary>
    private static void AssertAccessible(FrameworkElement content)
    {
        // Parts of a template, such as the arrows of a scroll bar, belong to their control.
        Control[] controls =
        [
            .. Visible<Control>(content).Where(c => c.TemplatedParent is null or ContentPresenter &&
                c is ButtonBase or TextBoxBase or Slider or Selector),
        ];
        Assert.NotEmpty(controls);
        Assert.All(controls, control =>
        {
            Assert.NotEqual("", AutomationProperties.GetAutomationId(control));
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(control);
            Assert.False(string.IsNullOrWhiteSpace(peer.GetName()), $"{AutomationProperties.GetAutomationId(control)} has no name.");
        });
        Assert.Equal(
            controls.Length, controls.Select(AutomationProperties.GetAutomationId).Distinct().Count());
    }

    private static class TextElementProperties
    {
        public static void Copy(Window from, FrameworkElement to)
        {
            to.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, from.Foreground);
            to.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, from.FontFamily);
            to.SetValue(System.Windows.Documents.TextElement.FontSizeProperty, from.FontSize);
        }
    }

    private sealed class BindingErrors : TraceListener
    {
        public BindingErrors()
        {
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
            PresentationTraceSources.DataBindingSource.Listeners.Add(this);
        }

        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message) => Messages.Add(message ?? "");

        protected override void Dispose(bool disposing)
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(this);
            base.Dispose(disposing);
        }
    }
}
