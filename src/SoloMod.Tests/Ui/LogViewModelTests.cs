using SoloMod.Core.Diagnostics;
using SoloMod.UI.ViewModels;

namespace SoloMod.Tests.Ui;

[Trait("Category", "Unit")]
public sealed class LogViewModelTests : IAsyncLifetime
{
    private readonly TestHost _test = new();

    private LogViewModel Log => _test.Main.Log;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _test.DisposeAsync();

    [Fact]
    public void ManyLinesAtOnce_AreFewUpdates()
    {
        int updates = 0;
        Log.PropertyChanged += (_, e) => updates += e.PropertyName == nameof(LogViewModel.Lines) ? 1 : 0;

        for (int i = 0; i < 600; i++)
        {
            _test.Host.Log.Write(LogLevel.Info, $"line {i}");
            if (i % 100 == 0)
            {
                _test.Pump();
            }
        }

        _test.WaitFor(() => Log.Lines.Count > 0 && Log.Lines[^1].Text == "line 599");
        Assert.InRange(updates, 1, 10);
        Assert.Equal(500, Log.Lines.Count);
    }

    [Fact]
    public void Lines_AreWrittenBeforeTheWindowExists_AndCanBeCopied()
    {
        _test.Host.Log.Write(LogLevel.Info, "first");
        _test.Host.Log.Write(LogLevel.Error, "second");
        _test.WaitFor(() => Log.Lines.Count == 2);

        Log.CopyCommand.Execute(null);

        string[] lines = _test.Shell.Copied!.Split(Environment.NewLine);
        Assert.EndsWith("first", lines[0]);
        Assert.Contains("Error", lines[1]);
        Assert.EndsWith("second", lines[1]);
        Assert.Matches(@"^\d\d:\d\d:\d\d ", lines[1]);
    }
}
