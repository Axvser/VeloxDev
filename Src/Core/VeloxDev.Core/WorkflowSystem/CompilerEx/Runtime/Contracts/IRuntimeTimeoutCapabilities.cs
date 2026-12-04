using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// Optional timeout policy for one node drive. Returning <see langword="null"/> means the node is not bounded.
/// </summary>
/// <remarks>
/// The engine races the node's <see cref="INodeHelper.ReceiveAsync"/> against this bound; a timeout enters the
/// ordinary node-failure path, so retry and redirect policies see a <see cref="TimeoutException"/>.
/// </remarks>
public interface INodeTimeoutPolicy
{
    /// <summary>The bound for this node, or <see langword="null"/> when it has none.</summary>
    /// <param name="node">The node about to be driven.</param>
    /// <param name="context">The run session driving it.</param>
    TimeSpan? TimeoutFor(INodeComponent node, IRuntimeContext context);
}

/// <summary>
/// Optional engine timeout capabilities: one bound for the whole run and one for each node drive.
/// </summary>
/// <remarks>
/// Kept off <see cref="IRuntimeCapabilities"/> so an existing external implementation of that contract keeps
/// compiling. The engine resolves it from the context; a context that does not implement it has no timeouts.
/// </remarks>
public interface IRuntimeTimeoutCapabilities
{
    /// <summary>The bound for the whole run, or <see langword="null"/> when it has none.</summary>
    TimeSpan? RunTimeout { get; }

    /// <summary>A fallback bound for every node drive, or <see langword="null"/> when none.</summary>
    TimeSpan? NodeTimeout { get; }

    /// <summary>A per-node bound that takes precedence over <see cref="NodeTimeout"/>, or <see langword="null"/>.</summary>
    INodeTimeoutPolicy? NodeTimeoutPolicy { get; }
}
