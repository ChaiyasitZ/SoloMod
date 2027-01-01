using SoloMod.Core.Steam;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class VdfParserTests
{
    [Fact]
    public void NestedGroups_AreReadWithoutRegardToCase()
    {
        VdfNode root = VdfParser.Parse(
            """
            // written by Steam
            "LibraryFolders"
            {
                "0"
                {
                    "path"  "C:\\Program Files (x86)\\Steam" // main
                    "label" ""
                    "apps" { "228980" "0" }
                }
            }
            """);

        VdfNode library = root.Children["libraryfolders"].Children["0"];
        Assert.Null(library.Value);
        Assert.Equal(@"C:\Program Files (x86)\Steam", library.Children["PATH"].Value);
        Assert.Equal("", library.Children["label"].Value);
        Assert.Empty(library.Children["label"].Children);
        Assert.Equal("0", library.Children["apps"].Children["228980"].Value);
    }

    [Fact]
    public void Escapes_And_UnquotedText()
    {
        VdfNode root = VdfParser.Parse("name \"The \\\"Best\\\" // Game\" size 12");

        Assert.Equal("The \"Best\" // Game", root.Children["name"].Value);
        Assert.Equal("12", root.Children["size"].Value);
    }

    [Fact]
    public void RepeatedKey_LastOneWins() =>
        Assert.Equal("2", VdfParser.Parse("\"a\" \"1\" \"A\" \"2\"").Children["a"].Value);

    [Fact]
    public void EmptyText_IsAnEmptyGroup() => Assert.Empty(VdfParser.Parse("").Children);

    [Theory]
    [InlineData("\"a\"\n{\n\"b\" \"1\"", "line 3")]
    [InlineData("\"a\" \"1\"\n}", "line 2")]
    [InlineData("\n\"a\" \"never closed", "line 2")]
    [InlineData("\"a\"", "line 1")]
    [InlineData("{ }", "line 1")]
    [InlineData("\"a\" { \"b\" }", "line 1")]
    public void BrokenText_ThrowsWithTheLine(string text, string line)
    {
        var error = Assert.Throws<FormatException>(() => VdfParser.Parse(text));

        Assert.Contains(line, error.Message);
    }
}
