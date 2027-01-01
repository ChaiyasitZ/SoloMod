using System.ComponentModel;
using SoloMod.Core.Profiles;
using SoloMod.Core.Steam;

namespace SoloMod.Core.Sessions;

public enum InstallStatus
{
    NotInstalled,
    Installed,
    Running,
}

/// <param name="InstalledVersion">The Steam build ID, or null when Steam does not know the game.</param>
/// <param name="VersionMatches">False only when both versions are known and differ, so the cheats may not fit.</param>
public sealed record CatalogEntry(GameProfile Profile, InstallStatus Status, string? InstalledVersion, bool VersionMatches);

/// <summary>Combines what the profiles, Steam and Windows know about each game.</summary>
public static class GameCatalog
{
    public static IReadOnlyList<CatalogEntry> Build(
        IReadOnlyList<GameProfile> profiles, SteamScan steam, IProcessList processes) =>
    [
        .. profiles.Select(profile =>
        {
            SteamGame? game = steam.Games.FirstOrDefault(g => g.AppId == profile.SteamAppId);
            InstallStatus status = IsRunning(profile, processes) ? InstallStatus.Running
                : game is not null ? InstallStatus.Installed
                : InstallStatus.NotInstalled;
            return new CatalogEntry(
                profile, status, game?.BuildId,
                profile.GameVersion is null || game is null || profile.GameVersion == game.BuildId);
        }),
    ];

    private static bool IsRunning(GameProfile profile, IProcessList processes)
    {
        try
        {
            return processes.Find(profile.ProcessName).Count > 0;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            return false; // The connector reports this problem. The list is still useful without it.
        }
    }
}
