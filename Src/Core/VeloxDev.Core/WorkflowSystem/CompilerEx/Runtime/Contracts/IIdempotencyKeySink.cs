namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// Optional write side of <see cref="IIdempotentTaskContext"/>: the engine assigns the key through this
/// interface, so a node-facing implementation only has to expose the read side.
/// </summary>
public interface IIdempotencyKeySink
{
    /// <summary>The stable key of the node being driven; assigned by the engine.</summary>
    string? CurrentIdempotencyKey { set; }
}
