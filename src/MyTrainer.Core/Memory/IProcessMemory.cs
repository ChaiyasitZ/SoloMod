namespace MyTrainer.Core.Memory;

/// <summary>
/// The only way to touch another process. Every write goes through the anti-cheat gate
/// and throws <c>WriteBlockedException</c> while the gate is closed.
/// </summary>
public interface IProcessMemory : IDisposable
{
    int ProcessId { get; }

    /// <summary>Identifies the process together with <see cref="ProcessId"/>, because Windows reuses PIDs.</summary>
    DateTime StartTimeUtc { get; }

    bool HasExited { get; }

    /// <summary>Returns false when any byte of the range is unreadable. That is normal while a game loads or closes.</summary>
    bool TryRead(nuint address, Span<byte> destination);

    bool TryWrite(nuint address, ReadOnlySpan<byte> source);

    /// <summary>
    /// Replaces code while the target's threads are suspended, but only if it currently equals
    /// <paramref name="expected"/>. Page protection is put back afterwards.
    /// </summary>
    void WriteCode(nuint address, ReadOnlySpan<byte> expected, ReadOnlySpan<byte> replacement);

    /// <summary>Returns every module, or an empty list while they cannot all be listed.</summary>
    IReadOnlyList<ModuleInfo> GetModules();

    /// <summary>Returns the committed regions of the range, clipped to it, in address order.</summary>
    IReadOnlyList<MemoryRegion> GetRegions(nuint start, nuint size);
}

public sealed record ModuleInfo(string Name, nuint BaseAddress, nuint Size);

public readonly record struct MemoryRegion(nuint BaseAddress, nuint Size, uint Protect, bool IsReadable, bool IsExecutable);
