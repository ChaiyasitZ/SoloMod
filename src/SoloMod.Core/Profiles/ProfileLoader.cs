namespace SoloMod.Core.Profiles;

public sealed record LoadedProfiles(
    IReadOnlyList<GameProfile> Profiles, IReadOnlyList<ProfileMessage> Errors, IReadOnlyList<ProfileMessage> Warnings);

/// <summary>Loads every "*.json" in a folder. A bad file is reported and does not affect the others.</summary>
public sealed class ProfileLoader(string directory)
{
    private const long MaxFileSize = 1024 * 1024;

    /// <summary>Reads the files again on every call. A folder that does not exist is the same as an empty one.</summary>
    public LoadedProfiles Load()
    {
        var profiles = new List<GameProfile>();
        var errors = new List<ProfileMessage>();
        var warnings = new List<ProfileMessage>();
        foreach (FileInfo file in FindFiles(errors))
        {
            ParsedProfile parsed = Read(file);
            errors.AddRange(parsed.Errors);
            warnings.AddRange(parsed.Warnings);
            if (parsed.Profile is not null)
            {
                profiles.Add(parsed.Profile);
            }
        }

        return new LoadedProfiles(
            [.. profiles.OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase)], errors, warnings);
    }

    private static ParsedProfile Read(FileInfo file)
    {
        try
        {
            return file.Length > MaxFileSize
                ? Failed(file.Name, "The file is larger than 1 MB, so it is not a profile.")
                : ProfileParser.Parse(file.Name, File.ReadAllText(file.FullName));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Failed(file.Name, error.Message);
        }
    }

    private static ParsedProfile Failed(string fileName, string text) =>
        new(null, [new ProfileMessage(fileName, "", text)], []);

    private IReadOnlyList<FileInfo> FindFiles(List<ProfileMessage> errors)
    {
        try
        {
            return [.. new DirectoryInfo(directory).GetFiles("*.json").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            errors.Add(new ProfileMessage(directory, "", error.Message));
            return [];
        }
    }
}
