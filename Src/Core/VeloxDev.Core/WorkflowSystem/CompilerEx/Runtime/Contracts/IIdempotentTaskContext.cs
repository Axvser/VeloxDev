namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// Optional view of a task context that exposes the stable key of the node being driven.
/// </summary>
/// <remarks>
/// A node can use the key to deduplicate its own side effects: the engine is at-least-once, so a retry or a
/// resumed run may drive the same logical node again. The key is stable across those drives and changes with the
/// run and the node's compile order. It is deliberately separate from <see cref="IRuntimeContext"/> so external
/// implementations of that contract are not forced to add a member.
/// </remarks>
public interface IIdempotentTaskContext
{
    /// <summary>
    /// The stable idempotency key of the node most recently driven; <c>null</c> before the first drive.
    /// </summary>
    string? CurrentIdempotencyKey { get; }
}
