using System.Collections.Concurrent;
using MyTrainer.Core.Safety;

namespace MyTrainer.Tests.Fakes;

public sealed class FakeProcessNameSource(params string[] names) : IProcessNameSource
{
    private readonly ConcurrentQueue<string> _names = new(["explorer.exe", "steam.exe", .. names]);

    public Exception? Failure { get; set; }

    public void Add(string name) => _names.Enqueue(name);

    public void Clear() => _names.Clear();

    public IReadOnlyList<string> GetProcessNames() => Failure is null ? [.. _names] : throw Failure;
}
