using System.Collections.Concurrent;
using System.Diagnostics;
using MyTrainer.Core.Memory;
using MyTrainer.Tests.Harness;

namespace MyTrainer.Tests.Integration;

/// <summary>These tests measure time and CPU use, so nothing else may run next to them.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingCollection
{
    public const string Name = "Timing";
}

[Trait("Category", "Integration")]
[Collection(TimingCollection.Name)]
public sealed class FreezeTests : DummyGameTestBase, IAsyncLifetime
{
    private readonly FreezeService _freezes;
    private readonly ConcurrentQueue<FreezeState> _states = new();

    public FreezeTests()
    {
        _freezes = new FreezeService(Memory, TimeSpan.FromMilliseconds(50));
        _freezes.StateChanged += (_, state) => _states.Enqueue(state);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync() => await _freezes.DisposeAsync();

    [Fact]
    public void Freeze_RecoversWithin250ms()
    {
        Freeze("hp", Paths.Hp, GameValue.FromFloat(100));
        WaitForState(FreezeState.Active);

        Assert.Equal(70f, Game.Send("damage 30").Hp);

        AssertWithin250ms(() => Game.Status().Hp == 100f);
    }

    [Fact]
    public void Freeze_FollowsRespawn()
    {
        Freeze("gold", Paths.Gold, GameValue.FromInt32(9999));
        WaitForState(FreezeState.Active);

        Game.Send("respawn");

        AssertWithin250ms(() => Game.Status().Gold == 9999);
    }

    [Fact]
    public void Freeze_UnloadThenLoad_RecoversByItself()
    {
        Freeze("gold", Paths.Gold, GameValue.FromInt32(9999));
        WaitForState(FreezeState.Active);

        Game.Send("unload");
        WaitForState(FreezeState.NotReady);
        Game.Send("load");

        AssertWithin250ms(() => Game.Status().Gold == 9999);
        Assert.Equal([FreezeState.Active, FreezeState.NotReady, FreezeState.Active], _states);
    }

    [Fact]
    public async Task StopFreeze_LeavesCurrentValue()
    {
        Freeze("hp", Paths.Hp, GameValue.FromFloat(80));
        WaitForState(FreezeState.Active);

        Assert.True(_freezes.Remove("hp"));

        Assert.Equal(80f, Game.Status().Hp);
        Game.Send("damage 10");
        await Task.Delay(200);
        Assert.Equal(70f, Game.Status().Hp);
    }

    [Fact]
    public void Exit_WhileFrozen_ReportsTargetExited()
    {
        Freeze("hp", Paths.Hp, GameValue.FromFloat(100));
        WaitForState(FreezeState.Active);

        Game.Exit();

        WaitForState(FreezeState.TargetExited);
    }

    [Fact]
    public async Task TenFreezes_CpuBelowTwoPercent()
    {
        PointerPath[] paths = [Paths.Hp, Paths.Gold];
        for (int i = 0; i < 10; i++)
        {
            Freeze($"cheat{i}", paths[i % 2], i % 2 == 0 ? GameValue.FromFloat(100) : GameValue.FromInt32(9999));
        }

        using Process self = Process.GetCurrentProcess();
        TimeSpan cpuBefore = self.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        await Task.Delay(TimeSpan.FromSeconds(5));
        self.Refresh();
        double percent = (self.TotalProcessorTime - cpuBefore) / (clock.Elapsed * Environment.ProcessorCount) * 100;

        Assert.True(percent < 2, $"Used {percent:F2}% CPU.");
    }

    private static void AssertWithin250ms(Func<bool> condition) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromMilliseconds(250)));

    private void WaitForState(FreezeState state) =>
        Assert.True(SpinWait.SpinUntil(() => _states.Contains(state), TimeSpan.FromSeconds(2)));

    private void Freeze(string id, PointerPath path, GameValue value) =>
        _freezes.AddOrUpdate(new FreezeEntry(id, Info.ModuleBase, path, value));
}
