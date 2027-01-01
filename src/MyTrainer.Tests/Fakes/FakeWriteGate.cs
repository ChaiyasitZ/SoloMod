using MyTrainer.Core.Memory;
using MyTrainer.Core.Safety;

namespace MyTrainer.Tests.Fakes;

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
