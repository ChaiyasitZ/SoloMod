using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using SoloMod.Core.Memory;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;
using SoloMod.Tests.Integration;
using Xunit.Abstractions;

namespace SoloMod.Tests.Desktop;

/// <summary>The real program with the real DummyGame. Opens windows, so ask first.</summary>
[Trait("Category", "Desktop")]
[Collection(TimingCollection.Name)]
public sealed class AppDesktopTests : IDisposable
{
    private const string Waiting = "ยังไม่ได้ติดตั้งใน Steam"; // DummyGame is not in Steam.
    private const int CodeLength = 5;

    private readonly ITestOutputHelper _output;
    private readonly TempDirectory _directory = new();
    private DummyGameProcess? _game;
    private SoloModApp? _app;

    public AppDesktopTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(Profiles);
        File.Copy(DummyProfile, Path.Combine(Profiles, "dummy_target.json"));
    }

    private static string DummyProfile =>
        Path.Combine(DummyGameProcess.FindRepositoryRoot(), "profiles", "dummy_target.json");

    private DummyGameProcess Game => _game ??= DummyGameProcess.Start();

    private SoloModApp App => _app ??= SoloModApp.Start(Data);

    private string Data => _directory.File("data");

    private string Profiles => Path.Combine(Data, "profiles");

    [DesktopFact]
    public void EveryCheat_Works()
    {
        _ = Game;

        TimeSpan connected = App.Connect();

        _output.WriteLine($"Connected after {connected.TotalMilliseconds:F0} ms.");
        Assert.InRange(connected, TimeSpan.Zero, TimeSpan.FromSeconds(3));

        App.Switch("unlimited_health.switch", on: true);
        float hp = Game.Status().Hp;
        Assert.Equal(hp, Game.Send("damage 1").Hp);
        App.Switch("unlimited_health.switch", on: false);
        Assert.Equal(hp - 1, Game.Send("damage 1").Hp);

        App.Type("set_gold.value", "12345");
        App.Press("set_gold.set");
        WaitFor(() => Game.Status().Gold == 12345);

        App.Type("freeze_stamina.value", "50");
        App.Switch("freeze_stamina.switch", on: true);
        WaitFor(() => Game.Status().Stamina == 50);

        Game.Exit();
        long closed = Stopwatch.GetTimestamp();
        App.WaitForStatus(Waiting);
        TimeSpan noticed = Stopwatch.GetElapsedTime(closed);
        _output.WriteLine($"Closing the game was noticed after {noticed.TotalMilliseconds:F0} ms.");
        Assert.InRange(noticed, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        App.Close();
    }

    [DesktopFact]
    public void No_ConnectsNothing()
    {
        _ = Game;
        App.WaitForStatus("พบเกมแล้ว");

        App.Press("connect");
        App.Press("confirm-no");

        WaitFor(() => !App.Has("confirm-no"));
        App.WaitForStatus("พบเกมแล้ว");
        Assert.True(App.Has("connect"));
        App.Close();
    }

    [DesktopTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Code_IsPutBack_HoweverTheProgramEnds(bool killed)
    {
        byte[] original = ReadCode();
        App.Connect();
        App.Switch("unlimited_health.switch", on: true);
        Assert.NotEqual(original, ReadCode());

        if (killed)
        {
            App.Kill();
            Assert.NotEqual(original, ReadCode());
            App.Dispose();
            _app = null;
            _ = App; // Starts again, and puts the code back before anything else.
            WaitFor(() => ReadCode().AsSpan().SequenceEqual(original));
        }

        App.Close();
        Assert.Equal(original, ReadCode());
    }

    [DesktopFact]
    public void NewProfile_AppearsAfterReload()
    {
        WaitFor(() => App.Games().Length == 1);
        SaveCopy("second", "Second Game", text => text);

        App.Press("reload");

        WaitFor(() => App.Games().Length == 2);
        Assert.Contains("Second Game", App.Games());
        App.Close();
    }

    [DesktopFact]
    public void SecondStart_ShowsTheFirstWindow()
    {
        App.Minimize();
        WaitFor(() => DesktopFixture.FrontProcessId != App.ProcessId);

        // The user who starts a program gives it the right to come to the front. Here the test has to do that.
        RealKeyboard.Up(PhysicalKey.LeftCtrl);
        using SoloModApp second = SoloModApp.StartSecond(Data);
        AllowSetForegroundWindow(second.ProcessId);

        second.WaitForExit();
        WaitFor(() => DesktopFixture.FrontProcessId == App.ProcessId);
        App.Close();
    }

    [DesktopFact]
    public void TenFreezes_NeedLittleProcessorTime()
    {
        _ = Game;
        File.Delete(Path.Combine(Profiles, "dummy_target.json"));
        SaveCopy("dummy_target", "DummyGame", WithTenFreezes);
        App.Connect();
        for (int i = 0; i < 10; i++)
        {
            App.Switch($"freeze_{i}.switch", on: true);
        }

        // After it has become busy, .NET compiles the code again in the background, once and for a second or two.
        Thread.Sleep(TimeSpan.FromSeconds(4));
        TimeSpan before = App.ProcessorTime;
        long start = Stopwatch.GetTimestamp();
        Thread.Sleep(TimeSpan.FromSeconds(10));
        double share = (App.ProcessorTime - before) / Stopwatch.GetElapsedTime(start) / Environment.ProcessorCount;

        _output.WriteLine($"Ten freezes: {share:P2} of the computer, {share * Environment.ProcessorCount:P1} of one core.");
        Assert.InRange(share, 0, 0.02);
        App.Close();
    }

    public void Dispose()
    {
        _app?.Dispose();
        _game?.Dispose();
        _directory.Dispose();
    }

    private static void WaitFor(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10)));

    /// <summary>Ten freezes of the same value, without hotkeys.</summary>
    private static string WithTenFreezes(string text)
    {
        var profile = JsonNode.Parse(
            text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })!;
        var cheats = profile["cheats"]!.AsArray();
        var freeze = cheats[2]!;
        freeze.AsObject().Remove("hotkey");
        string template = freeze.ToJsonString();
        cheats.Clear();
        for (int i = 0; i < 10; i++)
        {
            var copy = JsonNode.Parse(template)!;
            copy["id"] = $"freeze_{i}";
            copy["name"] = $"Freeze {i}";
            cheats.Add(copy);
        }

        return profile.ToJsonString();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private void SaveCopy(string id, string title, Func<string, string> change) => File.WriteAllText(
        Path.Combine(Profiles, $"{id}.json"),
        change(File.ReadAllText(DummyProfile))
            .Replace("dummy_target", id, StringComparison.Ordinal)
            .Replace("DummyGame (test target)", title, StringComparison.Ordinal));

    private byte[] ReadCode()
    {
        DummyInfo info = Game.Info();
        using ProcessMemory memory = ProcessMemory.Open(Game.ProcessId, new FakeWriteGate()); // Only reads.
        byte[] code = new byte[CodeLength];
        Assert.True(memory.TryRead(info.ModuleBase + info.DamageRva + 9, code));
        return code;
    }
}
