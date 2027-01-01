using SoloMod.Core.Safety;

namespace SoloMod.Core.Memory;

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

/// <summary>The code is not what the cheat expects, so the game was probably updated. Nothing was written.</summary>
public sealed class CodeMismatchException(nuint address)
    : Exception($"The code at 0x{address:X} is not the expected code.");

/// <summary>A game thread was inside the code on every attempt. Nothing was written.</summary>
public sealed class CodeBusyException(nuint address)
    : Exception($"The code at 0x{address:X} was in use on every attempt.");

/// <summary>Two patches would change the same code.</summary>
public sealed class PatchConflictException(string message) : Exception(message);

/// <summary>The user has not confirmed that they are playing alone and offline.</summary>
public sealed class ConsentRequiredException()
    : Exception("Confirm that you are playing alone and offline before attaching.");

public sealed class ModuleNotFoundException(string moduleName)
    : Exception($"Module '{moduleName}' is not loaded in the game.");

/// <summary>The pattern does not identify the code clearly, so nothing was written.</summary>
public sealed class PatternMatchException(int expected, int found)
    : Exception($"The pattern was found {found} times instead of {expected}.")
{
    public int Expected { get; } = expected;

    public int Found { get; } = found;
}

/// <summary>The instruction that was found does not lead to a place inside its own module.</summary>
public sealed class PointerTargetException(nuint instruction)
    : Exception($"The instruction at 0x{instruction:X} does not point into its module.");
