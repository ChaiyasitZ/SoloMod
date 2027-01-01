using System.Globalization;

namespace SoloMod.UI;

/// <summary>Stays on this computer. Nothing is sent anywhere.</summary>
internal static class CrashReport
{
    public static bool TryWrite(string file, Exception crash)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            string version = typeof(CrashReport).Assembly.GetName().Version?.ToString() ?? "";
            File.WriteAllText(file, $"{time}  SoloMod {version}  {Environment.OSVersion}{Environment.NewLine}{crash}{Environment.NewLine}");
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
