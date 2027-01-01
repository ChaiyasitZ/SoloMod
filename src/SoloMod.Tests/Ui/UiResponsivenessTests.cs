using System.Diagnostics;
using System.Windows.Threading;
using SoloMod.Core.Sessions;
using SoloMod.Core.Steam;
using SoloMod.Tests.Fakes;
using SoloMod.Tests.Harness;
using SoloMod.Tests.Integration;
using SoloMod.UI.ViewModels;
using Xunit.Abstractions;

namespace SoloMod.Tests.Ui;

/// <summary>PRD FR-06: the window does not hang during a search or while ten values are frozen.</summary>
[Trait("Category", "Integration")]
[Collection(TimingCollection.Name)]
public sealed class UiResponsivenessTests(ITestOutputHelper output) : IDisposable
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(100);

    private static readonly (string Type, int Offset, string Value)[] Fields =
        [("float", 0x20, "77"), ("int32", 0x24, "77"), ("double", 0x28, "77"), ("int64", 0x30, "77")];

    private readonly TempDirectory _directory = new();
    private readonly DummyGameProcess _game = DummyGameProcess.Start();

    public void Dispose()
    {
        _game.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void TenFreezesAndSearches_DoNotBlockTheWindow()
    {
        SaveProfile();
        (TimeSpan longest, int searches) = RunOnWindowThread(MeasureAsync);

        output.WriteLine($"Longest gap {longest.TotalMilliseconds:F1} ms, {searches} searches in {Duration.TotalSeconds:F0} s.");
        Assert.True(searches >= 5, $"Only {searches} searches.");
        Assert.True(longest <= Limit, $"The window was blocked for {longest.TotalMilliseconds:F1} ms.");
        Assert.Equal((77f, 77, 77d), (_game.Status().Hp, _game.Status().Gold, _game.Status().Stamina));
    }

    private static T RunOnWindowThread<T>(Func<Dispatcher, Task<T>> action)
    {
        var result = new TaskCompletionSource<T>();
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    result.SetResult(await action(dispatcher));
                }
                catch (Exception error)
                {
                    result.SetException(error);
                }

                dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result.Task.GetAwaiter().GetResult();
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
            await Task.Delay(5);
        }
    }

    private async Task<(TimeSpan Longest, int Searches)> MeasureAsync(Dispatcher window)
    {
        var host = new TrainerHost(
            new HostOptions(_directory.File("data"), _directory.File("profiles"), null) { ProcessNames = new FakeProcessNameSource() },
            new SingleProcessList { ProcessId = _game.ProcessId }, new FakeHotkeyDevice(), _ => new FakeCheatSounds(), TimeProvider.System);
        var prompts = new FakePrompts();
        var main = new MainViewModel(
            host, new GameLauncher(host.Log), prompts, new FakeShell(), action => window.BeginInvoke(action));

        TimeSpan longest = TimeSpan.Zero;
        var watch = Stopwatch.StartNew();
        var heartbeat = new DispatcherTimer(DispatcherPriority.Input, window) { Interval = TimeSpan.FromMilliseconds(10) };
        heartbeat.Tick += (_, _) =>
        {
            longest = watch.Elapsed > longest ? watch.Elapsed : longest;
            watch.Restart();
        };
        heartbeat.Start();

        // Everything from the start on counts, because connecting must not block either.
        await main.StartAsync();
        await WaitForAsync(() => main.SelectedGame?.CanConnect == true);
        main.SelectedGame!.ConnectCommand.Execute(null);
        prompts.Answer(true);
        await WaitForAsync(() => main.SelectedGame.Cheats.All(c => c.CanUse) && main.SelectedGame.IsConnected);
        CheatViewModel[] freezes = [.. main.SelectedGame.Cheats.Where(c => c.Id != "missing")];
        foreach (CheatViewModel freeze in freezes)
        {
            freeze.IsOn = true;
        }

        await WaitForAsync(() => freezes.All(c => c.StateText == "ทำงานอยู่"));
        CheatViewModel missing = main.SelectedGame.Cheats.Single(c => c.Id == "missing");
        int searches = 0;
        var total = Stopwatch.StartNew();
        while (total.Elapsed < Duration)
        {
            missing.IsOn = true;
            await WaitForAsync(() => missing.CanUse);
            Assert.NotNull(missing.Message);
            searches++;
        }

        Assert.Equal(10, freezes.Count(c => c.IsOn));
        Assert.Empty(await main.CloseAsync());
        heartbeat.Stop();
        return (longest, searches);
    }

    /// <summary>The search goes through a large module, with a pattern that is slow because it often begins to match.</summary>
    private void SaveProfile()
    {
        IEnumerable<string> freezes = Enumerable.Range(0, 10).Select(i =>
        {
            (string type, int offset, string value) = Fields[i % Fields.Length];
            return $$"""
                { "id": "freeze_{{i}}", "name": "Freeze {{i}}", "type": "pointer_write", "mode": "freeze", "value_type": "{{type}}",
                  "base_offset": "0x{{_game.Info().WorldRva:X}}", "offsets": ["0x10", "0x48", "0x{{offset:X}}"],
                  "default_value": {{value}}, "min": 0, "max": 100 }
                """;
        });
        Directory.CreateDirectory(_directory.File("profiles"));
        File.WriteAllText(
            _directory.File(Path.Combine("profiles", "dummy.json")),
            $$"""
            {
              "schema_version": 1, "game_id": "dummy", "title": "Dummy", "steam_app_id": "0", "architecture": "x64",
              "process_name": "{{DummyPaths.ModuleName}}", "default_module": "{{DummyPaths.ModuleName}}",
              "cheats": [
                {{string.Join(",\n", freezes)}},
                { "id": "missing", "name": "Missing", "type": "aob_patch", "module": "ntdll.dll",
                  "pattern": "?? 00 ?? 00 ?? 00 ?? 00 12 34 56 78 9A BC",
                  "patch_offset": 0, "expected_bytes": "12", "patch_bytes": "90" }
              ]
            }
            """);
    }
}
