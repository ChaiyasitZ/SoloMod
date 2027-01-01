using System.Diagnostics;

namespace MyTrainer.Core.Safety;

public enum GuardStatus
{
    NotChecked,
    Allowed,
    Blocked,
    CheckFailed,
    Stale,
}

/// <param name="Detection">What was found, or why the check failed.</param>
public sealed record GuardResult(GuardStatus Status, string? Detection);

public interface IProcessNameSource
{
    IReadOnlyList<string> GetProcessNames();
}

public sealed class SystemProcessNameSource : IProcessNameSource
{
    public IReadOnlyList<string> GetProcessNames()
    {
        Process[] processes = Process.GetProcesses();
        try
        {
            return [.. processes.Select(p => p.ProcessName)];
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }
    }
}

/// <summary>Detects anti-cheat software by process and module name. Anything it cannot verify counts as a failure.</summary>
public sealed class AntiCheatGuard(IProcessNameSource source)
{
    private static readonly string[] BlockedPrefixes = ["EasyAntiCheat", "BEService", "BEClient", "FACEIT"];
    private static readonly string[] BlockedNames = ["vgc", "vgtray"];

    public GuardResult Check(IReadOnlyList<string> targetModuleNames)
    {
        IReadOnlyList<string> processNames;
        try
        {
            processNames = source.GetProcessNames();
        }
        catch (Exception error)
        {
            return new GuardResult(GuardStatus.CheckFailed, error.Message);
        }

        if (processNames.Count == 0)
        {
            return new GuardResult(GuardStatus.CheckFailed, "The process list is empty.");
        }

        string? detection = processNames.Concat(targetModuleNames).FirstOrDefault(IsAntiCheat);
        return detection is null
            ? new GuardResult(GuardStatus.Allowed, null)
            : new GuardResult(GuardStatus.Blocked, detection);
    }

    private static bool IsAntiCheat(string fileName)
    {
        string name = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                      fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^4]
            : fileName;
        return BlockedPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) ||
               BlockedNames.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
}
