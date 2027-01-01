namespace SoloMod.Core.Diagnostics;

internal static class AtomicFile
{
    /// <summary>Replaces the file in one step, so a power cut leaves either the old or the new version.</summary>
    public static void Write(string filePath, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        string temporary = filePath + ".tmp";
        using (FileStream stream = File.Create(temporary))
        {
            write(stream);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, filePath, overwrite: true);
    }
}
