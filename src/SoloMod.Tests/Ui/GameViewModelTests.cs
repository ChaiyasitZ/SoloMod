using SoloMod.Core.Memory;
using SoloMod.Core.Sessions;
using SoloMod.UI.ViewModels;

namespace SoloMod.Tests.Ui;

[Trait("Category", "Unit")]
public sealed class GameViewModelTests : IAsyncLifetime
{
    private readonly TestHost _test = new();

    private GameViewModel View => _test.View;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _test.DisposeAsync();

    [Fact]
    public async Task Installed_CanBePlayed()
    {
        _test.InstallGame();
        await _test.StartAsync();
        _test.WaitFor(() => View.CanPlay);

        AssertButtons("ติดตั้งแล้ว รอเปิดเกม", play: true);
        Assert.Null(View.VersionWarning);
        View.PlayCommand.Execute(null);

        _test.WaitFor(() => _test.Opened.Count == 1);
        Assert.Equal("steam://rungameid/10", _test.Opened[0]);
    }

    [Fact]
    public async Task NotInstalled_HasNoButton()
    {
        await _test.StartAsync();

        AssertButtons("ยังไม่ได้ติดตั้งใน Steam");
    }

    [Fact]
    public async Task AnotherVersion_IsAWarning()
    {
        _test.InstallGame(build: "778");
        await _test.StartAsync();

        Assert.Equal("เวอร์ชันเกมไม่ตรงกับ Profile", View.VersionWarning);
    }

    [Fact]
    public async Task Found_CanBeConnected()
    {
        await _test.StartWithGameAsync();

        AssertButtons("พบเกมแล้ว", connect: "เชื่อมต่อ");
    }

    [Fact]
    public async Task Attaching_CanBeCancelled()
    {
        _test.Attach = async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return _test.Game.Session;
        };
        await _test.StartWithGameAsync();
        _test.Connect();
        _test.WaitFor(() => View.State == ConnectionState.Attaching);
        AssertButtons("กำลังเชื่อมต่อ", cancel: true);

        View.CancelCommand.Execute(null);

