using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class SharedProcessListTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly SharedProcessList _processes;
    private IReadOnlyList<(int Id, string Name)> _running = [(1, "Game"), (2, "other"), (3, "game")];
    private int _reads;

    public SharedProcessListTests() => _processes = new SharedProcessList(
        _time,
        () =>
        {
            Interlocked.Increment(ref _reads);
            return _running;
        },
        id => new ProcessEntry(id, HasMainWindow: id == 3, StartTimeUtc: null));

    [Theory]
    [InlineData("game")]
    [InlineData("Game.exe")]
    [InlineData("GAME.EXE")]
    public void Names_IgnoreCaseAndExtension(string name) => Assert.Equal(
        [new ProcessEntry(1, false, null), new ProcessEntry(3, true, null)], _processes.Find(name));

    [Fact]
    public void ManyNames_AreOneRead()
    {
        for (int i = 0; i < 50; i++)
        {
            Assert.Empty(_processes.Find($"missing{i}.exe"));
        }

        Assert.Equal(1, _reads);
    }

    [Fact]
    public void OldList_IsReadAgain()
    {
        _processes.Find("game");
        _running = [];
        _time.Advance(TimeSpan.FromMilliseconds(899));
        Assert.Equal(2, _processes.Find("game").Count);

        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Empty(_processes.Find("game"));
        Assert.Equal(2, _reads);
    }

    [Fact]
    public void ManyThreads_AreOneRead()
    {
        Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, _ => Assert.Equal(2, _processes.Find("game").Count));

        Assert.Equal(1, _reads);
    }

    [Fact]
    public void FailedRead_IsNotRemembered()
    {
        bool fail = true;
        var processes = new SharedProcessList(
            _time, () => fail ? throw new InvalidOperationException() : _running, id => new ProcessEntry(id, false, null));
        Assert.Throws<InvalidOperationException>(() => processes.Find("game"));

        fail = false;

        Assert.Equal(2, processes.Find("game").Count);
    }

    /// <summary>A process can end between the list and the details.</summary>
    [Fact]
    public void ProcessThatEnded_IsLeftOut()
    {
        var processes = new SharedProcessList(_time, () => _running, id => id == 1 ? null : new ProcessEntry(id, false, null));

        Assert.Equal([new ProcessEntry(3, false, null)], processes.Find("game"));
    }
}
