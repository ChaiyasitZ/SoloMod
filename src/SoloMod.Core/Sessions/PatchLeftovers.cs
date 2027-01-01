using SoloMod.Core.Profiles;

namespace SoloMod.Core.Sessions;

/// <summary>A cheat whose code could not be taken out of a game that is still running.</summary>
public sealed record PatchLeft(string GameTitle, string CheatId, string CheatName);

/// <summary>
/// Remembers by process which patches are left, whoever made them: an earlier run, or another profile of the same game. A
/// new session would not know about them, so such a game has to be restarted before it can be attached (PRD SR-01).
/// </summary>
internal sealed class PatchLeftovers
{
    private readonly Lock _lock = new();
    private readonly List<(ProcessEntry Process, string CheatId, GameProfile? Profile)> _left = [];

    /// <param name="profile">Null when only the journal knows about the patch.</param>
    public void Add(ProcessEntry process, IEnumerable<string> cheatIds, GameProfile? profile)
    {
        lock (_lock)
        {
            foreach (string id in cheatIds)
            {
                if (!_left.Exists(l => l.CheatId == id && l.Process.IsSameProcess(process)))
                {
                    _left.Add((process, id, profile));
                }
            }
        }
    }

    /// <param name="profile">Gives the names that are not known otherwise.</param>
    public IReadOnlyList<PatchLeft> In(ProcessEntry process, GameProfile profile)
    {
        lock (_lock)
        {
            return
            [
                .. _left.Where(l => l.Process.IsSameProcess(process)).Select(l => (l.CheatId, Profile: l.Profile ?? profile))
                    .Select(l => new PatchLeft(
                        l.Profile.Title, l.CheatId, l.Profile.Cheats.FirstOrDefault(c => c.Id == l.CheatId)?.Name ?? l.CheatId)),
            ];
        }
    }
}
