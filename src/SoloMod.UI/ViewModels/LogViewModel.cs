using System.Globalization;
using SoloMod.Core.Diagnostics;

namespace SoloMod.UI.ViewModels;

public sealed record LogLine(string Time, LogLevel Level, string Text)
{
    public override string ToString() => $"{Time} {Level}: {Text}";
}

public sealed class LogViewModel : ViewModel
{
    private IReadOnlyList<LogLine> _lines = [];

    internal LogViewModel(Services services)
    {
        ActivityLog log = services.Host.Log;
        var feed = new Feed<IReadOnlyList<LogLine>>(
            () => [.. log.Entries.Select(Format)], lines => Lines = lines, services.Post);
        log.Written += _ => feed.Request();
        feed.Request();
        CopyCommand = new Command(() => services.Shell.Copy(string.Join(Environment.NewLine, Lines)));
    }

    /// <summary>Oldest first. Replaced as a whole, which is cheaper for the window than hundreds of single changes.</summary>
    public IReadOnlyList<LogLine> Lines
    {
        get => _lines;
        private set => Set(ref _lines, value);
    }

    public Command CopyCommand { get; }

    private static LogLine Format(LogEntry entry) => new(
        entry.Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), entry.Level, entry.Message);
}
