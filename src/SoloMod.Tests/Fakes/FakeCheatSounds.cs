using System.Collections.Concurrent;
using SoloMod.Core.Hotkeys;

namespace SoloMod.Tests.Fakes;

public sealed class FakeCheatSounds : ICheatSounds
{
    public ConcurrentQueue<CheatSound> Played { get; } = new();

    public void Play(CheatSound sound) => Played.Enqueue(sound);
}
