namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The stable diagnostic codes a plan compiler and executor use in <see cref="PlanDiagnostic"/>.
/// </summary>
public static class PlanDiagnosticCodes
{
    /// <summary>A PNFJ mode was requested but the structured parser refused the graph.</summary>
    public const string GraphNotPnfj = "GraphNotPnfj";

    /// <summary>The graph is not properly nested fork-join; the message names the first offending edge.</summary>
    public const string UnsupportedGraphShape = "UnsupportedGraphShape";

    /// <summary>The graph contains a cycle the selected mode does not support.</summary>
    public const string GraphContainsCycle = "GraphContainsCycle";

    /// <summary>
    /// The requested <see cref="CompileRole"/> cannot compile the detected graph class —
    /// for example, a Terminal target whose ancestor cone is cyclic has no finite forward decomposition.
    /// </summary>
    public const string UnsupportedCompileRole = "UnsupportedCompileRole";

    /// <summary>A series-parallel mode was requested but the reduction failed.</summary>
    public const string GraphNotSeriesParallel = "GraphNotSeriesParallel";

    /// <summary>The series-parallel reduction was skipped because the topology exceeds its configured analysis bound.</summary>
    public const string SeriesParallelLimitExceeded = "SeriesParallelLimitExceeded";

    /// <summary>The graph violates a structural rule.</summary>
    public const string GraphShapeViolation = "GraphShapeViolation";

    /// <summary>A strongly connected component has neither a guard nor a finite bound.</summary>
    public const string UnboundedCycle = "UnboundedCycle";

    /// <summary>
    /// A cyclic component cannot be represented as loop entries at all. Natural loops stay natural; overlapping or
    /// uncovered components become a multi-entry region instead and report <see cref="LoopForestMultiEntry"/>.
    /// </summary>
    public const string LoopForestIrreducible = "LoopForestIrreducible";

    /// <summary>
    /// A cyclic component was compiled as one multi-entry or cyclic-cluster region because its loops share or fail
    /// to cover the component. Iterations are tracked per entry, and a redirect into the region restarts all entries.
    /// </summary>
    public const string LoopForestMultiEntry = "LoopForestMultiEntry";

    /// <summary>A runtime loop hit its iteration cap.</summary>
    public const string LoopLimitExceeded = "LoopLimitExceeded";

    /// <summary>A token-driven run exhausted its per-node or total-step bound.</summary>
    public const string GraphIterationLimitExceeded = "GraphIterationLimitExceeded";

    /// <summary>No progress is possible while nodes are still pending.</summary>
    public const string DagDeadlock = "DagDeadlock";

    /// <summary>A join policy could not be inferred and none was supplied.</summary>
    public const string AmbiguousJoin = "AmbiguousJoin";

    /// <summary>Redirect was requested off a dominator or in a cyclic graph.</summary>
    public const string RedirectUnsupported = "RedirectUnsupported";

    /// <summary>
    /// An arbitrary redirect reset a coarse scope — a multi-entry or cyclic-cluster region — so more of the graph
    /// restarts than the target alone. External side effects are not compensated.
    /// </summary>
    public const string RedirectCoarseScope = "RedirectCoarseScope";

    /// <summary>Checkpoint resume was requested for a mode or state that cannot be snapshotted.</summary>
    public const string PlanCheckpointUnsupported = "PlanCheckpointUnsupported";

    /// <summary>A token queue exceeded its configured bound.</summary>
    public const string TokenOverflow = "TokenOverflow";
}
