using System.Windows;
using Wpf.Ui.Controls;

namespace SoloMod.UI.Views;

/// <summary>Asked before every connection. There is deliberately no way to remember the answer (PRD SR-02).</summary>
public partial class ConfirmDialog : FluentWindow
{
    public ConfirmDialog(string gameTitle)
    {
        InitializeComponent();
        GameTitle.Text = gameTitle;
    }

    /// <summary>False when the dialog was closed in any other way than with yes.</summary>
    public bool Confirmed { get; private set; }

    private void OnYes(object sender, RoutedEventArgs e)
    {
        Confirmed = true;
        Close();
    }
}
