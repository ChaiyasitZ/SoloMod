using System.Buffers.Binary;
using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Tests.Fakes;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class LocatePointerTests : IAsyncLifetime
{
    private static readonly AobPointerDefinition Pointer = new(
        FakeGame.ModuleName, AobPattern.Parse("48 8B 05 ?? ?? ?? ?? 48 85 C0"), 3, 7, [0x10, 0x48]);

    private readonly FakeGame _game = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _game.Session.DisposeAsync();
        _game.Dispose();
    }

    [Theory]
    [InlineData(0x900)]
    [InlineData(0x80)]
    [InlineData(0)]
    [InlineData(FakeGame.Size - 8)]
    public async Task Displacement_LeadsToTheBaseOffset(int target)
    {
        PlaceInstruction(0x200, target);

        PointerPath path = await LocateAsync();

        Assert.Equal((FakeGame.ModuleName, (long)target), (path.ModuleName, path.BaseOffset));
        Assert.Equal([0x10, 0x48], path.Offsets);
    }

    [Theory]
    [InlineData(-8)]
    [InlineData(FakeGame.Size - 7)]
    [InlineData(0x7000000)]
    public async Task TargetOutsideTheModule_Throws(int target)
    {
        PlaceInstruction(0x200, target);

        await Assert.ThrowsAsync<PointerTargetException>(LocateAsync);
    }

    [Fact]
    public async Task TwoMatches_Throw()
    {
        PlaceInstruction(0x200, 0x900);
        PlaceInstruction(0x300, 0x900);

        var error = await Assert.ThrowsAsync<PatternMatchException>(LocateAsync);

        Assert.Equal((1, 2), (error.Expected, error.Found));
    }

    [Fact]
    public async Task EndedSession_Throws()
    {
        await _game.Session.DisposeAsync();

        await Assert.ThrowsAnyAsync<InvalidOperationException>(LocateAsync);
    }

    private Task<PointerPath> LocateAsync() => _game.Session.LocatePointerAsync(Pointer, CancellationToken.None);

    private void PlaceInstruction(int offset, int target)
    {
        byte[] code = [0x48, 0x8B, 0x05, 0, 0, 0, 0, 0x48, 0x85, 0xC0];
        BinaryPrimitives.WriteInt32LittleEndian(code.AsSpan(3), target - (offset + 7));
        _game.Memory.Poke(FakeGame.Base + (ulong)offset, code);
    }
}
