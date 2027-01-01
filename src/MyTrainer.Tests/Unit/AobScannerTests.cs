using MyTrainer.Core.Memory;
using MyTrainer.Tests.Fakes;

namespace MyTrainer.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class AobScannerTests
{
    private const int MiB = 1 << 20;
    private const ulong Module = 0x10000000;
    private static readonly byte[] Needle = [0xDE, 0xAD, 0xBE, 0xEF, 0x42];

    private readonly FakeProcessMemory _memory = new();

    [Fact]
    public void Scan_MatchAcrossChunkBoundary_IsFoundOnce()
    {
        _memory.AddRegion(Module, 3 * MiB, executable: true);
        _memory.Poke(Module + MiB - 2, Needle);
        _memory.Poke(Module + (2 * MiB), Needle);

        Assert.Equal([Module + MiB - 2, Module + (2 * MiB)], Scan(3 * MiB));
    }

    [Fact]
    public void Scan_MatchAcrossAdjacentRegions_IsFound()
    {
        _memory.AddRegion(Module, 0x1000, executable: true);
        _memory.AddRegion(Module + 0x1000, 0x1000, executable: true);
        _memory.Poke(Module + 0xFFE, Needle);

        Assert.Equal([Module + 0xFFE], Scan(0x2000));
    }

    [Fact]
    public void Scan_UnreadableRegion_IsSkipped()
    {
        _memory.AddRegion(Module, 0x1000, executable: true);
        _memory.AddRegion(Module + 0x1000, 0x1000, readable: false, executable: true);
        _memory.AddRegion(Module + 0x2000, 0x1000, executable: true);
        _memory.Poke(Module + 0x2100, Needle);

        Assert.Equal([Module + 0x2100], Scan(0x3000));
    }

    [Fact]
    public void Scan_DataRegion_IsIgnored()
    {
        _memory.AddRegion(Module, 0x1000);
        _memory.Poke(Module + 0x100, Needle);

        Assert.Empty(Scan(0x1000));
    }

    [Fact]
    public void Scan_StopsAtMaxMatches()
    {
        _memory.AddRegion(Module, 0x1000, executable: true);
        _memory.Poke(Module + 0x100, Needle);
        _memory.Poke(Module + 0x200, Needle);
        _memory.Poke(Module + 0x300, Needle);

        Assert.Equal([Module + 0x100, Module + 0x200], Scan(0x1000, maxMatches: 2));
    }

    [Fact]
    public void Scan_Cancelled_Throws()
    {
        _memory.AddRegion(Module, 0x1000, executable: true);

        Assert.Throws<OperationCanceledException>(() => Scan(0x1000, cancellationToken: new CancellationToken(true)));
    }

    private IEnumerable<ulong> Scan(
        int moduleSize, int maxMatches = 100, CancellationToken cancellationToken = default) =>
        AobScanner.Scan(
            _memory, new ModuleInfo("game.exe", (nuint)Module, (nuint)moduleSize), AobPattern.Parse("DE AD ?? EF 42"),
            maxMatches, cancellationToken).Select(a => (ulong)a);
}
