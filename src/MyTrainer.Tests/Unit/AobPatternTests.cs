using MyTrainer.Core.Memory;

namespace MyTrainer.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class AobPatternTests
{
    [Fact]
    public void Parse_Valid() => Assert.Equal(6, AobPattern.Parse("F3 0f ?? ? 11 41").Length);

    [Theory]
    [InlineData("")]
    [InlineData("F3 0F 11")]
    [InlineData("?? ?? ?? ??")]
    [InlineData("F3 0F 11 4?")]
    [InlineData("F3 0F 11 GG")]
    [InlineData("F3 0F 11 +1")]
    [InlineData("F30F1141")]
    public void Parse_Invalid_Throws(string text) => Assert.Throws<FormatException>(() => AobPattern.Parse(text));

    [Fact]
    public void Parse_InvalidToken_ReportsItsPosition()
    {
        var error = Assert.Throws<FormatException>(() => AobPattern.Parse("F3 0F GG 11 41"));

        Assert.Contains("3", error.Message);
        Assert.Contains("GG", error.Message);
    }

    [Fact]
    public void FindAll_MatchesWildcards() =>
        Assert.Equal([1], Find("AA BB ?? DD EE", [0x00, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE]));

    [Fact]
    public void FindAll_LeadingWildcard() =>
        Assert.Equal([0], Find("?? BB CC DD EE", [0xAA, 0xBB, 0xCC, 0xDD, 0xEE]));

    [Fact]
    public void FindAll_AtStartAndEnd() =>
        Assert.Equal([0, 5], Find("01 02 03 04", [1, 2, 3, 4, 0, 1, 2, 3, 4]));

    [Fact]
    public void FindAll_Overlapping() =>
        Assert.Equal([0, 1], Find("AA AA AA AA", [0xAA, 0xAA, 0xAA, 0xAA, 0xAA]));

    [Fact]
    public void FindAll_DataShorterThanPattern() => Assert.Empty(Find("01 02 03 04", [1, 2, 3]));

    [Fact]
    public void FindAll_StopsAtMaxMatches() =>
        Assert.Equal([0, 1], AobPattern.Parse("AA AA AA AA").FindAll(Enumerable.Repeat((byte)0xAA, 10).ToArray(), 2));

    private static IReadOnlyList<int> Find(string pattern, byte[] data) =>
        AobPattern.Parse(pattern).FindAll(data, int.MaxValue);
}
