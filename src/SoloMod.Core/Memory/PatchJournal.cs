using System.Text.Json;

namespace SoloMod.Core.Memory;

public sealed record JournalEntry(
    int ProcessId, DateTime ProcessStartTimeUtc, string CheatId, ulong Address, string OriginalHex, string ReplacementHex);

/// <summary>
/// Remembers on disk which code is patched, so that patches can be undone after the trainer itself crashed.
/// </summary>
public sealed class PatchJournal(string filePath)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>Shared, because every attached game has its own journal object for the same file.</summary>
    private static readonly Lock FileLock = new();

    /// <summary>A damaged file is renamed to "*.corrupt" and treated as empty, because its addresses cannot be trusted.</summary>
    public IReadOnlyList<JournalEntry> Load()
    {
        lock (FileLock)
        {
            if (!File.Exists(filePath))
            {
                return [];
            }

            try
            {
                List<JournalEntry?>? entries = JsonSerializer.Deserialize<List<JournalEntry?>>(File.ReadAllBytes(filePath), Options);
                if (entries is not null && entries.TrueForAll(IsValid))
                {
                    return entries!;
                }
            }
            catch (JsonException)
            {
            }

            File.Move(filePath, filePath + ".corrupt", overwrite: true);
            return [];
        }
    }

    public void Add(IReadOnlyList<JournalEntry> entries)
    {
        lock (FileLock)
        {
            Save([.. Load(), .. entries]);
        }
    }

    public void Remove(int processId, DateTime processStartTimeUtc, string cheatId)
    {
        lock (FileLock)
        {
            Save([.. Load().Where(e =>
                e.ProcessId != processId || e.ProcessStartTimeUtc != processStartTimeUtc || e.CheatId != cheatId)]);
        }
    }

    private static bool IsValid(JournalEntry? entry)
    {
        try
        {
            return entry is not null &&
                   Convert.FromHexString(entry.OriginalHex).Length is > 0 and var length &&
                   Convert.FromHexString(entry.ReplacementHex).Length == length;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Replaces the file in one step, so a power cut leaves either the old or the new version.</summary>
    private void Save(IReadOnlyList<JournalEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        string temporary = filePath + ".tmp";
        using (FileStream stream = File.Create(temporary))
        {
            JsonSerializer.Serialize(stream, entries, Options);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, filePath, overwrite: true);
    }
}
