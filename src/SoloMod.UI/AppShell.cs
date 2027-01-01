using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using SoloMod.Core.Steam;
using SoloMod.UI.ViewModels;
using SoloMod.UI.Views;

namespace SoloMod.UI;

/// <summary>Dialogs, and everything that the program does with Windows.</summary>
/// <param name="close">Closes the program in the normal way.</param>
internal sealed class AppShell(AdminRestart restart, string profileDirectory, Action close) : IUserPrompts, IShell
{
    public const string Title = "SoloMod";

    private bool _restarting;

    /// <summary>The dialogs belong to it. Null until it is shown.</summary>
    public Window? Window { get; set; }

    public bool IsElevated => Elevation.IsElevated;

    public Task<bool> ConfirmSinglePlayerAsync(string gameTitle, CancellationToken closed)
    {
        if (closed.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }

        var dialog = new ConfirmDialog(gameTitle) { Owner = Window };
        using CancellationTokenRegistration registration = closed.Register(() => dialog.Dispatcher.BeginInvoke(dialog.Close));
        dialog.ShowDialog();
        return Task.FromResult(dialog.Confirmed);
    }

    public void ShowProblem(string text)
    {
        if (Window is { IsLoaded: true })
        {
            MessageBox.Show(Window, text, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            MessageBox.Show(text, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public async void RestartAsAdministrator()
    {
        if (_restarting)
        {
            return;
        }

        _restarting = true;
        try
        {
            // Returns only after the user has answered Windows.
            if (await Task.Run(restart.TryStart))
            {
                close();
            }
        }
        catch (Win32Exception error)
        {
            ShowProblem($"เปิดใหม่แบบ Admin ไม่สำเร็จ: {error.Message}");
        }
        finally
        {
            _restarting = false;
        }
    }

    public void OpenProfileFolder()
    {
        try
        {
            Directory.CreateDirectory(profileDirectory);
            using Process? process = Process.Start(new ProcessStartInfo(profileDirectory) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            ShowProblem($"เปิดโฟลเดอร์ไม่สำเร็จ: {error.Message}");
        }
    }

    public void Copy(string text)
    {
        try
        {
            Clipboard.SetDataObject(text, copy: true);
        }
        catch (ExternalException)
        {
            ShowProblem("คัดลอกไม่สำเร็จ เพราะโปรแกรมอื่นกำลังใช้คลิปบอร์ดอยู่ ลองอีกครั้ง");
        }
    }
}
