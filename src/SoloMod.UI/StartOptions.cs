using System.Globalization;

namespace SoloMod.UI;

/// <summary>The command line.</summary>
/// <param name="WaitFor">A process that has to end first, which is this program before it restarted as administrator.</param>
/// <param name="DataDirectory">Used instead of the normal folder, so that tests do not touch the settings of the user.</param>
internal sealed record StartOptions(int? WaitFor, string? DataDirectory)
{
    public static bool TryParse(IReadOnlyList<string> arguments, out StartOptions options, out string error)
    {
        options = new StartOptions(null, null);
        error = "";
        for (int i = 0; i < arguments.Count; i += 2)
        {
            string name = arguments[i];
            string? value = i + 1 < arguments.Count ? arguments[i + 1] : null;
            if (name == "--wait-for" && options.WaitFor is null &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int processId))
            {
                options = options with { WaitFor = processId };
            }
            else if (name == "--data" && options.DataDirectory is null && !string.IsNullOrWhiteSpace(value))
            {
                options = options with { DataDirectory = value };
            }
            else
            {
                error = $"ไม่รู้จักคำสั่งเปิดโปรแกรม \"{string.Join(' ', name, value).TrimEnd()}\"\n\nใช้ได้เฉพาะ --data <โฟลเดอร์>";
                return false;
            }
        }

        return true;
    }
}
