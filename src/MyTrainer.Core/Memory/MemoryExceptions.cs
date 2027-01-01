using MyTrainer.Core.Safety;

namespace MyTrainer.Core.Memory;

/// <summary>The anti-cheat gate refused a write.</summary>
public sealed class WriteBlockedException(GuardResult result)
    : Exception($"Writing is not allowed: {result.Status}{(result.Detection is null ? "" : $" ({result.Detection})")}.")
{
    public GuardStatus Status { get; } = result.Status;
}
