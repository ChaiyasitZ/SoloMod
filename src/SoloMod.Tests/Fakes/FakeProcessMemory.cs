using System.Buffers.Binary;
using System.ComponentModel;
using SoloMod.Core.Memory;
using SoloMod.Core.Safety;

namespace SoloMod.Tests.Fakes;

/// <summary>In-memory stand-in for a game process. Addresses that belong to no region are unreadable.</summary>
public sealed class FakeProcessMemory : IProcessMemory
{
    private sealed record Region(ulong Base, byte[] Data, bool Readable, bool Executable);

    private readonly List<Region> _regions = [];
    private readonly Lock _lock = new();

    public int ProcessId { get; set; } = 1234;

    public DateTime StartTimeUtc { get; set; } = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public bool HasExited { get; set; }

    /// <summary>The memory is gone already, but Windows does not report the exit yet.</summary>
    public bool IsClosing { get; set; }

    public int ReadCount { get; private set; }

    public int WriteCount { get; private set; }

    public int CodeWriteCount { get; private set; }

    public IReadOnlyList<ModuleInfo> Modules { get; set; } = [];

    /// <summary>Used in addition to <see cref="Gate"/> when a test needs the real monitor.</summary>
    public IWriteGate? WriteGate { get; set; }

    public GuardStatus Gate { get; set; } = GuardStatus.Allowed;

    /// <summary>Addresses where WriteCode reports that a thread is in the way.</summary>
    public HashSet<ulong> BusyCode { get; } = [];

    public Action? BeforeRead { get; set; }

    public Action? BeforeWriteCode { get; set; }

    public Action? BeforeWrite { get; set; }

    public void AddRegion(ulong address, int size, bool readable = true, bool executable = false) =>
        _regions.Add(new Region(address, new byte[size], readable, executable));

    public void RemoveRegion(ulong address) => _regions.RemoveAll(r => r.Base == address);

    public void Poke(ulong address, params byte[] data)
    {
        lock (_lock)
        {
            Assert.True(Copy(address, data.Length, (region, offset, index, count) =>
                data.AsSpan(index, count).CopyTo(region.Data.AsSpan(offset))));
        }
    }

    public void PokePointer(ulong address, ulong value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        Poke(address, bytes);
    }

    public byte[] Peek(ulong address, int length)
    {
        byte[] result = new byte[length];
        lock (_lock)
        {
            Assert.True(Copy(address, length, (region, offset, index, count) =>
                region.Data.AsSpan(offset, count).CopyTo(result.AsSpan(index))));
        }

        return result;
    }

    public bool TryRead(nuint address, Span<byte> destination)
    {
        BeforeRead?.Invoke();
        byte[] buffer = new byte[destination.Length];
        lock (_lock)
        {
            ReadCount++;
            bool readable = true;
            bool found = Copy(address, buffer.Length, (region, offset, index, count) =>
            {
                readable &= region.Readable;
                region.Data.AsSpan(offset, count).CopyTo(buffer.AsSpan(index));
            });
            if (HasExited || IsClosing || !found || !readable)
            {
                return false;
            }
        }

        buffer.CopyTo(destination);
        return true;
    }

    public bool TryWrite(nuint address, ReadOnlySpan<byte> source)
    {
        EnsureAllowed();
        BeforeWrite?.Invoke();
        if (HasExited)
        {
            return false;
        }

        byte[] data = source.ToArray();
        lock (_lock)
        {
            WriteCount++;
            return Copy(address, data.Length, (region, offset, index, count) =>
                data.AsSpan(index, count).CopyTo(region.Data.AsSpan(offset)));
        }
    }

    public void WriteCode(nuint address, ReadOnlySpan<byte> expected, ReadOnlySpan<byte> replacement)
    {
        EnsureAllowed();
        BeforeWriteCode?.Invoke();
        if (BusyCode.Contains(address))
        {
            throw new CodeBusyException(address);
        }

        byte[] current = new byte[expected.Length];
        if (!TryRead(address, current))
        {
            throw new Win32Exception(299);
        }

        if (!expected.SequenceEqual(current))
        {
            throw new CodeMismatchException(address);
        }

        CodeWriteCount++;
        Poke(address, replacement.ToArray());
    }

    public IReadOnlyList<ModuleInfo> GetModules() => HasExited || IsClosing ? [] : Modules;

    public IReadOnlyList<MemoryRegion> GetRegions(nuint start, nuint size) =>
    [
        .. _regions
            .Where(r => r.Base >= start && r.Base + (ulong)r.Data.Length <= start + size)
            .OrderBy(r => r.Base)
            .Select(r => new MemoryRegion((nuint)r.Base, (nuint)r.Data.Length, 0, r.Readable, r.Executable)),
    ];

    public void Dispose()
    {
    }

    private void EnsureAllowed()
    {
        WriteGate?.EnsureAllowed();
        if (Gate != GuardStatus.Allowed)
        {
            throw new WriteBlockedException(new GuardResult(Gate, "test"));
        }
    }

    private bool Copy(ulong address, int length, Action<Region, int, int, int> visit)
    {
        int done = 0;
        while (done < length)
        {
            ulong current = address + (ulong)done;
            Region? region = _regions.Find(r => current >= r.Base && current < r.Base + (ulong)r.Data.Length);
            if (region is null)
            {
                return false;
            }

            int offset = (int)(current - region.Base);
            int count = Math.Min(length - done, region.Data.Length - offset);
            visit(region, offset, done, count);
            done += count;
        }

        return true;
    }
}
