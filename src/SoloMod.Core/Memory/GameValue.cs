using System.Buffers.Binary;
using System.Globalization;

namespace SoloMod.Core.Memory;

public enum GameValueType
{
    Byte,
    Int32,
    Int64,
    Float,
    Double,
}

/// <summary>A typed number as it is stored in the game's memory.</summary>
public readonly record struct GameValue
{
    private readonly long _bits;

    private GameValue(GameValueType type, long bits)
    {
        Type = type;
        _bits = bits;
    }

    public GameValueType Type { get; }

    public static GameValue FromByte(byte value) => new(GameValueType.Byte, value);

    public static GameValue FromInt32(int value) => new(GameValueType.Int32, value);

    public static GameValue FromInt64(long value) => new(GameValueType.Int64, value);

    public static GameValue FromFloat(float value) => new(GameValueType.Float, BitConverter.SingleToInt32Bits(value));

    public static GameValue FromDouble(double value) => new(GameValueType.Double, BitConverter.DoubleToInt64Bits(value));

    public static int SizeOf(GameValueType type) => type switch
    {
        GameValueType.Byte => 1,
        GameValueType.Int32 or GameValueType.Float => 4,
        GameValueType.Int64 or GameValueType.Double => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public static (GameValue Minimum, GameValue Maximum) LimitsOf(GameValueType type) => type switch
    {
        GameValueType.Byte => (FromByte(byte.MinValue), FromByte(byte.MaxValue)),
        GameValueType.Int32 => (FromInt32(int.MinValue), FromInt32(int.MaxValue)),
        GameValueType.Int64 => (FromInt64(long.MinValue), FromInt64(long.MaxValue)),
        GameValueType.Float => (FromFloat(float.MinValue), FromFloat(float.MaxValue)),
        GameValueType.Double => (FromDouble(double.MinValue), FromDouble(double.MaxValue)),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Parses culture-independent text. Out-of-range and non-finite numbers are rejected.</summary>
    public static bool TryParse(GameValueType type, string text, out GameValue value)
    {
        CultureInfo culture = CultureInfo.InvariantCulture;
        value = default;
        switch (type)
        {
            case GameValueType.Byte when byte.TryParse(text, NumberStyles.Integer, culture, out byte b):
                value = FromByte(b);
                return true;
            case GameValueType.Int32 when int.TryParse(text, NumberStyles.Integer, culture, out int i):
                value = FromInt32(i);
                return true;
            case GameValueType.Int64 when long.TryParse(text, NumberStyles.Integer, culture, out long l):
                value = FromInt64(l);
                return true;
            case GameValueType.Float when float.TryParse(text, NumberStyles.Float, culture, out float f) && float.IsFinite(f):
                value = FromFloat(f);
                return true;
            case GameValueType.Double when double.TryParse(text, NumberStyles.Float, culture, out double d) && double.IsFinite(d):
                value = FromDouble(d);
                return true;
            default:
                return false;
        }
    }

    public static GameValue FromBytes(GameValueType type, ReadOnlySpan<byte> bytes) => type switch
    {
        GameValueType.Byte => FromByte(bytes[0]),
        GameValueType.Int32 or GameValueType.Float => new(type, BinaryPrimitives.ReadInt32LittleEndian(bytes)),
        GameValueType.Int64 or GameValueType.Double => new(type, BinaryPrimitives.ReadInt64LittleEndian(bytes)),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Compares the numbers. NaN is lower than everything else.</summary>
    public int CompareTo(GameValue other)
    {
        if (Type != other.Type)
        {
            throw new ArgumentException($"{Type} cannot be compared with {other.Type}.", nameof(other));
        }

        return Type switch
        {
            GameValueType.Float => BitConverter.Int32BitsToSingle((int)_bits)
                .CompareTo(BitConverter.Int32BitsToSingle((int)other._bits)),
            GameValueType.Double => BitConverter.Int64BitsToDouble(_bits)
                .CompareTo(BitConverter.Int64BitsToDouble(other._bits)),
            _ => _bits.CompareTo(other._bits),
        };
    }

    public byte[] ToBytes()
    {
        Span<byte> buffer = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, _bits);
        return buffer[..SizeOf(Type)].ToArray();
    }

    public override string ToString() => Type switch
    {
        GameValueType.Float => BitConverter.Int32BitsToSingle((int)_bits).ToString(CultureInfo.InvariantCulture),
        GameValueType.Double => BitConverter.Int64BitsToDouble(_bits).ToString(CultureInfo.InvariantCulture),
        _ => _bits.ToString(CultureInfo.InvariantCulture),
    };
}
