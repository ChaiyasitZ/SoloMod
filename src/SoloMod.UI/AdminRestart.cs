using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace SoloMod.UI;

/// <summary>Starts this program once more as administrator. The caller closes this one after that succeeded.</summary>
/// <param name="dataDirectory">The folder from the command line, or null for the normal one.</param>
internal sealed class AdminRestart(Func<ProcessStartInfo, Process?> start, string? dataDirectory)
{
    private const int CancelledByUser = 1223; // ERROR_CANCELLED

    /// <summary>Returns false when the user says no to Windows. Nothing has changed then.</summary>
    /// <exception cref="Win32Exception">Windows could not start it.</exception>
    public bool TryStart()
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        info.ArgumentList.Add("--wait-for");
        info.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        if (dataDirectory is not null)
        {
            info.ArgumentList.Add("--data");
            info.ArgumentList.Add(Path.GetFullPath(dataDirectory));
        }

        try
        {
            using Process? process = start(info);
            return true;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == CancelledByUser)
        {
            return false;
        }
    }
}
