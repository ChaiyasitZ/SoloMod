using SoloMod.Core.Memory;
using SoloMod.Core.Safety;
using SoloMod.Core.Sessions;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Fakes;

/// <summary>A game with one module of 4 KiB, and a real session on top of it.</summary>
public sealed class FakeGame : IDisposable
{
    public const string ModuleName = "game.exe";
    public const ulong Base = 0x10000000;
    public const int Size = 0x1000;

    private readonly TempDirectory _directory = new();
    private readonly AntiCheatMonitor _monitor;

    public FakeGame()
    {
        Memory.AddRegion(Base, Size, executable: true);
        Memory.Modules = [new ModuleInfo(ModuleName, (nuint)Base, Size)];
        _monitor = new AntiCheatMonitor(new AntiCheatGuard(Processes), () => [], new FakeTimeProvider());
        Memory.WriteGate = _monitor;
        _monitor.CheckNow();
        Session = new TrainerSession(
            Memory, _monitor,
            new SessionOptions(_directory.File("journal.json")) { FreezeInterval = TimeSpan.FromMilliseconds(1) });
    }

    public FakeProcessMemory Memory { get; } = new();

    public FakeProcessNameSource Processes { get; } = new();

    public TrainerSession Session { get; }

    public void CheckAntiCheat() => _monitor.CheckNow();

    /// <summary>Dispose the session first when a test needs its patches undone.</summary>
    public void Dispose() => _directory.Dispose();
}
