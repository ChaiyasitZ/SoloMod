using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class CheatRunnerIntegrationTests : DummyGameTestBase, IAsyncLifetime
{
    private readonly TempDirectory _directory = new();
    private readonly ActivityLog _log = new(TimeProvider.System);
    private TrainerSession _session = null!;
    private CheatRunner _cheats = null!;

    public async Task InitializeAsync()
    {
        _session = await TrainerSession.AttachAsync(
            new AttachRequest(Game.ProcessId, DummyPaths.ModuleName, SinglePlayerConfirmed: true),
            new SessionOptions(_directory.File("journal.json")) { ProcessNames = new FakeProcessNameSource() },
            CancellationToken.None);
        _cheats = new CheatRunner(_session, CreateProfile(), _log);
    }

    public async Task DisposeAsync()
    {
        await _session.DisposeAsync();
        _directory.Dispose();
    }

    [Fact]
    public async Task Patch_TogglesDamage()
    {
        await EnableAsync("no_damage");
        await EnableAsync("no_damage");
        Assert.Equal(["no_damage"], _cheats.ActiveCheats);
        Assert.Equal(100f, Game.Send("damage 10").Hp);

        Assert.True(_cheats.Disable("no_damage"));
        Assert.True(_cheats.Disable("no_damage"));
        Assert.Equal(90f, Game.Send("damage 10").Hp);
        Assert.Equal(2, _log.Entries.Count);
    }

    [Fact]
    public async Task Set_WritesOnce()
    {
        Assert.Equal(PointerStatus.Ok, await SetAsync("set_gold", 4321));

        Assert.Equal(4321, Game.Status().Gold);
        Assert.Empty(_cheats.ActiveCheats);
        Assert.Single(_log.Entries);
    }

    [Fact]
    public async Task Set_OutsideTheRange_ChangesNothing()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => SetAsync("set_gold", 10000));

        Assert.Equal(500, Game.Status().Gold);
        Assert.Equal(LogLevel.Error, Assert.Single(_log.Entries).Level);
    }

    [Fact]
    public async Task Freeze_ThroughAPattern_CanBeChangedAndStopped()
    {
        await EnableAsync("freeze_stamina");
        WaitFor(() => Game.Status().Stamina == 80);

        await _cheats.EnableAsync("freeze_stamina", GameValue.FromDouble(33), CancellationToken.None);
        WaitFor(() => Game.Status().Stamina == 33);
        Assert.Equal(["freeze_stamina"], _cheats.ActiveCheats);

        Assert.True(_cheats.Disable("freeze_stamina"));
        nuint stamina = PointerResolver.Resolve(Memory, Info.ModuleBase, Paths.Stamina).Address;
        Assert.True(Memory.TryWrite(stamina, GameValue.FromDouble(12).ToBytes()));
        await Task.Delay(200);
        Assert.Equal(12, Game.Status().Stamina);
    }

    [Fact]
    public async Task DisableAll_TurnsEverythingOff()
    {
        await EnableAsync("no_damage");
        await EnableAsync("freeze_stamina");
        await EnableAsync("freeze_gold");
        Assert.Equal(3, _cheats.ActiveCheats.Count);

        Assert.Empty(_cheats.DisableAll());

        Assert.Empty(_cheats.ActiveCheats);
        Assert.Equal(90f, Game.Send("damage 10").Hp);
    }

    [Fact]
    public async Task Trigger_TogglesEveryKindOfCheat()
    {
        Assert.Equal(TriggerResult.On, await TriggerAsync("no_damage"));
        Assert.Equal(TriggerResult.On, await TriggerAsync("freeze_stamina"));
        Assert.Equal(TriggerResult.Applied, await TriggerAsync("set_gold"));
        WaitFor(() => Game.Status().Stamina == 80);
        DummyStatus status = Game.Send("damage 10");
        Assert.Equal((100f, 999), (status.Hp, status.Gold));

        Assert.Equal(TriggerResult.Off, await TriggerAsync("no_damage"));
        Assert.Equal(TriggerResult.Off, await TriggerAsync("freeze_stamina"));
        Assert.Empty(_cheats.ActiveCheats);
        Assert.Equal(90f, Game.Send("damage 10").Hp);
    }

    [Theory]
    [InlineData("set_gold")]
    [InlineData("missing")]
    public async Task Enable_WrongKindOfCheat_Throws(string id) =>
        await Assert.ThrowsAsync<ArgumentException>(() => EnableAsync(id));

    [Theory]
    [InlineData("freeze_gold")]
    [InlineData("no_damage")]
    [InlineData("missing")]
    public async Task Set_WrongKindOfCheat_Throws(string id) =>
        await Assert.ThrowsAsync<ArgumentException>(() => SetAsync(id, 1));

    private static void WaitFor(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(2)));

    private Task<TriggerResult> TriggerAsync(string id) => _cheats.TriggerAsync(id, null, CancellationToken.None);

    private Task EnableAsync(string id) => _cheats.EnableAsync(id, null, CancellationToken.None);

    private Task<PointerStatus> SetAsync(string id, int value) =>
        _cheats.SetAsync(id, GameValue.FromInt32(value), CancellationToken.None);

    private GameProfile CreateProfile()
    {
        var gold = new ValueRange(GameValue.FromInt32(999), GameValue.FromInt32(0), GameValue.FromInt32(9999), null);
        var stamina = new ValueRange(GameValue.FromDouble(80), GameValue.FromDouble(0), GameValue.FromDouble(100), null);
        return new GameProfile("dummy", "Dummy", "0", null, DummyPaths.ModuleName, DummyPaths.ModuleName,
        [
            new PatchCheat("no_damage", "No damage", null, new PatchDefinition(
                "no_damage", DummyPaths.ModuleName, AobPattern.Parse("F3 0F 10 41 ?? F3 0F 5C C1 F3 0F 11 41 ?? C3"), 1, 9,
                [0xF3, 0x0F, 0x11, 0x41, 0x20], [0x90, 0x90, 0x90, 0x90, 0x90])),
            new PointerCheat("set_gold", "Set gold", null, ValueMode.Set, gold, Paths.Gold),
            new PointerCheat("freeze_gold", "Freeze gold", null, ValueMode.Freeze, gold, Paths.Gold),
            new AobPointerCheat("freeze_stamina", "Freeze stamina", null, ValueMode.Freeze, stamina, new AobPointerDefinition(
                DummyPaths.ModuleName, AobPattern.Parse("48 8B 05 ?? ?? ?? ?? 48 85 C0 C3 0F 1F 84 00 EF BE AD DE"), 3, 7,
                [0x10, 0x48, 0x28])),
        ]);
    }
}
