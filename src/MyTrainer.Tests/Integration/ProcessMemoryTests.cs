using System.Diagnostics;
using MyTrainer.Core.Memory;
using MyTrainer.Core.Safety;
using MyTrainer.Tests.Harness;

namespace MyTrainer.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class ProcessMemoryTests : DummyGameTestBase
{
    [Fact]
    public void GetModules_ContainsMainModule()
    {
        ModuleInfo main = Assert.Single(Memory.GetModules(), m => m.Name == DummyPaths.ModuleName);

        Assert.Equal(Info.ModuleBase, main.BaseAddress);
        Assert.True(main.Size > Info.DamageRva);
    }

    [Fact]
    public void GetRegions_DescribesCodeAndStaysInsideTheRange()
    {
        nuint start = Info.ModuleBase + Info.DamageRva;

        MemoryRegion region = Assert.Single(Memory.GetRegions(start, 16));

        Assert.Equal(start, region.BaseAddress);
        Assert.Equal((nuint)16, region.Size);
        Assert.True(region.IsReadable);
        Assert.True(region.IsExecutable);
    }

    [Fact]
    public void ReadWrite_AllTypes_ThroughPointerChain()
    {
        Write(Paths.Hp, GameValue.FromFloat(77.5f));
        Write(Paths.Gold, GameValue.FromInt32(1234));
        Write(Paths.Stamina, GameValue.FromDouble(12.25));
        Write(Paths.Xp, GameValue.FromInt64(long.MaxValue));
        Write(Paths.Level, GameValue.FromByte(99));

        DummyStatus status = Game.Status();
        Assert.Equal(77.5f, status.Hp);
        Assert.Equal(1234, status.Gold);
        Assert.Equal(12.25, status.Stamina);
        Assert.Equal(long.MaxValue, status.Xp);
        Assert.Equal((byte)99, status.Level);

        byte[] gold = new byte[4];
        Assert.True(Memory.TryRead(Resolve(Paths.Gold).Address, gold));
        Assert.Equal(GameValue.FromInt32(1234), GameValue.FromBytes(GameValueType.Int32, gold));
    }

    [Fact]
    public void Resolve_AfterRespawn_WritesNewObject()
    {
        nuint before = Resolve(Paths.Gold).Address;
        Game.Send("respawn");

        Write(Paths.Gold, GameValue.FromInt32(777));

        Assert.NotEqual(before, Resolve(Paths.Gold).Address);
        Assert.Equal(777, Game.Status().Gold);
    }

    [Fact]
    public void Resolve_AfterUnload_ReturnsNullPointer()
    {
        Game.Send("unload");

        Assert.Equal(PointerStatus.NullPointer, Resolve(Paths.Gold).Status);
    }

    [Fact]
    public void TryRead_InvalidAddress_ReturnsFalse() => Assert.False(Memory.TryRead(0x10000, new byte[4]));

    [Fact]
    public void TryWrite_InvalidAddress_ReturnsFalse() => Assert.False(Memory.TryWrite(0x10000, new byte[4]));

    [Fact]
    public void TryWrite_GateClosed_ThrowsAndDoesNotWrite()
    {
        nuint gold = Resolve(Paths.Gold).Address;
        Gate.Status = GuardStatus.Blocked;

        Assert.Throws<WriteBlockedException>(() => Memory.TryWrite(gold, new byte[4]));
        Assert.Equal(500, Game.Status().Gold);
    }

    [Fact]
    public void AfterExit_HasExitedAndReadReturnsFalse()
    {
        Assert.False(Memory.HasExited);

        Game.Exit();

        Assert.True(Memory.HasExited);
        Assert.False(Memory.TryRead(Info.ModuleBase, new byte[4]));
        Assert.Empty(Memory.GetModules());
    }

    [Fact]
    public void StartTimeUtc_MatchesWindows()
    {
        using Process process = Process.GetProcessById(Game.ProcessId);

        Assert.Equal(process.StartTime.ToUniversalTime(), Memory.StartTimeUtc);
    }

    [Fact]
    public void Open_X86Process_Throws()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "cmd.exe");
        using Process process = Process.Start(new ProcessStartInfo(path, "/q /k")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        try
        {
            Assert.Throws<UnsupportedArchitectureException>(() => ProcessMemory.Open(process.Id, Gate));
        }
        finally
        {
            process.Kill();
            process.WaitForExit();
        }
    }

    [Fact]
    public void Open_SystemProcess_ThrowsAccessDenied() =>
        Assert.Throws<ProcessAccessDeniedException>(() => ProcessMemory.Open(4, Gate));

    [Fact]
    public void Open_MissingProcess_ThrowsNotFound()
    {
        // Far above any PID Windows hands out.
        Assert.Throws<ProcessNotFoundException>(() => ProcessMemory.Open(int.MaxValue, Gate));
    }

    private PointerResolution Resolve(PointerPath path) => PointerResolver.Resolve(Memory, Info.ModuleBase, path);

    private void Write(PointerPath path, GameValue value)
    {
        PointerResolution target = Resolve(path);
        Assert.Equal(PointerStatus.Ok, target.Status);
        Assert.True(Memory.TryWrite(target.Address, value.ToBytes()));
    }
}
