using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SoloMod.Core.Hotkeys;
using SoloMod.UI.ViewModels;
using Wpf.Ui.Controls;

namespace SoloMod.UI;

/// <summary>Only passes on what the view models cannot see, such as keys and where the focus is.</summary>
public partial class MainWindow : FluentWindow
{
    private bool _followLog = true;

    public MainWindow(MainViewModel main)
    {
        DataContext = main;
        InitializeComponent();
    }

    private static HotkeyModifiers Modifiers
    {
        get
        {
            ModifierKeys keys = Keyboard.Modifiers;
            return (keys.HasFlag(ModifierKeys.Control) ? HotkeyModifiers.Control : 0) |
                   (keys.HasFlag(ModifierKeys.Alt) ? HotkeyModifiers.Alt : 0) |
                   (keys.HasFlag(ModifierKeys.Shift) ? HotkeyModifiers.Shift : 0);
        }
    }

    private static T? DataOf<T>(object sender)
        where T : class => (sender as FrameworkElement)?.DataContext as T;

    private void OnValueDone(object sender, RoutedEventArgs e) => DataOf<CheatViewModel>(sender)?.CommitValue();

    private void OnValueKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            DataOf<CheatViewModel>(sender)?.CommitValue();
            e.Handled = true;
        }
    }

    private void OnHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key switch
        {
            Key.System => e.SystemKey, // F10, and everything together with Alt.
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };
        e.Handled = DataOf<HotkeyViewModel>(sender)?.HandleKey(Modifiers, KeyInterop.VirtualKeyFromKey(key)) == true;
    }

    private void OnHotkeyLostFocus(object sender, KeyboardFocusChangedEventArgs e) => DataOf<HotkeyViewModel>(sender)?.Cancel();

    /// <summary>Follows the newest line, unless the user has scrolled up to read.</summary>
    private void OnLogScrolled(object sender, ScrollChangedEventArgs e)
    {
        var viewer = (ScrollViewer)e.OriginalSource;
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
        {
            _followLog = viewer.VerticalOffset >= viewer.ScrollableHeight - 1;
        }
        else if (_followLog)
        {
            viewer.ScrollToEnd();
        }
    }
}
