using SoloMod.Core.Diagnostics;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class ActivityLogTests
{
    private readonly ActivityLog _log = new(TimeProvider.System);

    [Fact]
    public void Entries_KeepTheLatest500()
    {
        for (int i = 0; i < 501; i++)
        {
            _log.Write(LogLevel.Info, $"{i}");
        }

        Assert.Equal(500, _log.Entries.Count);
        Assert.Equal(("1", "500"), (_log.Entries[0].Message, _log.Entries[^1].Message));
    }

    [Fact]
    public void Write_FromManyThreads_LosesNothing()
    {
        int written = 0;
        _log.Written += _ => Interlocked.Increment(ref written);

        Parallel.For(0, 400, i => _log.Write(LogLevel.Info, $"{i}"));

        Assert.Equal(400, written);
        Assert.Equal(400, _log.Entries.Select(e => e.Message).Distinct().Count());
    }

    [Fact]
    public void ThrowingHandler_DoesNotAffectTheCaller()
    {
        _log.Written += _ => throw new InvalidOperationException("UI bug");

        _log.Write(LogLevel.Warning, "text");

        LogEntry entry = Assert.Single(_log.Entries);
        Assert.Equal((LogLevel.Warning, "text"), (entry.Level, entry.Message));
    }
}
