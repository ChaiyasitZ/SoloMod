using System.Globalization;

namespace MyTrainer.Core.Memory;

/// <summary>A byte pattern such as "F3 0F ?? 43", where ?? (or ?) matches any byte.</summary>
public sealed class AobPattern
{
    public const int MinimumFixedBytes = 4;

    private readonly byte?[] _bytes;
    private readonly int _anchor;

    private AobPattern(byte?[] bytes)
    {
        _bytes = bytes;
        _anchor = Array.FindIndex(bytes, b => b is not null);
    }

    public int Length => _bytes.Length;

    public static AobPattern Parse(string text)
    {
        string[] tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var bytes = new byte?[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (token is "?" or "??")
            {
                continue;
            }

            if (token.Length != 2 ||
                !byte.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
            {
                throw new FormatException($"Pattern byte {i + 1} ('{token}') must be two hex digits, '?' or '??'.");
            }

            bytes[i] = value;
        }

        if (bytes.Count(b => b is not null) < MinimumFixedBytes)
        {
            throw new FormatException($"Pattern needs at least {MinimumFixedBytes} bytes that are not wildcards.");
        }

        return new AobPattern(bytes);
    }

    /// <summary>Returns the start index of every match, overlapping ones included, up to <paramref name="maxMatches"/>.</summary>
    public IReadOnlyList<int> FindAll(ReadOnlySpan<byte> data, int maxMatches)
    {
        var matches = new List<int>();
        int lastStart = data.Length - _bytes.Length;
        byte anchorByte = _bytes[_anchor]!.Value;
        for (int start = 0; start <= lastStart && matches.Count < maxMatches; start++)
        {
            int skip = data[(start + _anchor)..(lastStart + _anchor + 1)].IndexOf(anchorByte);
            if (skip < 0)
            {
                break;
            }

            start += skip;
            if (IsMatch(data.Slice(start, _bytes.Length)))
            {
                matches.Add(start);
            }
        }

        return matches;
    }

    private bool IsMatch(ReadOnlySpan<byte> candidate)
    {
        for (int i = _anchor; i < _bytes.Length; i++)
        {
            if (_bytes[i] is byte expected && candidate[i] != expected)
            {
                return false;
            }
        }

        return true;
    }
}
