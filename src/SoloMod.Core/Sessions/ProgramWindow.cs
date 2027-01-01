using System.ComponentModel;
using System.Diagnostics;
using SoloMod.Core.Memory;

namespace SoloMod.Core.Sessions;

public static class ProgramWindow
{
    private const int Restore = 9; // SW_RESTORE

    /// <summary>
    /// Shows the main window of a program that the user has just asked for. Windows only allows this while the calling
    /// program is the one that the user started last.
    /// </summary>
    public static bool TryBringToFront(Process process)
    {
        try
        {
            nint window = process.MainWindowHandle;
            if (window == 0)
            {
                return false;
            }

            if (NativeMethods.IsIconic(window))
            {
                NativeMethods.ShowWindowAsync(window, Restore);
            }

            return NativeMethods.SetForegroundWindow(window);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            return false; // It has just ended, or it has other rights.
        }
    }
}
