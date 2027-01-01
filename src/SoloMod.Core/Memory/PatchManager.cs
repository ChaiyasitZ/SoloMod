using System.ComponentModel;

namespace SoloMod.Core.Memory;

public sealed record PatchSite(nuint Address, byte[] Original, byte[] Replacement);

/// <summary>Ordered by severity: a patch with several sites reports the highest value.</summary>
public enum RestoreOutcome
{
    NotApplied,
    AlreadyOriginal,
    Restored,

    /// <summary>Something else changed the code, so it was left alone.</summary>
    Conflict,
    TargetExited,

    /// <summary>The code could not be written right now. The patch is still tracked and can be retried.</summary>
    Failed,

    /// <summary>The anti-cheat gate is closed. The patch is still tracked, but must not be touched.</summary>
    Blocked,
}

/// <summary>Applies code patches as a whole, and takes them back only where the patch is still in place.</summary>
public sealed class PatchManager(IProcessMemory memory, PatchJournal journal)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, IReadOnlyList<PatchSite>> _active = [];

    /// <summary>The cheats whose patches are in the game right now.</summary>
    public IReadOnlyList<string> ActiveIds
    {
        get
        {
            lock (_lock)
            {
                return [.. _active.Keys];
            }
        }
    }

    public void Apply(string cheatId, IReadOnlyList<PatchSite> sites)
    {
        lock (_lock)
        {
            if (sites.Count == 0 || sites.Any(s => s.Original.Length == 0 || s.Original.Length != s.Replacement.Length))
            {
                throw new ArgumentException("Original and replacement code must have the same, non-zero length.", nameof(sites));
            }

            EnsureNoConflict(cheatId, sites);

            // On disk first: if the trainer dies right after writing the code, the next run can undo it.
            journal.Add([.. sites.Select(s => new JournalEntry(
                memory.ProcessId, memory.StartTimeUtc, cheatId, s.Address,
                Convert.ToHexString(s.Original), Convert.ToHexString(s.Replacement)))]);
            _active.Add(cheatId, sites);
            try
            {
                foreach (PatchSite site in sites)
                {
                    memory.WriteCode(site.Address, site.Original, site.Replacement);
                }
            }
            catch
            {
                Restore(cheatId);
                throw;
            }
        }
    }

    public RestoreOutcome Restore(string cheatId)
    {
        lock (_lock)
        {
            if (!_active.TryGetValue(cheatId, out IReadOnlyList<PatchSite>? sites))
            {
                return RestoreOutcome.NotApplied;
            }

            RestoreOutcome outcome = sites.Max(site => RestoreSite(memory, site));
            if (IsFinal(outcome))
            {
                _active.Remove(cheatId);
                ForgetEntry(cheatId);
            }

            return outcome;
        }
    }

    public IReadOnlyDictionary<string, RestoreOutcome> RestoreAll()
    {
        lock (_lock)
        {
            return _active.Keys.ToList().ToDictionary(id => id, Restore);
        }
    }

    /// <summary>False when the patch is still in the game and has to stay in the journal.</summary>
    internal static bool IsFinal(RestoreOutcome outcome) => outcome is not (RestoreOutcome.Failed or RestoreOutcome.Blocked);

    internal static RestoreOutcome RestoreSite(IProcessMemory memory, PatchSite site)
    {
        byte[] current = new byte[site.Original.Length];
        if (!memory.TryRead(site.Address, current))
        {
            return ExplainUnreadable(memory);
        }

        if (current.AsSpan().SequenceEqual(site.Original))
        {
            return RestoreOutcome.AlreadyOriginal;
        }

        try
        {
            memory.WriteCode(site.Address, site.Replacement, site.Original);
            return RestoreOutcome.Restored;
        }
        catch (WriteBlockedException)
        {
            return RestoreOutcome.Blocked;
        }
        catch (CodeMismatchException)
        {
            return RestoreOutcome.Conflict;
        }
        catch (Exception error) when (error is CodeBusyException or Win32Exception or InvalidOperationException)
        {
            // Only code that is really gone may be forgotten. Anything else is tried again.
            return memory.TryRead(site.Address, current) ? RestoreOutcome.Failed : ExplainUnreadable(memory);
        }
    }

    /// <summary>
    /// A closing game loses its memory shortly before Windows reports the exit, and then its modules cannot be listed
    /// either. If they can, only the module with the patch was unloaded.
    /// </summary>
    private static RestoreOutcome ExplainUnreadable(IProcessMemory memory) =>
        memory.HasExited || memory.GetModules().Count == 0 ? RestoreOutcome.TargetExited : RestoreOutcome.Conflict;

    private static bool Overlaps(PatchSite a, PatchSite b) =>
        a.Address < b.Address + (nuint)b.Original.Length && b.Address < a.Address + (nuint)a.Original.Length;

    private void EnsureNoConflict(string cheatId, IReadOnlyList<PatchSite> sites)
    {
        if (_active.ContainsKey(cheatId))
        {
            throw new PatchConflictException($"Cheat '{cheatId}' is already active.");
        }

        for (int i = 0; i < sites.Count; i++)
        {
            if (sites.Take(i).Any(other => Overlaps(sites[i], other)))
            {
                throw new PatchConflictException($"Cheat '{cheatId}' patches the same code twice.");
            }

            foreach ((string activeId, IReadOnlyList<PatchSite> activeSites) in _active)
            {
                if (activeSites.Any(other => Overlaps(sites[i], other)))
                {
                    throw new PatchConflictException($"Cheat '{cheatId}' changes the same code as '{activeId}'.");
                }
            }
        }
    }

    private void ForgetEntry(string cheatId)
    {
        try
        {
            journal.Remove(memory.ProcessId, memory.StartTimeUtc, cheatId);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Harmless: recovery compares the code before writing and will find nothing to undo.
        }
    }
}
