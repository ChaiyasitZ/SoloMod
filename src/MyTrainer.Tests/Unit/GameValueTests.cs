using System.Globalization;
using MyTrainer.Core.Memory;

namespace MyTrainer.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class GameValueTests
{
    public static TheoryData<GameValue, byte[]> KnownEncodings => new()
    {
        { GameValue.FromByte(byte.MinValue), [0x00] },
        { GameValue.FromByte(byte.MaxValue), [0xFF] },
        { GameValue.FromInt32(int.MinValue), [0x00, 0x00, 0x00, 0x80] },
        { GameValue.FromInt32(int.MaxValue), [0xFF, 0xFF, 0xFF, 0x7F] },
        { GameValue.FromInt64(long.MinValue), [0, 0, 0, 0, 0, 0, 0, 0x80] },
        { GameValue.FromInt64(long.MaxValue), [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F] },
        { GameValue.FromFloat(1f), [0x00, 0x00, 0x80, 0x3F] },
        { GameValue.FromFloat(float.MaxValue), [0xFF, 0xFF, 0x7F, 0x7F] },
        { GameValue.FromDouble(1d), [0, 0, 0, 0, 0, 0, 0xF0, 0x3F] },
        { GameValue.FromDouble(double.MinValue), [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xEF, 0xFF] },
    };

    [Theory]
    [MemberData(nameof(KnownEncodings))]
    public void ToBytes_And_FromBytes_UseLittleEndian(GameValue value, byte[] bytes)
    {
        Assert.Equal(bytes, value.ToBytes());
        Assert.Equal(value, GameValue.FromBytes(value.Type, bytes));
        Assert.Equal(bytes.Length, GameValue.SizeOf(value.Type));
    }

    [Theory]
    [InlineData(GameValueType.Byte, "256")]
    [InlineData(GameValueType.Byte, "-1")]
    [InlineData(GameValueType.Int32, "2147483648")]
    [InlineData(GameValueType.Int32, "1.5")]
    [InlineData(GameValueType.Int64, "9223372036854775808")]
    [InlineData(GameValueType.Float, "NaN")]
    [InlineData(GameValueType.Float, "1e39")]
    [InlineData(GameValueType.Double, "Infinity")]
    [InlineData(GameValueType.Double, "1,5")]
    [InlineData(GameValueType.Double, "")]
    public void TryParse_Invalid_ReturnsFalse(GameValueType type, string text) =>
        Assert.False(GameValue.TryParse(type, text, out _));

    [Fact]
    public void TryParse_KeepsInt64Precision()
    {
        Assert.True(GameValue.TryParse(GameValueType.Int64, "9223372036854775807", out GameValue value));
        Assert.Equal(GameValue.FromInt64(long.MaxValue), value);
    }

    [Fact]
    public void TryParse_IgnoresCurrentCulture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            Assert.True(GameValue.TryParse(GameValueType.Float, "1.5", out GameValue value));
            Assert.Equal(GameValue.FromFloat(1.5f), value);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
