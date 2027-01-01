using MyTrainer.Tests.Harness;

namespace MyTrainer.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class DummyGameTests : IDisposable
{
    private readonly DummyGameProcess _game = DummyGameProcess.Start();

    public void Dispose() => _game.Dispose();

    [Fact]
    public void Status_AfterStart_ReturnsInitialValues()
    {
        DummyStatus status = _game.Status();

        Assert.True(status.Loaded);
        Assert.Equal(100f, status.Hp);
        Assert.Equal(500, status.Gold);
        Assert.Equal(50.0, status.Stamina);
        Assert.Equal(1000L, status.Xp);
        Assert.Equal((byte)1, status.Level);
    }

    [Fact]
    public void Damage_ReducesHp() => Assert.Equal(90f, _game.Send("damage 10").Hp);

    [Fact]
    public void Respawn_ChangesStatsAddress()
    {
        DummyStatus before = _game.Send("damage 10");

        DummyStatus after = _game.Send("respawn");

        Assert.NotEqual(before.StatsAddress, after.StatsAddress);
        Assert.Equal(100f, after.Hp);
    }

    [Fact]
    public void Unload_ReportsNotLoaded()
    {
        Assert.False(_game.Send("unload").Loaded);
        Assert.True(_game.Send("load").Loaded);
    }

    [Fact]
    public void Hammer_IncrementsCounter()
    {
        _game.Send("hammer start");

        Assert.True(SpinWait.SpinUntil(() => _game.Status().HammerCount > 0, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void UnknownCommand_IsRejectedAndGameKeepsRunning()
    {
        Assert.Throws<InvalidOperationException>(() => _game.Send("fly"));
        Assert.True(_game.Status().Loaded);
    }
}