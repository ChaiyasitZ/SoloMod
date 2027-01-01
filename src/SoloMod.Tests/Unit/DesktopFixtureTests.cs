using SoloMod.Tests.Desktop;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class DesktopFixtureTests
{
    /// <summary>xUnit creates the fixture even when every desktop test is skipped.</summary>
    [Fact]
    public void Creating_StartsNothing()
    {
        int started = 0;

        Exception? error = Record.Exception(() => new DesktopFixture(() =>
        {
            started++;
            throw new InvalidOperationException("No game in this test.");
        }).Dispose());

        Assert.Equal(0, started);
        Assert.Null(error);
    }
}
