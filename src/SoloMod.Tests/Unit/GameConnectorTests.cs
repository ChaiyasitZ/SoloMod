using System.Collections.Concurrent;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Safety;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;
using static SoloMod.Core.Sessions.ConnectionState;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class GameConnectorTests : IAsyncLifetime
{
    private static readonly GameProfile Profile =
        new("game", "Game", "1", null, "Launcher.exe", FakeGame.ModuleName, []);

    private readonly FakeProcessList _processes = new();
    private readonly FakeTimeProvider _time = new();
    private readonly ActivityLog _log = new(TimeProvider.System);
    private readonly FakeGame _game = new();
    private readonly ConcurrentQueue<ConnectionState> _states = new();
    private readonly ConcurrentQueue<AttachRequest> _requests = new();
    private readonly GameConnector _connector;
    private Func<CancellationToken, Task<TrainerSession>> _attach;

    public GameConnectorTests()
    {
        _attach = _ => Task.FromResult(_game.Session);
        _connector = new GameConnector(Profile, _processes, _log, _time, (request, ct) =>
        {
            Task<TrainerSession> attaching = _attach(ct);
            _requests.Enqueue(request); // Last, because tests wait for it before they look at what _attach did.
            return attaching;
        });
        _connector.StateChanged += _states.Enqueue;
        _connector.Start();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _connector.DisposeAsync();
        await _game.Session.DisposeAsync();
        _game.Dispose();
    }

    [Fact]
    public void NoProcess_Waits()
    {
        NextSearch();

        Assert.Equal(Waiting, _connector.State);
        Assert.Equal("Launcher.exe", _processes.RequestedName);
        Assert.Empty(_states);
    }

    [Fact]
    public async Task Found_AttachesOnlyAfterConfirmation()
    {
        _processes.Run([42]);
        NextSearch();
        NextSearch();
        Assert.Equal(AwaitingConfirmation, _connector.State);
        Assert.Empty(_requests);
        Assert.Null(_connector.Cheats);

        await ConfirmAsync();
        NextSearch();

        Assert.Equal([new AttachRequest(42, FakeGame.ModuleName, SinglePlayerConfirmed: true)], _requests);
        Assert.NotNull(_connector.Cheats);
        Assert.Equal([AwaitingConfirmation, Attaching, Attached], _states);
    }

    [Fact]
    public async Task Confirm_WithNothingToConfirm_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(ConfirmAsync);

        await ConnectAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(ConfirmAsync);

        Assert.Single(_requests);
    }

    public static TheoryData<Exception, ConnectionState> Failures => new()
    {
        { new WriteBlockedException(new GuardResult(GuardStatus.Blocked, "vgc")), Blocked },
        { new WriteBlockedException(new GuardResult(GuardStatus.CheckFailed, "no list")), Failed },
        { new ProcessAccessDeniedException(42), AccessDenied },
        { new ModuleNotFoundException(FakeGame.ModuleName), Failed },
        { new UnsupportedArchitectureException(42), Failed },
    };

    [Theory]
    [MemberData(nameof(Failures), DisableDiscoveryEnumeration = true)]
    public async Task FailedAttach_IsReported_AndCanBeConfirmedAgain(Exception failure, ConnectionState expected)
    {
        _attach = _ => Task.FromException<TrainerSession>(failure);
        _processes.Run([42]);
        NextSearch();

        await ConfirmAsync();
        NextSearch();

        Assert.Equal(expected, _connector.State);
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains(failure.Message));

        _attach = _ => Task.FromResult(_game.Session);
        await ConfirmAsync();
        Assert.Equal(Attached, _connector.State);
    }

    [Theory]
    [MemberData(nameof(Failures), DisableDiscoveryEnumeration = true)]
    public async Task ProcessGone_AfterAFailure_Waits(Exception failure, ConnectionState expected)
    {
        _attach = _ => Task.FromException<TrainerSession>(failure);
        await ConnectAsync();
        Assert.Equal(expected, _connector.State);

        _processes.Run([]);
        NextSearch();

        Assert.Equal(Waiting, _connector.State);
    }

    [Fact]
    public void ProcessGone_BeforeConfirmation_Waits()
    {
        _processes.Run([42]);
        NextSearch();

        _processes.Run([]);
        NextSearch();

        Assert.Equal([AwaitingConfirmation, Waiting], _states);
    }

    [Fact]
    public async Task ProcessGone_WhileAttached_EndsTheSession()
    {
        await ConnectAsync();

        _processes.Run([]);
        NextSearch();

        Assert.Equal(Waiting, _connector.State);
        Assert.Null(_connector.Cheats);
        WaitFor(() => _game.Session.State == SessionState.Closed);
    }

    [Fact]
    public async Task ProcessGone_WhileAttaching_CancelsAndDiscardsTheSession()
    {
        var attached = new TaskCompletionSource<TrainerSession>();
        CancellationToken token = default;
        _attach = ct =>
        {
            token = ct;
            return attached.Task;
        };
        _processes.Run([42]);
        NextSearch();
        Task confirm = ConfirmAsync();
        WaitFor(() => _requests.Count == 1);

        _processes.Run([]);
        NextSearch();
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(Waiting, _connector.State);

        // The attach may have succeeded at the same moment.
        attached.SetResult(_game.Session);
        await confirm;
        Assert.Equal(Waiting, _connector.State);
        Assert.Equal(SessionState.Closed, _game.Session.State);
        Assert.Equal([AwaitingConfirmation, Attaching, Waiting], _states);
    }

    [Fact]
    public async Task RestartBetweenTwoSearches_NeedsANewConfirmation()
    {
        await ConnectAsync();

        _processes.Run([43]);
        NextSearch();

        Assert.Equal(AwaitingConfirmation, _connector.State);
        Assert.Equal([AwaitingConfirmation, Attaching, Attached, Waiting, AwaitingConfirmation], _states);
        Assert.Single(_requests);
        WaitFor(() => _game.Session.State == SessionState.Closed);

        using var second = new FakeGame();
        _attach = _ => Task.FromResult(second.Session);
        await ConfirmAsync();
        Assert.Equal([42, 43], _requests.Select(r => r.ProcessId));
        Assert.Equal(Attached, _connector.State);
    }

    /// <summary>The user saw the question for a process that is gone by now.</summary>
    [Fact]
    public async Task ConfirmationForAnotherProcess_IsRefused()
    {
        Assert.Null(_connector.FoundProcessId);
        _processes.Run([42]);
        NextSearch();
        Assert.Equal(42, _connector.FoundProcessId);
        _processes.Run([43]);
        NextSearch();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _connector.ConfirmSinglePlayerAsync(42, CancellationToken.None));

        Assert.Equal(AwaitingConfirmation, _connector.State);
        Assert.Empty(_requests);
        await _connector.ConfirmSinglePlayerAsync(43, CancellationToken.None);
        Assert.Equal(43, Assert.Single(_requests).ProcessId);
    }

    /// <summary>Windows gives the number of a closed process to a new one.</summary>
    [Fact]
    public async Task SameIdWithAnotherStartTime_IsAnotherProcess()
    {
        var start = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _processes.StartTime = start;
        await ConnectAsync();

        _processes.StartTime = null; // Windows did not tell, so nothing is known to have changed.
        _processes.Run([42]);
        NextSearch();
        Assert.Equal(Attached, _connector.State);

        _processes.StartTime = start.AddSeconds(5);
        _processes.Run([42]);
        NextSearch();
        Assert.Equal(AwaitingConfirmation, _connector.State);
        Assert.Equal([AwaitingConfirmation, Attaching, Attached, Waiting, AwaitingConfirmation], _states);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task EveryConfirmation_IsCleanedUp()
    {
        var tokens = new List<CancellationToken>();
        _attach = async ct =>
        {
            tokens.Add(ct);
            await Task.Delay(Timeout.Infinite, ct);
            return _game.Session;
        };
        _processes.Run([42]);
        NextSearch();
        for (int i = 1; i <= 100; i++)
        {
            using var cancel = new CancellationTokenSource();
            Task confirm = _connector.ConfirmSinglePlayerAsync(_connector.FoundProcessId ?? 0, cancel.Token);
            WaitFor(() => _requests.Count == i);
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => confirm);
        }

        Task last = ConfirmAsync();
        WaitFor(() => _requests.Count == 101);
        _processes.Run([]);
        NextSearch(); // The game was closed, which cancels in another way.
        await last;

        Assert.Equal(101, tokens.Count);
        WaitFor(() => tokens.TrueForAll(IsDisposed));
    }

    [Fact]
    public async Task SeveralProcesses_TheOneWithAWindowIsChosenAndKept()
    {
        _processes.Run([40, 41, 42], withWindow: 41);
        NextSearch();

        _processes.Run([40, 41, 42], withWindow: 42);
        NextSearch();
        await ConfirmAsync();

        Assert.Equal(41, Assert.Single(_requests).ProcessId);
    }

    [Fact]
    public async Task SeveralProcesses_WithoutWindows_TheLowestIdIsChosen()
    {
        _processes.Run([42, 40, 41]);
        NextSearch();
        await ConfirmAsync();

        Assert.Equal(40, Assert.Single(_requests).ProcessId);
    }

    [Fact]
    public async Task FailedSearch_ChangesNothingAndIsLoggedOnce()
    {
        await ConnectAsync();
        _processes.Failure = new InvalidOperationException("no access");

        NextSearch();
        NextSearch();
        Assert.Equal(Attached, _connector.State);
        Assert.Single(_log.Entries, e => e.Message.Contains("no access"));

        _processes.Failure = null;
        _processes.Run([]);
        NextSearch();
        Assert.Equal(Waiting, _connector.State);
    }

    [Fact]
    public async Task AntiCheatAppearsLater_Blocks()
    {
        await ConnectAsync();

        _game.Processes.Add("vgc.exe");
        _game.CheckAntiCheat();

        WaitFor(() => _connector.State == Blocked);
        Assert.Null(_connector.Cheats);
        NextSearch();
        Assert.Equal(Blocked, _connector.State);
    }

    [Fact]
    public async Task SessionSeesTheExitFirst_TheOldProcessIsNotOfferedAgain()
    {
        await ConnectAsync();

        _game.Memory.HasExited = true;
        WaitFor(() => _connector.State == Waiting);
        NextSearch();
        Assert.Equal(Waiting, _connector.State);

        _processes.Run([43]);
        NextSearch();
        Assert.Equal(AwaitingConfirmation, _connector.State);
    }

    [Fact]
    public async Task Cancel_NeedsANewConfirmation()
    {
        using var cancel = new CancellationTokenSource();
        _attach = async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return _game.Session;
        };
        _processes.Run([42]);
        NextSearch();
        Task confirm = _connector.ConfirmSinglePlayerAsync(_connector.FoundProcessId ?? 0, cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => confirm);
        Assert.Equal([AwaitingConfirmation, Attaching, AwaitingConfirmation], _states);
    }

    [Fact]
    public async Task CancelledBeforeAttaching_DoesNotAttach()
    {
        _processes.Run([42]);
        NextSearch();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _connector.ConfirmSinglePlayerAsync(_connector.FoundProcessId ?? 0, new CancellationToken(canceled: true)));

        Assert.Empty(_requests);
        Assert.Equal(AwaitingConfirmation, _connector.State);
    }

    [Fact]
    public async Task CancelledWhileAttachingSucceeds_ClosesTheSession()
    {
        using var cancel = new CancellationTokenSource();
        var attached = new TaskCompletionSource<TrainerSession>();
        _attach = _ => attached.Task;
        _processes.Run([42]);
        NextSearch();
        Task confirm = _connector.ConfirmSinglePlayerAsync(_connector.FoundProcessId ?? 0, cancel.Token);
        WaitFor(() => _requests.Count == 1);

        await cancel.CancelAsync();
        attached.SetResult(_game.Session);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => confirm);
        Assert.Equal(AwaitingConfirmation, _connector.State);
        Assert.Null(_connector.Cheats);
        Assert.Equal(SessionState.Closed, _game.Session.State);
    }

    [Fact]
    public async Task Attach_WithACancelledToken_DoesNotOpenTheProcess() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TrainerSession.AttachAsync(
            new AttachRequest(int.MaxValue, FakeGame.ModuleName, SinglePlayerConfirmed: true),
            new SessionOptions("unused.json") { ProcessNames = new FakeProcessNameSource() },
            new CancellationToken(canceled: true)));

    [Fact]
    public async Task ThrowingHandler_DoesNotStopTheConnector()
    {
        _connector.StateChanged += _ => throw new InvalidOperationException("UI bug");

        await ConnectAsync();
        _processes.Run([]);
        NextSearch();

        Assert.Equal([AwaitingConfirmation, Attaching, Attached, Waiting], _states);
    }

    [Fact]
    public async Task Handler_MayConfirmImmediately()
    {
        Task? confirm = null;
        _connector.StateChanged += state =>
        {
            if (state == AwaitingConfirmation)
            {
                confirm = ConfirmAsync();
            }
        };

        _processes.Run([42]);
        NextSearch();
        await confirm!;

        WaitFor(() => _states.Count == 3);
        Assert.Equal([AwaitingConfirmation, Attaching, Attached], _states);
    }

    [Fact]
    public async Task Close_TellsWhatHappenedToEachPatch()
    {
        const ulong code = FakeGame.Base + 0x100;
        _game.Memory.Poke(code, 1, 2, 3, 4, 5, 6, 7, 8);
        await ConnectAsync();
        foreach ((string id, string pattern, int offset) in new[] { ("first", "01 02 03 04", 0), ("second", "05 06 07 08", 0) })
        {
            await _game.Session.EnablePatchAsync(
                new PatchDefinition(id, FakeGame.ModuleName, AobPattern.Parse(pattern), 1, offset, [(byte)(id == "first" ? 1 : 5)], [0x90]),
                CancellationToken.None);
        }

        _game.Memory.Poke(code + 4, 0xCC); // Something else changed the second one.

        await _connector.DisposeAsync();

        Assert.Single(_log.Entries, e => e.Level == LogLevel.Info && e.Message.Contains("\"first\"") && e.Message.Contains("put back"));
        Assert.Single(_log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("\"second\"") && e.Message.Contains("left alone"));
    }

    [Fact]
    public async Task Dispose_EndsTheSessionAndStopsSearching()
    {
        await ConnectAsync();

        await _connector.DisposeAsync();

        Assert.Equal(SessionState.Closed, _game.Session.State);
        Assert.Null(_connector.Cheats);
        _processes.Run([43]);
        NextSearch();
        Assert.Equal([AwaitingConfirmation, Attaching, Attached, Waiting], _states);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(ConfirmAsync);
    }

    private static bool IsDisposed(CancellationToken token)
    {
        try
        {
            _ = token.WaitHandle;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private static void WaitFor(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)));

    private void NextSearch() => _time.Advance(TimeSpan.FromSeconds(1));

    private Task ConfirmAsync() => _connector.ConfirmSinglePlayerAsync(_connector.FoundProcessId ?? 0, CancellationToken.None);

    private async Task ConnectAsync()
    {
        _processes.Run([42]);
        NextSearch();
        await ConfirmAsync();
    }
}
