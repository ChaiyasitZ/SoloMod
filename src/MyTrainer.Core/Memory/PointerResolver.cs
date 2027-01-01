using System.Buffers.Binary;

namespace MyTrainer.Core.Memory;

/// <summary>Offsets run from the module outwards, the reverse of how Cheat Engine displays them.</summary>
public sealed record PointerPath(string ModuleName, long BaseOffset, IReadOnlyList<long> Offsets);

public enum PointerStatus
{
    Ok,
    NullPointer,
    Unreadable,

    /// <summary>The trainer is no longer attached to the game.</summary>
    SessionEnded,
}

public readonly record struct PointerResolution(PointerStatus Status, nuint Address);

public static class PointerResolver
{
    /// <summary>Windows never maps the first 64 KiB, so anything below is a null pointer plus a field offset.</summary>
    private const nuint LowestValidAddress = 0x10000;

    /// <summary>Follows the chain. The last offset is added but not dereferenced (PRD FR-03.1).</summary>
    public static PointerResolution Resolve(IProcessMemory memory, nuint moduleBase, PointerPath path)
    {
        nuint address = Add(moduleBase, path.BaseOffset);
        Span<byte> buffer = stackalloc byte[sizeof(ulong)];
        foreach (long offset in path.Offsets)
        {
            if (!memory.TryRead(address, buffer))
            {
                return new PointerResolution(PointerStatus.Unreadable, 0);
            }

            var pointer = (nuint)BinaryPrimitives.ReadUInt64LittleEndian(buffer);
            if (pointer < LowestValidAddress)
            {
                return new PointerResolution(PointerStatus.NullPointer, 0);
            }

            address = Add(pointer, offset);
        }

        return new PointerResolution(PointerStatus.Ok, address);
    }

    private static nuint Add(nuint address, long offset) => unchecked(address + (nuint)offset);
}
