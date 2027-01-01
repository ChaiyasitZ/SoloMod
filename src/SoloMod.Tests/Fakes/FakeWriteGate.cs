using SoloMod.Core.Memory;
using SoloMod.Core.Safety;

namespace SoloMod.Tests.Fakes;

public sealed class FakeWriteGate : IWriteGate
{
    public GuardStatus Status { get; set; } = GuardStatus.Allowed;

    public void EnsureAllowed()
    {
        if (Status != GuardStatus.Allowed)
        {
            throw new WriteBlockedException(new GuardResult(Status, "test"));
        }
    }
}
