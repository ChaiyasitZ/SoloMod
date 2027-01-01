using System.Collections.Concurrent;
using SoloMod.Core.Memory;
using SoloMod.Core.Safety;
using SoloMod.Tests.Fakes;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class FreezeServiceTests : IAsyncLifetime
{
    private const ulong Module = 0x10000000;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly FakeProcessMemory _memory = new();
    private readonly FreezeService _freezes;
    private readonly ConcurrentQueue<(string Id, FreezeState State)> _states = new();

    public FreezeServiceTests()
    {
        _memory.AddRegion(Module, 0x1000);
        _freezes = new FreezeService(_memory, TimeSpan.FromMilliseconds(1));
        _freezes.StateChanged += (id, state) => _states.Enqueue((id, state));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _freezes.DisposeAsync();

    [Fact]
    public void Freeze_RewritesTheValue()
    {
        _freezes.AddOrUpdate(Entry("gold", 0x100, 500));
        WaitFor(() => Int32At(0x100) == 500);

        _memory.Poke(Module + 0x100, 0, 0, 0, 0);

        WaitFor(() => Int32At(0x100) == 500);
        Assert.Equal([("gold", FreezeState.Active)], _states);
    }

    [Fact]
    public void AddOrUpdate_SameId_ChangesTheValue()
    {
        _freezes.AddOrUpdate(Entry("gold", 0x100, 500));
        _freezes.AddOrUpdate(Entry("gold", 0x100, 700));

        WaitFor(() => Int32At(0x100) == 700);
        Assert.True(_freezes.Remove("gold"));
        Assert.False(_freezes.Remove("gold"));
    }

    [Fact]
    public async Task Remove_WaitsForARunningWriteAndThenNothingIsWritten()
    {
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _memory.BeforeWrite = () =>
        {
            writing.Set();
            release.Wait(Timeout);
        };
        _freezes.AddOrUpdate(Entry("gold", 0x100, 500));
        Assert.True(writing.Wait(Timeout));

        Task<bool> remove = Task.Run(() => _freezes.Remove("gold"));
        await Task.Delay(50);
        Assert.False(remove.IsCompleted);

        release.Set();
        Assert.True(await remove.WaitAsync(Timeout));
        int writes = _memory.WriteCount;
        await Task.Delay(100);
        Assert.Equal(writes, _memory.WriteCount);
    }

    [Fact]
    public void OneEntryNotReady_OthersStillWritten()
    {
        _freezes.AddOrUpdate(new FreezeEntry(
            "broken", (nuint)Module, new PointerPath("game.exe", 0x800, [0x10]), GameValue.FromInt32(1)));
        _freezes.AddOrUpdate(Entry("gold", 0x100, 500));

        WaitFor(() => Int32At(0x100) == 500 && _states.Contains(("broken", FreezeState.NotReady)));
        Assert.DoesNotContain(("gold", FreezeState.NotReady), _states);
    }

    [Fact]
    public async Task Blocked_StopsForGood()
    {
        _freezes.AddOrUpdate(Entry("gold", 0x100, 500));
        WaitFor(() => _states.Contains(("gold", FreezeState.Active)));

        _memory.Gate = GuardStatus.Blocked;
        WaitFor(() => _states.Contains(("gold", FreezeState.Blocked)));
        _memory.Gate = GuardStatus.Allowed;

        int writes = _memory.WriteCount;
        await Task.Delay(100);
        Assert.Equal(writes, _memory.WriteCount);
    }

    [Theory]
    [InlineData(GuardStatus.Stale)]
    [InlineData(GuardStatus.CheckFailed)]
    public async Task TemporaryGateFailure_PausesAndResumes(GuardStatus status)
    {
        _freezes.AddOrUpdate(Entry("gold", 0x100, 500));
        WaitFor(() => _states.Contains(("gold", FreezeState.Active)));

        _memory.Gate = status;
        WaitFor(() => _states.Contains(("gold", FreezeState.Paused)));
        int writes = _memory.WriteCount;
        await Task.Delay(100);
        Assert.Equal(writes, _memory.WriteCount);

        _memory.Gate = GuardStatus.Allowed;
        WaitFor(() => _states.Count == 3);
        Assert.Equal(
            [("gold", FreezeState.Active), ("gold", FreezeState.Paused), ("gold", FreezeState.Active)], _states);
    }

    [Fact]
    public async Task Paused_KeepsTheStateOfEntriesThatAreNotReady()
    {
        _memory.Gate = GuardStatus.CheckFailed;
        _freezes.AddOrUpdate(new FreezeEntry(
            "broken", (nuint)Module, new PointerPath("game.exe", 0x800, [0x10]), GameValue.FromInt32(1)));
        _freezes.AddOrUpdate(Entry("gold", 0x100, 500));

        WaitFor(() => _states.Contains(("gold", FreezeState.Paused)));
        await Task.Delay(100);

        Assert.Equal([("broken", FreezeState.NotReady)], _states.Where(s => s.Id == "broken"));
        Assert.Equal([("gold", FreezeState.Paused)], _states.Where(s => s.Id == "gold"));
    }

    [Fact]
    public void TargetExits_WhileTheCheckFails_IsReported()
    {
        _memory.Gate = GuardStatus.CheckFailed;
        _freezes.AddOrUpdate(Entry("gold", 0x100, 500));

        _memory.HasExited = true;

        WaitFor(() => _states.Contains(("gold", FreezeState.TargetExited)));
    }

    [Fact]
    public void TargetExited_IsReportedForEveryEntry()
    {
        _freezes.AddOrUpdate(Entry("gold", 0x100, 500));
        _freezes.AddOrUpdate(Entry("xp", 0x200, 1));

        _memory.HasExited = true;

        WaitFor(() => _states.Contains(("gold", FreezeState.TargetExited)) &&
                      _states.Contains(("xp", FreezeState.TargetExited)));
    }

    private static FreezeEntry Entry(string id, long offset, int value) =>
        new(id, (nuint)Module, new PointerPath("game.exe", offset, []), GameValue.FromInt32(value));

    private static void WaitFor(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, Timeout));

    private int Int32At(ulong offset) => BitConverter.ToInt32(_memory.Peek(Module + offset, 4));
}
