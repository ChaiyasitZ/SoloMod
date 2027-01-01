using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SoloMod.Tests.Harness;

public sealed record DummyInfo(int Pid, nuint ModuleBase, nuint WorldRva, nuint DamageRva, nuint[] DuplicateRvas);

public sealed record DummyStatus(
    bool Loaded, float Hp, int Gold, double Stamina, long Xp, byte Level, nuint StatsAddress, long HammerCount,
    bool Fullscreen, long KeyCount, uint LastKey);

/// <summary>Starts DummyGame.exe and talks to it over stdin/stdout, one JSON line per command.</summary>
public sealed class DummyGameProcess : IDisposable
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);
    private readonly Process _process;
    private bool _disposed;

    private DummyGameProcess(Process process) => _process = process;

    public int ProcessId => _process.Id;

    public static DummyGameProcess Start()
    {
        string path = Path.Combine(FindRepositoryRoot(), "artifacts", "dummygame", "DummyGame.exe");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"DummyGame.exe not found. Run scripts\\build-dummygame.cmd first. ({path})");
        }

        var process = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        })!;
        return new DummyGameProcess(process);
    }

    public DummyInfo Info()
    {
        JsonElement json = Request("info");
        return new DummyInfo(
            json.GetProperty("pid").GetInt32(),
            Address(json.GetProperty("module_base")),
            Address(json.GetProperty("world_rva")),
            Address(json.GetProperty("damage_rva")),
            [.. json.GetProperty("duplicate_rvas").EnumerateArray().Select(Address)]);
    }

    public DummyStatus Status() => Send("status");

    public DummyStatus Send(string command)
    {
        JsonElement json = Request(command);
        return new DummyStatus(
            json.GetProperty("loaded").GetBoolean(),
            json.GetProperty("hp").GetSingle(),
            json.GetProperty("gold").GetInt32(),
            json.GetProperty("stamina").GetDouble(),
            json.GetProperty("xp").GetInt64(),
            json.GetProperty("level").GetByte(),
            Address(json.GetProperty("stats_address")),
            json.GetProperty("hammer_count").GetInt64(),
            json.GetProperty("fullscreen").GetBoolean(),
            json.GetProperty("key_count").GetInt64(),
            json.GetProperty("last_key").GetUInt32());
    }

    public void Exit()
    {
        _process.StandardInput.WriteLine("exit");
        _process.StandardInput.Flush();
        if (!_process.WaitForExit(ReplyTimeout))
        {
            throw new TimeoutException("DummyGame did not exit.");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_process.HasExited)
        {
            _process.Kill();
            _process.WaitForExit();
        }

        _process.Dispose();
    }

    public static string FindRepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SoloMod.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("SoloMod.slnx not found above the test output folder.");
    }

    private JsonElement Request(string command)
    {
        _process.StandardInput.WriteLine(command);
        _process.StandardInput.Flush();
        Task<string?> read = _process.StandardOutput.ReadLineAsync();
        if (!read.Wait(ReplyTimeout))
        {
            throw new TimeoutException($"DummyGame did not answer '{command}'.");
        }

        string line = read.Result ?? throw new EndOfStreamException($"DummyGame closed while answering '{command}'.");
        JsonElement json = JsonDocument.Parse(line).RootElement;
        return json.TryGetProperty("error", out JsonElement error)
            ? throw new InvalidOperationException($"DummyGame rejected '{command}': {error.GetString()}")
            : json;
    }

    private static nuint Address(JsonElement json) =>
        nuint.Parse(json.GetString()!.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}