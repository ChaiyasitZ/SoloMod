using System.ComponentModel;
using MyTrainer.Core.Safety;

namespace MyTrainer.Core.Memory;

/// <summary>Undoes patches that an earlier run of the trainer left behind in a game that is still running.</summary>
public static class CrashRecovery
{
    /// <summary>Call this once when the trainer starts. Games with anti-cheat are left alone.</summary>
    public static IReadOnlyList<(JournalEntry Entry, RestoreOutcome Outcome)> Recover(
        PatchJournal journal, IProcessNameSource processNames) =>
        Recover(journal, processId => OpenGuarded(processId, processNames));

    /// <param name="open">Opens a process, or returns null when it no longer exists. The result is disposed here.</param>
    internal static IReadOnlyList<(JournalEntry Entry, RestoreOutcome Outcome)> Recover(
        PatchJournal journal, Func<int, IProcessMemory?> open)
    {
        var results = new List<(JournalEntry Entry, RestoreOutcome Outcome)>();
        foreach (var process in journal.Load().GroupBy(e => (e.ProcessId, e.ProcessStartTimeUtc)))
        {
            List<(JournalEntry Entry, RestoreOutcome Outcome)> outcomes = RecoverProcess([.. process], open);
            results.AddRange(outcomes);
            foreach (var cheat in outcomes.GroupBy(o => o.Entry.CheatId))
            {
                if (cheat.All(o => PatchManager.IsFinal(o.Outcome)))
                {
                    journal.Remove(process.Key.ProcessId, process.Key.ProcessStartTimeUtc, cheat.Key);
                }
            }
        }

        return results;
    }

    private static ProcessMemory OpenGuarded(int processId, IProcessNameSource processNames)
    {
        ProcessMemory? memory = null;
        AntiCheatMonitor monitor = AntiCheatMonitor.ForProcess(processNames, () => memory);
        monitor.CheckNowAndEnsureAllowed();
        memory = ProcessMemory.Open(processId, monitor);
        monitor.CheckNow(); // If this is not clean, the gate stays closed and the outcome is Blocked.
        return memory;
    }

    private static List<(JournalEntry Entry, RestoreOutcome Outcome)> RecoverProcess(
        List<JournalEntry> entries, Func<int, IProcessMemory?> open)
    {
        IProcessMemory? memory;
        try
        {
            memory = open(entries[0].ProcessId);
        }
        catch (Exception error) when (error is ProcessNotFoundException or UnsupportedArchitectureException)
        {
            memory = null; // Gone, or the PID now belongs to a program that never was a supported game.
        }
        catch (Exception error) when (error is ProcessAccessDeniedException or WriteBlockedException)
        {
            return SameOutcome(entries, RestoreOutcome.Blocked);
        }
        catch (Win32Exception)
        {
            return SameOutcome(entries, RestoreOutcome.Failed);
        }

        using (memory)
        {
            // A different start time means that Windows gave the PID to another process.
            if (memory is null || memory.StartTimeUtc != entries[0].ProcessStartTimeUtc || memory.HasExited)
            {
                return SameOutcome(entries, RestoreOutcome.TargetExited);
            }

            return entries.ConvertAll(e => (e, PatchManager.RestoreSite(memory, new PatchSite(
                (nuint)e.Address, Convert.FromHexString(e.OriginalHex), Convert.FromHexString(e.ReplacementHex)))));
        }
    }

    private static List<(JournalEntry Entry, RestoreOutcome Outcome)> SameOutcome(
        List<JournalEntry> entries, RestoreOutcome outcome) => entries.ConvertAll(e => (e, outcome));
}
