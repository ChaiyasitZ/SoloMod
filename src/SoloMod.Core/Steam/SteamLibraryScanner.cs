using System.Globalization;
using System.Security;
using Microsoft.Win32;

namespace SoloMod.Core.Steam;

public sealed record SteamGame(string AppId, string Name, string InstallDirectory, string BuildId);

/// <param name="Problems">What could not be read. The games from everywhere else are still listed.</param>
public sealed record SteamScan(IReadOnlyList<SteamGame> Games, IReadOnlyList<string> Problems);

/// <summary>Finds installed Steam games. Only reads, and never touches the account data in the manifests.</summary>
public static class SteamLibraryScanner
{
    private const int FullyInstalled = 4;

    /// <summary>Returns null when Steam is not installed for this user.</summary>
    public static string? FindSteamDirectory()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        }
        catch (Exception error) when (error is IOException or SecurityException)
        {
            return null;
        }
    }

    public static SteamScan Scan(string? steamDirectory)
    {
        if (string.IsNullOrWhiteSpace(steamDirectory))
        {
            return new SteamScan([], ["Steam was not found on this computer."]);
        }

        var games = new List<SteamGame>();
        var problems = new List<string>();
        foreach (string library in FindLibraries(steamDirectory, problems))
        {
            foreach (string manifest in FindManifests(library, problems))
            {
                // The same game in two libraries is a leftover. Steam uses the first one.
                if (Try(manifest, problems, () => ReadGame(library, manifest)) is { } game &&
                    games.TrueForAll(g => g.AppId != game.AppId))
                {
                    games.Add(game);
                }
            }
        }

        return new SteamScan(games, problems);
    }

    /// <summary>The main folder comes first and is scanned even when the list of libraries is damaged.</summary>
    private static IEnumerable<string> FindLibraries(string steamDirectory, List<string> problems)
    {
        string list = Path.Combine(steamDirectory, "steamapps", "libraryfolders.vdf");
        List<VdfNode> entries = Try(list, problems, () => ReadLibraries(list)) ?? [];
        IEnumerable<string> libraries = entries
            .Select(e => Try(list, problems, () => Normalize(e.Value ?? Text(e, "path")))).OfType<string>().ToList();
        return libraries.Prepend(Normalize(steamDirectory)).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static List<VdfNode> ReadLibraries(string file)
    {
        // Each library has a number as its name. Old versions store the path directly, newer ones in a group.
        return
        [
            .. Child(VdfParser.Parse(File.ReadAllText(file)), "libraryfolders").Children
                .Where(c => c.Key.All(char.IsAsciiDigit))
                .Select(c => c.Value),
        ];
    }

    private static IReadOnlyList<string> FindManifests(string library, List<string> problems)
    {
        string apps = Path.Combine(library, "steamapps");
        return Try(apps, problems, () => Directory.GetFiles(apps, "appmanifest_*.acf")) ?? [];
    }

    /// <summary>Returns null while the game is not completely installed.</summary>
    private static SteamGame? ReadGame(string library, string manifest)
    {
        VdfNode state = Child(VdfParser.Parse(File.ReadAllText(manifest)), "AppState");
        int flags = int.Parse(Text(state, "StateFlags"), CultureInfo.InvariantCulture);
        return (flags & FullyInstalled) == 0
            ? null
            : new SteamGame(
                Text(state, "appid"), Text(state, "name"),
                Path.Combine(library, "steamapps", "common", Text(state, "installdir")), Text(state, "buildid"));
    }

    private static VdfNode Child(VdfNode node, string name) =>
        node.Children.TryGetValue(name, out VdfNode? child) ? child : throw new FormatException($"\"{name}\" is missing.");

    private static string Text(VdfNode node, string name) =>
        Child(node, name).Value ?? throw new FormatException($"\"{name}\" has no value.");

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static T? Try<T>(string path, List<string> problems, Func<T?> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or OverflowException or ArgumentException)
        {
            problems.Add($"{path}: {error.Message}");
            return null;
        }
    }
}
