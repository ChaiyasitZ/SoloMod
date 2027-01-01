using SoloMod.Core.Memory;
using SoloMod.Core.Profiles;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Integration;

/// <summary>Uses src/DummyGame/stub.asm, where the linker filled in the displacement as in a real game.</summary>
[Trait("Category", "Integration")]
public sealed class LocatePointerIntegrationTests : DummyGameTestBase
{
    private static readonly AobPointerDefinition Gold = new(
        DummyPaths.ModuleName, AobPattern.Parse("48 8B 05 ?? ?? ?? ?? 48 85 C0 C3 0F 1F 84 00 EF BE AD DE"), 3, 7,
        [0x10, 0x48, 0x24]);

    private readonly TempDirectory _directory = new();

    public override void Dispose()
    {
        base.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task FoundPath_WorksAndSurvivesARespawn()
    {
        await using TrainerSession session = await TrainerSession.AttachAsync(
            new AttachRequest(Game.ProcessId, DummyPaths.ModuleName, SinglePlayerConfirmed: true),
            new SessionOptions(_directory.File("journal.json")) { ProcessNames = new FakeProcessNameSource() },
            CancellationToken.None);

        PointerPath path = await session.LocatePointerAsync(Gold, CancellationToken.None);

        Assert.Equal((long)Info.WorldRva, path.BaseOffset);
        Assert.Equal(PointerStatus.Ok, session.SetValue(path, GameValue.FromInt32(4321)));
        Assert.Equal(4321, Game.Status().Gold);

        Game.Send("respawn");
        Assert.Equal(PointerStatus.Ok, session.SetValue(path, GameValue.FromInt32(1234)));
        Assert.Equal(1234, Game.Status().Gold);
    }
}
