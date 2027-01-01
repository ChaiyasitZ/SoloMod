namespace SoloMod.Tests.Desktop;

/// <summary>
/// These tests take over the screen and the keyboard, so a plain "dotnet test" must not start them. Set the environment
/// variable SOLOMOD_DESKTOP_TESTS to 1 to run them.
/// </summary>
public sealed class DesktopFactAttribute : FactAttribute
{
    public DesktopFactAttribute() => Skip = DesktopTests.SkipReason;
}

public sealed class DesktopTheoryAttribute : TheoryAttribute
{
    public DesktopTheoryAttribute() => Skip = DesktopTests.SkipReason;
}

internal static class DesktopTests
{
    public static string? SkipReason => Environment.GetEnvironmentVariable("SOLOMOD_DESKTOP_TESTS") == "1"
        ? null
        : "Takes over the screen and the keyboard. Set SOLOMOD_DESKTOP_TESTS to 1 to run it.";
}