        _test.WaitFor(() => View.State == ConnectionState.AwaitingConfirmation);
        AssertButtons("พบเกมแล้ว", connect: "เชื่อมต่อ");
        Assert.Null(View.Problem);
    }

    [Fact]
    public async Task Attached_ThenClosed()
    {
        await _test.StartAttachedAsync();
        AssertButtons("เชื่อมต่อแล้ว");
        Assert.True(View.IsConnected);

        _test.Processes.Run([]);
        _test.Search();

        _test.WaitFor(() => View.State == ConnectionState.Waiting);
        Assert.False(View.IsConnected);
        Assert.All(View.Cheats, c => Assert.False(c.CanUse));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Blocked_TellsWhetherCodeIsLeft(bool withPatch)
    {
        await _test.StartAttachedAsync();
        if (withPatch)
        {
            _test.Cheat("health").IsOn = true;
            _test.WaitFor(() => _test.Cheat("health").IsOn);
        }

        _test.Game.Processes.Add("EasyAntiCheat.exe");
        _test.Game.CheckAntiCheat();

        _test.WaitFor(() => View.State == ConnectionState.Blocked);
        AssertButtons("พบ Anti-Cheat หยุดเขียนทุกอย่างแล้ว ให้ปิดเกม");
        Assert.Equal(withPatch ? "โค้ดที่แก้ยังอยู่ในเกม ต้องเปิดเกมใหม่: Health" : null, View.Problem);
    }

    [Fact]
    public async Task CodeLeftByAnEarlierRun_CannotBeConnected()
    {
        _test.Recovered =
            [(new JournalEntry(TestHost.ProcessId, DateTime.UnixEpoch, "health", 0x1000, "01", "90"), RestoreOutcome.Blocked)];
        _test.Processes.Run([TestHost.ProcessId]);
        await _test.StartAsync();
        _test.Search();

        _test.WaitFor(() => View.State == ConnectionState.AwaitingConfirmation && View.Problem is not null);

        Assert.Equal("โค้ดที่แก้ยังอยู่ในเกม ต้องเปิดเกมใหม่: Health", View.Problem);
        Assert.False(View.CanConnect);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AccessDenied_OffersAdministrator(bool elevated)
    {
        _test.Shell.IsElevated = elevated;
        _test.Attach = _ => throw new ProcessAccessDeniedException(TestHost.ProcessId);
        await _test.StartWithGameAsync();
        _test.Connect();
        _test.WaitFor(() => View.State == ConnectionState.AccessDenied);

        // Trying the same again would not help.
        AssertButtons(elevated ? "Windows ไม่ให้เข้าถึงเกมนี้" : "เกมน่าจะรันเป็น Admin", admin: !elevated);
        if (!elevated)
        {
            View.RestartAsAdministratorCommand.Execute(null);
            Assert.Equal(1, _test.Shell.Restarts);
        }
    }

    [Fact]
    public async Task Failed_CanBeTriedAgain_WithANewQuestion()
    {
        _test.Attach = _ => throw new InvalidOperationException("no module");
        await _test.StartWithGameAsync();
        _test.Connect();
        _test.WaitFor(() => View.State == ConnectionState.Failed);
        AssertButtons("เชื่อมต่อไม่สำเร็จ ดูสาเหตุใน Log", connect: "ลองใหม่");

        _test.Attach = _ => Task.FromResult(_test.Game.Session);
        _test.Connect();

        _test.WaitFor(() => View.State == ConnectionState.Attached);
        Assert.Equal(2, _test.Prompts.Asked);
    }

    [Fact]
    public async Task Declined_NothingIsAttached_AndTheNextTimeIsAskedAgain()
    {
        await _test.StartWithGameAsync();
        View.ConnectCommand.Execute(null);
        _test.WaitFor(() => _test.Prompts.Asked == 1);
        Assert.Equal("Game", _test.Prompts.Title);
        Assert.False(View.CanConnect); // One question at a time.

        _test.Prompts.Answer(false);

        _test.WaitFor(() => View.CanConnect);
        await _test.SettleAsync();
        Assert.Empty(_test.Requests);
        _test.Connect();
        _test.WaitFor(() => View.State == ConnectionState.Attached);
        Assert.Equal(2, _test.Prompts.Asked);
    }

    [Fact]
    public async Task GameRestarted_WhileAsking_TheAnswerDoesNotCount()
    {
        await _test.StartWithGameAsync();
        View.ConnectCommand.Execute(null);
        _test.WaitFor(() => _test.Prompts.Asked == 1);

        _test.Processes.Run([43]);
        _test.Search();

        Assert.True(_test.Prompts.Closed.IsCancellationRequested);
        _test.Prompts.Answer(true);
        await _test.SettleAsync();
        Assert.Empty(_test.Requests);
        Assert.Equal(ConnectionState.AwaitingConfirmation, View.State);
        Assert.True(View.CanConnect);
    }

    [Fact]
    public async Task ProcessOfAnotherProfile_IsExplained()
    {
        _test.Save("game");
        _test.Save("second", title: "Second");
        await _test.StartAttachedAsync();
        _test.Main.SelectedGame = _test.Main.Games.Single(g => g.Title == "Second");
        _test.WaitFor(() => View.CanConnect);

        _test.Connect();

        _test.WaitFor(() => View.Problem is not null);
        Assert.Contains("Profile อื่น", View.Problem);
        Assert.Single(_test.Requests);
    }

    [Fact]
    public async Task Reload_KeepsTheSelectionAndShowsTheNewProfile()
    {
        _test.Save("game");
        _test.Save("zebra", title: "Zebra");
        await _test.StartAsync();
        GameViewModel zebra = _test.Main.Games[1];
        _test.Main.SelectedGame = zebra;
        _test.Save("another", title: "Another");
        _test.Save("zebra", title: "A zebra");
        _test.Delete("game");

        _test.Main.ReloadCommand.Execute(null);

        _test.WaitFor(() => _test.Main.Games.Select(g => g.Title).SequenceEqual(["A zebra", "Another"]));
        Assert.Same(zebra, _test.Main.SelectedGame);
        _test.WaitFor(() => !_test.Main.IsLoading);
    }

    [Fact]
    public async Task SelectedGameRemoved_AnotherOneIsSelected()
    {
        _test.Save("a", title: "A");
        _test.Save("b", title: "B");
        await _test.StartAsync();
        Assert.Equal("A", View.Title);
        _test.Delete("a");

        _test.Main.ReloadCommand.Execute(null);

        _test.WaitFor(() => _test.Main.Games.Count == 1 && _test.Main.ReloadCommand.IsEnabled);
        Assert.Equal("B", View.Title);
        _test.Delete("b");
        _test.Main.ReloadCommand.Execute(null);
        _test.WaitFor(() => _test.Main.Games.Count == 0);
        Assert.Null(_test.Main.SelectedGame);
    }

    /// <summary>WPF only accepts changes on its own thread.</summary>
    [Fact]
    public async Task EveryChange_IsOnTheThreadOfTheWindow()
    {
        await _test.StartWithGameAsync();
        bool pumping = false;
        bool wrong = false;
        View.PropertyChanged += (_, _) => wrong |= !pumping;
        foreach (CheatViewModel cheat in View.Cheats)
        {
            cheat.PropertyChanged += (_, _) => wrong |= !pumping;
        }

        pumping = true;
        View.ConnectCommand.Execute(null);
        _test.WaitFor(() => _test.Prompts.Asked == 1);
        pumping = false;
        _test.Prompts.Answer(true); // Runs the continuation right here, like the dialog does.
        await TestHost.SettleWithoutPumpingAsync();
        Assert.Equal(ConnectionState.AwaitingConfirmation, _test.Host.Games[0].Connector.State); // The answer waits, too.
        pumping = true;
        _test.Pump();
        pumping = false;
        await TestHost.SettleWithoutPumpingAsync();
        Assert.Equal(ConnectionState.Attached, _test.Host.Games[0].Connector.State);
        Assert.False(wrong);
        pumping = true;
        _test.WaitFor(() => View.State == ConnectionState.Attached);
        Assert.False(wrong);
    }

    private void AssertButtons(
        string status, bool play = false, string? connect = null, bool cancel = false, bool admin = false)
    {
        Assert.Equal(status, View.StatusText);
        Assert.Equal((play, connect is not null, cancel, admin), (View.CanPlay, View.CanConnect, View.CanCancel, View.CanRestartAsAdministrator));
        if (connect is not null)
        {
            Assert.Equal(connect, View.ConnectText);
        }
    }
}
