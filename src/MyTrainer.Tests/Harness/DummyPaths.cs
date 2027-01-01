using MyTrainer.Core.Memory;

namespace MyTrainer.Tests.Harness;

/// <summary>Pointer paths to the DummyGame fields, following the layout in src/DummyGame/main.cpp.</summary>
public sealed class DummyPaths(DummyInfo info)
{
    public const string ModuleName = "DummyGame.exe";

    public PointerPath Hp => To(0x20);

    public PointerPath Gold => To(0x24);

    public PointerPath Stamina => To(0x28);

    public PointerPath Xp => To(0x30);

    public PointerPath Level => To(0x38);

    private PointerPath To(long field) => new(ModuleName, (long)info.WorldRva, [0x10, 0x48, field]);
}
