using System.ComponentModel;
using System.Diagnostics;

namespace SoloMod.Core.Sessions;

public sealed record ProcessEntry(int Id, bool HasMainWindow);

public interface IProcessList
{
    /// <param name="processName">A file name, with or without ".exe". Case does not matter.</param>
    IReadOnlyList<ProcessEntry> Find(string processName);
}

public sealed class SystemProcessList : IProcessList
{
    private const string Extension = ".exe";

    public IReadOnlyList<ProcessEntry> Find(string processName)
    {
        string name = processName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)
            ? processName[..^Extension.Length]
            : processName;
        Process[] processes = Process.GetProcessesByName(name);
        try
        {
            return [.. processes.Select(p => new ProcessEntry(p.Id, HasMainWindow(p)))];
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static bool HasMainWindow(Process process)
    {
        try
        {
            return process.MainWindowHandle != 0;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            return false; // It has just ended.
        }
    }
}
