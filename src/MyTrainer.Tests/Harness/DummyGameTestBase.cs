using MyTrainer.Core.Memory;
using MyTrainer.Tests.Fakes;

namespace MyTrainer.Tests.Harness;

/// <summary>Gives each test its own DummyGame and an open <see cref="ProcessMemory"/>.</summary>
public abstract class DummyGameTestBase : IDisposable
{
    protected DummyGameTestBase()
    {
        Game = DummyGameProcess.Start();
        Info = Game.Info();
        Paths = new DummyPaths(Info);
        Memory = ProcessMemory.Open(Game.ProcessId, Gate);
    }

    protected DummyGameProcess Game { get; }

    protected FakeWriteGate Gate { get; } = new();

    protected DummyInfo Info { get; }

    protected DummyPaths Paths { get; }

    protected ProcessMemory Memory { get; }

    protected ModuleInfo Module => Memory.GetModules().Single(m => m.Name == DummyPaths.ModuleName);

    /// <summary>The start of the damage function. Its store instruction is at +9 and is 5 bytes long.</summary>
    protected nuint DamageCode => Info.ModuleBase + Info.DamageRva;

    public virtual void Dispose()
    {
        Memory.Dispose();
        Game.Dispose();
        GC.SuppressFinalize(this);
    }

    protected byte[] Read(nuint address, int length)
    {
        byte[] bytes = new byte[length];
        Assert.True(Memory.TryRead(address, bytes));
        return bytes;
    }
}