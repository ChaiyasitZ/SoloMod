using SoloMod.Core.Diagnostics;
using SoloMod.UI;

namespace SoloMod.Tests.Ui;

[Trait("Category", "Unit")]
public sealed class AppLifecycleTests
{
    [Fact]
    public void SecondInstance_IsRefusedUntilTheFirstHasEnded()
    {
        string name = $@"Local\SoloMod-test-{Guid.NewGuid()}";
        SingleInstance? first = SingleInstance.TryAcquire(name);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(name));
        Assert.Null(SingleInstance.TryAcquire(name)); // The refused one leaves nothing behind.

        first.Dispose();

        using SingleInstance? next = SingleInstance.TryAcquire(name);
        Assert.NotNull(next);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(12, null, "--wait-for", "12")]
    [InlineData(null, @"C:\some folder", "--data", @"C:\some folder")]
    [InlineData(12, "x", "--data", "x", "--wait-for", "12")]
    public void CommandLine(int? waitFor, string? data, params string[] arguments)
    {
        Assert.True(StartOptions.TryParse(arguments, out StartOptions options, out _));

        Assert.Equal(new StartOptions(waitFor, data), options);
    }

    [Theory]
    [InlineData("--unknown")]
    [InlineData("--wait-for")]
    [InlineData("--wait-for", "x")]
    [InlineData("--wait-for", "-1")]
    [InlineData("--data")]
    [InlineData("--data", "")]
    [InlineData("game.json")]
    [InlineData("--data", "a", "--data", "b")]
    public void UnknownCommandLine_IsRefusedWithAReason(params string[] arguments)
    {
        Assert.False(StartOptions.TryParse(arguments, out _, out string error));

        Assert.Contains(arguments[0], error);
    }

    /// <summary>Windows is shutting down, or the program has crashed: the thread of the window does nothing any more.</summary>
    [Fact]
    public async Task CloseGames_DoesNotNeedTheWindow()
    {
        await using var test = new TestHost();
        await test.StartAttachedAsync();
        test.Cheat("health").IsOn = true;
        test.WaitFor(() => test.Cheat("health").IsOn);
        test.Cheat("gold").ValueText = "9";
        test.Cheat("gold").CommitValue();

        await Task.Run(test.Main.CloseGamesAsync).WaitAsync(TimeSpan.FromSeconds(4));

        Assert.Equal(1, test.Game.Memory.Peek(TestHost.Code, 1)[0]);
        Assert.Contains("\"9\"", File.ReadAllText(test.SettingsPath));
    }

    [Fact]
    public async Task Close_NamesTheCheatsThatAreStillInTheGame()
    {
        await using var test = new TestHost();
        test.Save("alpha", title: "Alpha", cheats: TestHost.Cheats.Replace("Health", "God mode", StringComparison.Ordinal));
        test.Save("game");
        await test.StartWithGameAsync();
        test.Main.SelectedGame = test.Main.Games.Single(g => g.Title == "Game");
        test.WaitFor(() => test.View.CanConnect);
        test.Connect();
        test.WaitFor(() => test.Cheat("health").CanUse);
        test.Cheat("health").IsOn = true;
        test.WaitFor(() => test.Cheat("health").IsOn);
        test.Game.Memory.BusyCode.Add(TestHost.Code);

        Task<IReadOnlyList<string>> close = test.Main.CloseAsync();

        Assert.True(test.Main.IsClosing);
        Assert.False(test.Main.ReloadCommand.IsEnabled);
        Assert.Equal(["Game: Health"], await close.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void CrashReport_TellsWhatHappened()
    {
        using var directory = new Harness.TempDirectory();
        string file = directory.File(Path.Combine("new folder", "crash.txt"));

        Assert.True(CrashReport.TryWrite(file, new InvalidOperationException("outer", new IOException("inner"))));

        string text = File.ReadAllText(file);
        Assert.Contains("outer", text);
        Assert.Contains("inner", text);
        Assert.False(CrashReport.TryWrite(directory.File("."), new IOException())); // A crash during a crash helps nobody.
    }
}
