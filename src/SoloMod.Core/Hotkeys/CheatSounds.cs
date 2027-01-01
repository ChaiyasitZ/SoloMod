using System.Buffers.Binary;
using System.Runtime.InteropServices;
using SoloMod.Core.Diagnostics;
using SoloMod.Core.Memory;

namespace SoloMod.Core.Hotkeys;

/// <summary>Short tones that are calculated, so there are no sound files.</summary>
public sealed class CheatSounds : ICheatSounds
{
    private const int SampleRate = 44100;
    private const int HeaderSize = 44;
    private const int FadeSamples = SampleRate * 5 / 1000;
    private const double Volume = 0.25;

    /// <summary>Never freed, because Windows still reads a sound after <see cref="Play"/> has returned.</summary>
    private static readonly Dictionary<CheatSound, nint> Waves = Enum.GetValues<CheatSound>().ToDictionary(s => s, Allocate);

    private readonly ActivityLog _log;
    private readonly Func<nint, bool> _play;
    private int _hasFailed;

    public CheatSounds(ActivityLog log)
        : this(log, wave => NativeMethods.PlaySound(
            wave, 0, NativeMethods.SoundMemory | NativeMethods.SoundAsync | NativeMethods.SoundNoDefault))
    {
    }

    internal CheatSounds(ActivityLog log, Func<nint, bool> play)
    {
        _log = log;
        _play = play;
    }

    public void Play(CheatSound sound)
    {
        if (!_play(Waves[sound]) && Interlocked.Exchange(ref _hasFailed, 1) == 0)
        {
            _log.Write(LogLevel.Warning, "Sounds cannot be played. The hotkeys work without them.");
        }
    }

    /// <summary>A WAV file with 16-bit mono samples.</summary>
    internal static byte[] CreateWave(CheatSound sound)
    {
        (int Frequency, int Milliseconds)[] tones = sound switch
        {
            CheatSound.On => [(660, 60), (880, 60)],
            CheatSound.Off => [(880, 60), (660, 60)],
            _ => [(220, 80), (0, 40), (220, 80)],
        };
        short[] samples = [.. tones.SelectMany(t => CreateTone(t.Frequency, t.Milliseconds))];

        byte[] wave = new byte[HeaderSize + samples.Length * sizeof(short)];
        Span<byte> header = wave;
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], wave.Length - 8);
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16); // Size of the format
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], 1); // Mono
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], SampleRate * sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16); // Bits
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], samples.Length * sizeof(short));
        MemoryMarshal.AsBytes(samples.AsSpan()).CopyTo(header[HeaderSize..]);
        return wave;
    }

    /// <summary>Starts and ends at zero, because a jump would be heard as a click.</summary>
    private static IEnumerable<short> CreateTone(int frequency, int milliseconds)
    {
        int count = SampleRate * milliseconds / 1000;
        return Enumerable.Range(0, count).Select(i =>
        {
            double fade = Math.Min(1, Math.Min(i, count - 1 - i) / (double)FadeSamples);
            return (short)(Math.Sin(2 * Math.PI * frequency * i / SampleRate) * fade * Volume * short.MaxValue);
        });
    }

    private static nint Allocate(CheatSound sound)
    {
        byte[] wave = CreateWave(sound);
        nint memory = Marshal.AllocHGlobal(wave.Length);
        Marshal.Copy(wave, 0, memory, wave.Length);
        return memory;
    }
}
