using System.Runtime.InteropServices;
using System.Text;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Hotkeys;

namespace SoloMod.Tests.Unit;

/// <summary>Checks the sounds without playing them.</summary>
[Trait("Category", "Unit")]
public sealed class CheatSoundsTests
{
    private const int SamplesPerMillisecond = 44; // Rounded down, only used to stay inside a tone.
    private const int HeaderSize = 44;

    [Theory]
    [InlineData(CheatSound.On, 5292)]
    [InlineData(CheatSound.Off, 5292)]
    [InlineData(CheatSound.Error, 8820)]
    public void Wave_HasAValidHeaderAndLength(CheatSound sound, int samples)
    {
        byte[] wave = CheatSounds.CreateWave(sound);

        Assert.Equal(HeaderSize + samples * 2, wave.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wave, 0, 4));
        Assert.Equal(wave.Length - 8, BitConverter.ToInt32(wave, 4));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(wave, 8, 8));
        Assert.Equal(16, BitConverter.ToInt32(wave, 16));
        Assert.Equal((1, 1), (BitConverter.ToInt16(wave, 20), BitConverter.ToInt16(wave, 22)));
        Assert.Equal((44100, 88200), (BitConverter.ToInt32(wave, 24), BitConverter.ToInt32(wave, 28)));
        Assert.Equal((2, 16), (BitConverter.ToInt16(wave, 32), BitConverter.ToInt16(wave, 34)));
        Assert.Equal("data", Encoding.ASCII.GetString(wave, 36, 4));
        Assert.Equal(samples * 2, BitConverter.ToInt32(wave, 40));
    }

    [Theory]
    [InlineData(CheatSound.On, 0, 60, 660)]
    [InlineData(CheatSound.On, 60, 60, 880)]
    [InlineData(CheatSound.Off, 0, 60, 880)]
    [InlineData(CheatSound.Off, 60, 60, 660)]
    [InlineData(CheatSound.Error, 0, 80, 220)]
    [InlineData(CheatSound.Error, 120, 80, 220)]
    public void Tone_HasTheRightFrequency(CheatSound sound, int start, int length, double frequency)
    {
        ReadOnlySpan<short> tone = Samples(sound).AsSpan(start * SamplesPerMillisecond + 20, length * SamplesPerMillisecond - 40);
        int crossings = 0;
        for (int i = 1; i < tone.Length; i++)
        {
            crossings += (tone[i - 1] < 0) != (tone[i] < 0) ? 1 : 0;
        }

        double measured = crossings / 2.0 / (tone.Length / 44100.0);
        Assert.InRange(measured, frequency * 0.95, frequency * 1.05);
    }

    [Theory]
    [InlineData(CheatSound.On)]
    [InlineData(CheatSound.Off)]
    [InlineData(CheatSound.Error)]
    public void Wave_IsQuietAndDoesNotClick(CheatSound sound)
    {
        short[] samples = Samples(sound);

        Assert.InRange(samples.Max(s => Math.Abs((int)s)), short.MaxValue / 5, short.MaxValue / 4);
        Assert.Equal((0, 0), (samples[0], samples[^1]));

        // A click is a jump. At 880 Hz and a quarter of the scale, neighbours differ by less than 1100.
        Assert.True(samples.Zip(samples.Skip(1), (a, b) => Math.Abs(a - b)).Max() < 1100);
    }

    [Fact]
    public void NoSoundDevice_IsLoggedOnce()
    {
        var log = new ActivityLog(TimeProvider.System);
        var sounds = new CheatSounds(log, _ => false);

        sounds.Play(CheatSound.On);
        sounds.Play(CheatSound.Error);

        Assert.Equal(LogLevel.Warning, Assert.Single(log.Entries).Level);
    }

    [Fact]
    public void Play_UsesTheSoundThatWasAskedFor()
    {
        var played = new List<byte[]>();
        var sounds = new CheatSounds(new ActivityLog(TimeProvider.System), wave =>
        {
            byte[] bytes = new byte[HeaderSize + 1000];
            Marshal.Copy(wave, bytes, 0, bytes.Length);
            played.Add(bytes);
            return true;
        });

        foreach (CheatSound sound in Enum.GetValues<CheatSound>())
        {
            sounds.Play(sound);
            Assert.Equal(CheatSounds.CreateWave(sound)[..played[^1].Length], played[^1]);
        }

        Assert.Equal(3, played.Select(Convert.ToHexString).Distinct().Count());
    }

    private static short[] Samples(CheatSound sound) =>
        MemoryMarshal.Cast<byte, short>(CheatSounds.CreateWave(sound).AsSpan(HeaderSize)).ToArray();
}
