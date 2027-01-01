namespace MyTrainer.Core.Safety;

/// <summary>Consulted immediately before every write to another process.</summary>
public interface IWriteGate
{
    /// <summary>Throws <see cref="Memory.WriteBlockedException"/> unless a recent check found no anti-cheat.</summary>
    void EnsureAllowed();
}
