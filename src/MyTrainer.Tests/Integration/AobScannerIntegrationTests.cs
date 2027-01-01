using MyTrainer.Core.Memory;
using MyTrainer.Tests.Harness;

namespace MyTrainer.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class AobScannerIntegrationTests : DummyGameTestBase
{
    [Fact]
    public void Scan_DamageFunction_IsFoundOnce() =>
        Assert.Equal([DamageCode], Scan("F3 0F 10 41 ?? F3 0F 5C C1 F3 0F 11 41 ?? C3"));

    [Fact]
    public void Scan_DuplicatedFunction_IsFoundTwice() =>
        Assert.Equal(
            Info.DuplicateRvas.Select(rva => Info.ModuleBase + rva).Order(),
            Scan("48 B8 EF BE AD DE 0D F0 AD BA C3"));

    [Fact]
    public void Scan_AbsentPattern_FindsNothing() => Assert.Empty(Scan("DE C0 AD DE 13 37 13 37 C0 FF EE"));

    private IReadOnlyList<nuint> Scan(string pattern) =>
        AobScanner.Scan(Memory, Module, AobPattern.Parse(pattern), 100, CancellationToken.None);
}
