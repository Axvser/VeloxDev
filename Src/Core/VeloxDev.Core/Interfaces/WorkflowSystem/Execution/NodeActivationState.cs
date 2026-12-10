namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The per-node, per-token activation state a general executor tracks.
/// </summary>
/// <remarks>
/// This is a diagnostics and observation value. The live activation table is executor-internal; hosts read the
/// state through <see cref="IPlanRuntimeState"/>.
/// </remarks>
public enum NodeActivationState
{
    /// <summary>The node is not part of the current pass.</summary>
    Inactive = 0,

    /// <summary>The node has an incoming edge that has not arrived yet.</summary>
    Waiting = 1,

    /// <summary>All required edges have arrived; the node can be driven.</summary>
    Ready = 2,

    /// <summary>The node is being driven.</summary>
    Running = 3,

    /// <summary>The node completed for the current token.</summary>
    Completed = 4,

    /// <summary>A join policy or conditional edge removed the node from this pass.</summary>
    Skipped = 5,

    /// <summary>The node drive failed.</summary>
    Failed = 6,

    /// <summary>No progress is possible while the node is still pending.</summary>
    Deadlocked = 7,
}
