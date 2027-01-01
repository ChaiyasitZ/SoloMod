using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Integration;

/// <summary>From the profile file in the repository to the effect in the game, without any address in the code.</summary>
[Trait("Category", "Integration")]
public sealed class ProfileEndToEndTests : IAsyncLifetime
{
    private const string FileName = "dummy_target.json";

    private readonly TempDirectory _directory = new();
    private readonly DummyGameProcess _game = DummyGameProcess.Start();
    private readonly ProfileLoader _loader;
    private readonly ActivityLog _log = new(TimeProvider.System);
    private GameConnector _connector = null!;

    public ProfileEndToEndTests()
    {
        Directory.CreateDirectory(_directory.File("profiles"));
        File.Copy(Path.Combine(DummyGameProcess.FindRepositoryRoot(), "profiles", FileName), ProfilePath);
        _loader = new ProfileLoader(_directory.File("profiles"));
    }

    private string ProfilePath => _directory.File(Path.Combine("profiles", FileName));

    public async Task InitializeAsync()
    {
        _connector = new GameConnector(
            LoadProfile(),
            new SessionOptions(_directory.File("journal.json")) { ProcessNames = new FakeProcessNameSource() },
            new SingleProcessList { ProcessId = _game.ProcessId }, _log, TimeProvider.System);
        _connector.Start();
        WaitFor(() => _connector.State == ConnectionState.AwaitingConfirmation);
        await _connector.ConfirmSinglePlayerAsync(_game.ProcessId, CancellationToken.None);
        Assert.Equal(ConnectionState.Attached, _connector.State);
    }

    public async Task DisposeAsync()
    {
        await _connector.DisposeAsync();
        _game.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task EveryCheat_WorksAndCanBeSwitchedOff()
    {
        CheatRunner cheats = _connector.Cheats!;
        foreach (Cheat cheat in _connector.Profile.Cheats)
        {
            if (cheat is ValueCheat { Mode: ValueMode.Set } value)
            {
                Assert.Equal(PointerStatus.Ok, await cheats.SetAsync(cheat.Id, value.Range.Default, CancellationToken.None));
            }
            else
            {
                await cheats.EnableAsync(cheat.Id, null, CancellationToken.None);
            }
        }

        Assert.Equal(["freeze_stamina", "unlimited_health"], cheats.ActiveCheats.Order());
        WaitFor(() => _game.Status().Stamina == 100);
        DummyStatus status = _game.Send("damage 10");
        Assert.Equal((100f, 99999), (status.Hp, status.Gold));

        Assert.Empty(cheats.DisableAll());
        Assert.Equal(90f, _game.Send("damage 10").Hp);
        Assert.DoesNotContain(_log.Entries, e => e.Level != LogLevel.Info);
    }

    [Fact]
    public async Task EditedProfile_TakesEffectAfterAReload()
    {
        await _connector.Cheats!.EnableAsync("unlimited_health", null, CancellationToken.None);
        string json = File.ReadAllText(ProfilePath);
        Assert.Contains("99999", json);
        File.WriteAllText(ProfilePath, json.Replace("99999", "777"));

        Assert.Empty(await _connector.ReplaceProfileAsync(LoadProfile()));

        Assert.Equal(90f, _game.Send("damage 10").Hp);
        var gold = Assert.IsType<AobPointerCheat>(_connector.Profile.Cheats.Single(c => c.Id == "set_gold"));
        await _connector.Cheats!.SetAsync(gold.Id, gold.Range.Default, CancellationToken.None);
        Assert.Equal(777, _game.Status().Gold);
    }

    private static void WaitFor(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(3)));

    private GameProfile LoadProfile()
    {
        LoadedProfiles loaded = _loader.Load();
        Assert.Empty(loaded.Errors);
        Assert.Empty(loaded.Warnings);
        return Assert.Single(loaded.Profiles);
    }
}
