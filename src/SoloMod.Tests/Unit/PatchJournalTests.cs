using SoloMod.Core.Memory;
using SoloMod.Tests.Harness;

namespace SoloMod.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class PatchJournalTests : IDisposable
{
    private static readonly DateTime Start = new DateTime(2027, 1, 1, 12, 30, 15, DateTimeKind.Utc).AddTicks(1234567);

    private readonly TempDirectory _directory = new();
    private readonly string _path;

    public PatchJournalTests() => _path = _directory.File(@"sub\patch-journal.json");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Load_MissingFile_IsEmpty() => Assert.Empty(new PatchJournal(_path).Load());

    [Fact]
    public void Add_IsReadBackByAnotherInstance()
    {
        JournalEntry first = Entry("health", 0x7FF612345678);
        JournalEntry second = Entry("ammo", 0x1000);

        new PatchJournal(_path).Add([first]);
        new PatchJournal(_path).Add([second]);

        Assert.Equal([first, second], new PatchJournal(_path).Load());
    }

    [Fact]
    public void Add_FromTwoGamesAtOnce_LosesNothing()
    {
        Parallel.For(0, 40, i => new PatchJournal(_path).Add([Entry($"cheat{i}", 0x1000)]));

        Assert.Equal(40, new PatchJournal(_path).Load().Count);
    }

    [Fact]
    public void Remove_OnlyTouchesThatCheatOfThatProcess()
    {
        var journal = new PatchJournal(_path);
        JournalEntry target = Entry("health", 0x1000);
        JournalEntry otherCheat = Entry("ammo", 0x2000);
        JournalEntry otherProcess = target with { ProcessId = 99 };
        JournalEntry otherStart = target with { ProcessStartTimeUtc = Start.AddTicks(1) };
        journal.Add([target, target with { Address = 0x3000 }, otherCheat, otherProcess, otherStart]);

        journal.Remove(target.ProcessId, target.ProcessStartTimeUtc, target.CheatId);

        Assert.Equal([otherCheat, otherProcess, otherStart], journal.Load());
    }

    [Theory]
    [InlineData("[{\"ProcessId\":12")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{\"ProcessId\":1,\"CheatId\":\"a\",\"Address\":1}]")]
    [InlineData("[{\"ProcessId\":1,\"ProcessStartTimeUtc\":\"2027-01-01T00:00:00Z\",\"CheatId\":\"a\",\"Address\":1,\"OriginalHex\":\"ZZ\",\"ReplacementHex\":\"90\"}]")]
    [InlineData("[{\"ProcessId\":1,\"ProcessStartTimeUtc\":\"2027-01-01T00:00:00Z\",\"CheatId\":\"a\",\"Address\":1,\"OriginalHex\":\"9090\",\"ReplacementHex\":\"90\"}]")]
    public void Load_DamagedFile_IsSetAsideAndEmpty(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, content);

        Assert.Empty(new PatchJournal(_path).Load());

        Assert.False(File.Exists(_path));
        Assert.Equal(content, File.ReadAllText(_path + ".corrupt"));
    }

    private static JournalEntry Entry(string cheatId, ulong address) =>
        new(1234, Start, cheatId, address, "F30F114120", "9090909090");
}
