using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using SoloMod.Core.Diagnostics;

namespace SoloMod.Core.Steam;

public static class Elevation
{
    /// <summary>True when this program runs as administrator.</summary>
    public static bool IsElevated { get; } = Read();

    private static bool Read()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

/// <summary>Starts games through Steam, always with the normal rights of the user.</summary>
public sealed class GameLauncher
{
    private readonly ActivityLog _log;
    private readonly Func<bool> _isElevated;
    private readonly Action<string> _open;
    private readonly Action<string> _openThroughDesktop;

    public GameLauncher(ActivityLog log)
        : this(log, () => Elevation.IsElevated, Open, target => OpenThroughDesktop(target, ""))
    {
    }

    internal GameLauncher(ActivityLog log, Func<bool> isElevated, Action<string> open, Action<string> openThroughDesktop)
    {
        _log = log;
        _isElevated = isElevated;
        _open = open;
        _openThroughDesktop = openThroughDesktop;
    }

    /// <summary>"0" stands for a game that is not from Steam.</summary>
    public static bool IsSteamGame(string steamAppId) =>
        steamAppId.All(char.IsAsciiDigit) && steamAppId.Any(c => c != '0');

    /// <summary>Can take a moment, so do not call this on the thread of a window.</summary>
    /// <returns>False when it could not be started. The reason is in the log.</returns>
    public bool LaunchSteamGame(string steamAppId)
    {
        // Only digits, so that a profile cannot turn this into another Steam command.
        if (!IsSteamGame(steamAppId))
        {
            _log.Write(LogLevel.Error, $"\"{steamAppId}\" is not the number of a Steam game.");
            return false;
        }

        string target = $"steam://rungameid/{steamAppId}";
        try
        {
            if (_isElevated())
            {
                _openThroughDesktop(target);
            }
            else
            {
                _open(target);
            }

            return true;
        }
        catch (Exception error) when (error is ExternalException or InvalidOperationException)
        {
            _log.Write(LogLevel.Error, $"Steam could not be asked to start the game: {error.Message}");
            return false;
        }
    }

    /// <summary>
    /// Lets the desktop, which has the normal rights of the user, open something. This way it does not inherit
    /// administrator rights from this program.
    /// </summary>
    /// <exception cref="InvalidOperationException">Explorer is not running.</exception>
    internal static void OpenThroughDesktop(string target, string arguments, bool hidden = false)
    {
        const int desktop = 8; // SWC_DESKTOP
        const int needDispatch = 1; // SWFO_NEEDDISPATCH
        const int normalWindow = 1; // SW_SHOWNORMAL

        Type type = Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            int window = 0;
            dynamic? view = shell.Windows().FindWindowSW(Missing.Value, Missing.Value, desktop, ref window, needDispatch);
            if (view is null)
            {
                throw new InvalidOperationException("The Windows desktop is not running.");
            }

            view.Document.Application.ShellExecute(target, arguments, "", "open", hidden ? 0 : normalWindow);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static void Open(string target)
    {
        using Process? process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }
}
