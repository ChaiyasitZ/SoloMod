using System.Diagnostics;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class GameConnectorIntegrationTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task GameStartsClosesAndStartsAgain()
    {
        var profile = new GameProfile("dummy", "Dummy", "0", null, DummyPaths.ModuleName, DummyPaths.ModuleName, []);
        var options = new SessionOptions(_directory.File("journal.json")) { ProcessNames = new FakeProcessNameSource() };
        var processes = new OwnProcesses();
        await using var connector = new GameConnector(
            profile, options, processes, new ActivityLog(TimeProvider.System), TimeProvider.System);
        connector.Start();

        for (int round = 0; round < 2; round++)
        {
            using DummyGameProcess game = DummyGameProcess.Start();
            processes.Id = game.ProcessId;
            var watch = Stopwatch.StartNew();
            WaitFor(connector, ConnectionState.AwaitingConfirmation, TimeSpan.FromSeconds(2));
            Assert.Null(connector.Cheats);
            await connector.ConfirmSinglePlayerAsync(CancellationToken.None);
            Assert.Equal(ConnectionState.Attached, connector.State);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Attached after {watch.Elapsed}.");

            game.Exit();
            WaitFor(connector, ConnectionState.Waiting, TimeSpan.FromSeconds(2));
        }
    }

    [Fact]
    public void SystemProcessList_FindsByFileName()
    {
        var processes = new SystemProcessList();
        using DummyGameProcess game = DummyGameProcess.Start();

        Assert.Contains(new ProcessEntry(game.ProcessId, HasMainWindow: false), processes.Find("DummyGame.exe"));
        Assert.Contains(new ProcessEntry(game.ProcessId, HasMainWindow: false), processes.Find("dummygame"));
        Assert.Empty(processes.Find("no-such-process.exe"));
    }

    private static void WaitFor(GameConnector connector, ConnectionState state, TimeSpan timeout) =>
        Assert.True(SpinWait.SpinUntil(() => connector.State == state, timeout), $"Still {connector.State}.");

    /// <summary>The real list, without the DummyGames of tests that run at the same time.</summary>
    private sealed class OwnProcesses : IProcessList
    {
        private readonly SystemProcessList _all = new();

        public int Id { get; set; }

        public IReadOnlyList<ProcessEntry> Find(string processName) => [.. _all.Find(processName).Where(p => p.Id == Id)];
    }
}
