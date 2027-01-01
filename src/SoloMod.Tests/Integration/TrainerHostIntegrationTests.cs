using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class TrainerHostIntegrationTests : DummyGameTestBase
{
    private readonly TempDirectory _directory = new();

    public override void Dispose()
    {
        base.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task EveryCheatOn_ThenClose_LeavesTheCodeAsItWas()
    {
        byte[] before = ReadCode();
        TrainerHost host = CreateHost();
        await host.StartAsync(CancellationToken.None);
        GameConnector game = Assert.Single(host.Games).Connector;
        Assert.True(SpinWait.SpinUntil(() => game.State == ConnectionState.AwaitingConfirmation, TimeSpan.FromSeconds(3)));
        await host.ConfirmAsync(game, Game.ProcessId, CancellationToken.None);
        await game.Cheats!.EnableAsync("unlimited_health", null, CancellationToken.None);
        await game.Cheats.EnableAsync("freeze_stamina", null, CancellationToken.None);
        await game.Cheats.SetAsync("set_gold", GameValue.FromInt32(123), CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => Game.Status().Stamina == 100, TimeSpan.FromSeconds(3)));
        Assert.NotEqual(before, ReadCode());

        Assert.Empty(await host.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(before, ReadCode());
        DummyStatus status = Game.Send("damage 10");
        Assert.Equal((90f, 123), (status.Hp, status.Gold));
        Assert.DoesNotContain(host.Log.Entries, e => e.Level == LogLevel.Error);
    }

    /// <summary>What a killed trainer leaves behind.</summary>
    [Fact]
    public async Task PatchInTheJournal_IsUndoneByTheNextStart()
    {
        byte[] before = ReadCode();
        nuint address = DamageCode + 9;
        var patches = new PatchManager(Memory, new PatchJournal(_directory.File("journal.json")));
        patches.Apply("unlimited_health", [new PatchSite(address, Read(address, 5), [0x90, 0x90, 0x90, 0x90, 0x90])]);
        Assert.NotEqual(before, ReadCode());

        TrainerHost host = CreateHost();
        await host.StartAsync(CancellationToken.None);

        Assert.Equal(before, ReadCode());
        Assert.Contains(host.Log.Entries, e => e.Level == LogLevel.Info && e.Message.Contains("unlimited_health"));
        Assert.Empty(await host.CloseAsync());
    }

    private TrainerHost CreateHost() => new(
        new HostOptions(
            _directory.File("."), Path.Combine(DummyGameProcess.FindRepositoryRoot(), "profiles"), SteamDirectory: null)
        {
            ProcessNames = new FakeProcessNameSource(),
        },
        new SingleProcessList { ProcessId = Game.ProcessId }, new FakeHotkeyDevice(), _ => new FakeCheatSounds(), TimeProvider.System);

    private byte[] ReadCode() =>
    [
        .. Memory.GetRegions(Module.BaseAddress, Module.Size).Where(r => r.IsExecutable)
            .SelectMany(r => Read(r.BaseAddress, (int)r.Size)),
    ];
}
