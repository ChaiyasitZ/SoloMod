using MyTrainer.Core.Memory;
using MyTrainer.Tests.Fakes;

namespace MyTrainer.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PointerResolverTests
{
    private const ulong Module = 0x140000000;
    private const ulong World = 0x20000000;
    private const ulong Player = 0x30000000;
    private const ulong Stats = 0x40000000;

    private readonly FakeProcessMemory _memory = new();

    public PointerResolverTests()
    {
        _memory.AddRegion(Module, 0x1000);
        _memory.AddRegion(World, 0x1000);
        _memory.AddRegion(Player, 0x1000);
        _memory.AddRegion(Stats, 0x1000);
        _memory.PokePointer(Module + 0x100, World);
        _memory.PokePointer(World + 0x10, Player);
        _memory.PokePointer(Player + 0x48, Stats);
    }

    [Fact]
    public void Resolve_Chain_DoesNotDereferenceLastOffset()
    {
        PointerResolution result = Resolve(0x100, 0x10, 0x48, 0x20);

        Assert.Equal(new PointerResolution(PointerStatus.Ok, Native(Stats + 0x20)), result);
        Assert.Equal(3, _memory.ReadCount);
    }

    [Fact]
    public void Resolve_NoOffsets_ReturnsStaticAddressWithoutReading()
    {
        PointerResolution result = Resolve(0x100);

        Assert.Equal(new PointerResolution(PointerStatus.Ok, Native(Module + 0x100)), result);
        Assert.Equal(0, _memory.ReadCount);
    }

    [Fact]
    public void Resolve_NegativeOffsets_Subtract()
    {
        _memory.PokePointer(World + 0x10, Player + 0x50);

        PointerResolution result = Resolve(0x100, 0x10, -0x8, -0x4);

        Assert.Equal(new PointerResolution(PointerStatus.Ok, Native(Stats - 0x4)), result);
    }

    [Theory]
    [InlineData(0x0)]
    [InlineData(0xFFFF)]
    public void Resolve_NullInTheMiddle_IsNullPointer(ulong pointer)
    {
        _memory.PokePointer(World + 0x10, pointer);

        Assert.Equal(PointerStatus.NullPointer, Resolve(0x100, 0x10, 0x48, 0x20).Status);
    }

    [Fact]
    public void Resolve_NullBeforeLastOffset_IsNullPointer()
    {
        _memory.PokePointer(Player + 0x48, 0);

        Assert.Equal(PointerStatus.NullPointer, Resolve(0x100, 0x10, 0x48, 0x20).Status);
    }

    [Fact]
    public void Resolve_DanglingPointer_IsUnreadable()
    {
        _memory.PokePointer(World + 0x10, 0x50000000);

        Assert.Equal(PointerStatus.Unreadable, Resolve(0x100, 0x10, 0x48, 0x20).Status);
    }

    private static nuint Native(ulong address) => (nuint)address;

    private PointerResolution Resolve(long baseOffset, params long[] offsets) =>
        PointerResolver.Resolve(_memory, Native(Module), new PointerPath("game.exe", baseOffset, offsets));
}
