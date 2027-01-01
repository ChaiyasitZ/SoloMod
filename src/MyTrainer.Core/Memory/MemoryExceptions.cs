using MyTrainer.Core.Safety;

namespace MyTrainer.Core.Memory;

/// <summary>The anti-cheat gate refused a write.</summary>
public sealed class WriteBlockedException(GuardResult result)
    : Exception($"Writing is not allowed: {result.Status}{(result.Detection is null ? "" : $" ({result.Detection})")}.")
{
    public GuardStatus Status { get; } = result.Status;
}

/// <summary>Windows refused the handle, usually because the game runs as administrator and the trainer does not.</summary>
public sealed class ProcessAccessDeniedException(int processId)
    : Exception($"Access to process {processId} was denied.");

public sealed class ProcessNotFoundException(int processId)
    : Exception($"Process {processId} does not exist.");

public sealed class UnsupportedArchitectureException(int processId)
    : Exception($"Process {processId} is not a 64-bit (x64) process.");
