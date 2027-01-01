using MyTrainer.Core.Memory;
using MyTrainer.Core.Safety;
using MyTrainer.Tests.Harness;

namespace MyTrainer.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class WriteCodeTests : DummyGameTestBase
{
    private static readonly byte[] Store = [0xF3, 0x0F, 0x11, 0x41, 0x20];
    private static readonly byte[] Nops = [0x90, 0x90, 0x90, 0x90, 0x90];

    private nuint StoreCode => DamageCode + 9;

    [Fact]
    public void WriteCode_NopsDamage()
    {
        Memory.WriteCode(StoreCode, Store, Nops);

        Assert.Equal(Nops, Read(StoreCode, 5));
        Assert.Equal(100f, Game.Send("damage 10").Hp);
    }

    [Fact]
    public void WriteCode_RestoresProtection()
    {
        uint before = Assert.Single(Memory.GetRegions(StoreCode, 5)).Protect;

        Memory.WriteCode(StoreCode, Store, Nops);

        Assert.Equal(before, Assert.Single(Memory.GetRegions(StoreCode, 5)).Protect);
    }

    [Fact]
    public void WriteCode_ExpectedMismatch_ThrowsAndChangesNothing()
    {
        Assert.Throws<CodeMismatchException>(() => Memory.WriteCode(StoreCode, Nops, Nops));

        Assert.Equal(Store, Read(StoreCode, 5));
        Assert.Equal(90f, Game.Send("damage 10").Hp);
    }

    [Fact]
    public void WriteCode_GateClosed_ThrowsAndChangesNothing()
    {
        Gate.Status = GuardStatus.Stale;

        Assert.Throws<WriteBlockedException>(() => Memory.WriteCode(StoreCode, Store, Nops));
        Assert.Equal(Store, Read(StoreCode, 5));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 4)]
    public void WriteCode_LengthsMustMatch(int expectedLength, int replacementLength) =>
        Assert.Throws<ArgumentException>(
            () => Memory.WriteCode(StoreCode, Store.AsSpan(0, expectedLength), Nops.AsSpan(0, replacementLength)));

    [Fact]
    public void WriteCode_WhileHammering_GameKeepsRunning()
    {
        Game.Send("hammer start");

        for (int i = 0; i < 500; i++)
        {
            Memory.WriteCode(StoreCode, Store, Nops);
            Memory.WriteCode(StoreCode, Nops, Store);
        }

        AssertHammerAlive();
    }

    /// <summary>
    /// Swaps a whole function, so a thread caught halfway through it would continue into INT3 and crash the game.
    /// </summary>
    [Fact]
    public void WriteCode_NeverReplacesCodeUnderARunningThread()
    {
        byte[] function = Read(DamageCode, 15);
        byte[] returnOnly = [0xC3, .. Enumerable.Repeat((byte)0xCC, 14)];
        Game.Send("hammer start");

        for (int i = 0; i < 100; i++)
        {
            WriteWhenFree(function, returnOnly);
            WriteWhenFree(returnOnly, function);
        }

        AssertHammerAlive();
    }

    [Fact]
    public void WriteCode_WhileThreadsEnd_DoesNotFail()
    {
        Game.Send("churn");

        for (int i = 0; i < 150; i++)
        {
            Memory.WriteCode(StoreCode, Store, Nops);
            Memory.WriteCode(StoreCode, Nops, Store);
        }

        Assert.Equal(90f, Game.Send("damage 10").Hp);
    }

    private void WriteWhenFree(byte[] expected, byte[] replacement)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                Memory.WriteCode(DamageCode, expected, replacement);
                return;
            }
            catch (CodeBusyException)
            {
            }
        }

        Assert.Fail("The code was busy on every attempt.");
    }

    private void AssertHammerAlive()
    {
        long before = Game.Status().HammerCount;
        Assert.True(SpinWait.SpinUntil(() => Game.Status().HammerCount > before, TimeSpan.FromSeconds(2)));
    }
}
