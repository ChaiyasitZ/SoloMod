namespace MyTrainer.Core.Memory;

public static class AobScanner
{
    private const int ChunkSize = 1 << 20;

    /// <summary>Searches the module's executable memory and returns match addresses in ascending order.</summary>
    public static IReadOnlyList<nuint> Scan(
        IProcessMemory memory, ModuleInfo module, AobPattern pattern, int maxMatches, CancellationToken cancellationToken)
    {
        var matches = new List<nuint>();

        // Chunks overlap, so a match that crosses a boundary is seen whole by exactly one of them.
        byte[] buffer = new byte[ChunkSize + pattern.Length - 1];
        foreach ((nuint start, nuint end) in ExecutableRanges(memory, module))
        {
            for (nuint chunk = start; chunk < end && matches.Count < maxMatches; chunk += ChunkSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Span<byte> data = buffer.AsSpan(0, (int)Math.Min((ulong)buffer.Length, end - chunk));
                if (memory.TryRead(chunk, data))
                {
                    matches.AddRange(pattern.FindAll(data, maxMatches - matches.Count).Select(i => chunk + (nuint)i));
                }
            }
        }

        return matches;
    }

    /// <summary>Joins neighbouring regions, because one function can span pages with different protection.</summary>
    private static List<(nuint Start, nuint End)> ExecutableRanges(IProcessMemory memory, ModuleInfo module)
    {
        var ranges = new List<(nuint Start, nuint End)>();
        foreach (MemoryRegion region in memory.GetRegions(module.BaseAddress, module.Size))
        {
            if (!region.IsReadable || !region.IsExecutable)
            {
                continue;
            }

            nuint end = region.BaseAddress + region.Size;
            if (ranges.Count > 0 && ranges[^1].End == region.BaseAddress)
            {
                ranges[^1] = (ranges[^1].Start, end);
            }
            else
            {
                ranges.Add((region.BaseAddress, end));
            }
        }

        return ranges;
    }
}
