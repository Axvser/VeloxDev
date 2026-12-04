using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The engine-owned execution state of a runtime session: compile bindings, the node being driven, the
/// completed-node list and the checkpoint snapshot. Implement this alongside <see cref="IRuntimeContext"/> when
/// the session wants checkpointing and compensation to work.
/// </summary>
/// <remarks>
/// Branches forward this state to their session, except for the members that are branch-local
/// (<see cref="CurrentNode"/>, <see cref="ReportedLevel"/>).
/// </remarks>
public interface IRuntimeExecutionState
{
    /// <summary>The graph's compile binding table, written once at the start of a run.</summary>
    IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? CompileBindings { get; set; }

    /// <summary>The node currently being driven; branch-local in a fan-out.</summary>
    INodeComponent? CurrentNode { get; set; }

    /// <summary>What the most recent drive reported; branch-local in a fan-out.</summary>
    ExecutionReportLevel? ReportedLevel { get; set; }

    /// <summary>The nodes driven this run and what they produced, in drive order.</summary>
    IReadOnlyList<(INodeComponent Node, object? Output)> CompletedThisRun { get; }

    /// <summary>How many distinct nodes have been driven this run.</summary>
    int CompletedCount { get; }

    /// <summary>Incremented on every output registration; the checkpoint save dedupe key.</summary>
    int CompletedVersion { get; }

    /// <summary>The registration version captured by the last successful checkpoint save.</summary>
    int LastCheckpointVersion { get; set; }

    /// <summary>How many completed nodes may accumulate between checkpoint saves.</summary>
    int CheckpointInterval { get; }

    /// <summary>The ordered node/key table a checkpoint snapshot is built from.</summary>
    IReadOnlyList<(INodeComponent Node, string Key)>? CheckpointNodes { get; set; }

    /// <summary>Builds the O(1) key/shape index for <see cref="CheckpointNodes"/>.</summary>
    void BuildCheckpointIndex(IReadOnlyList<(INodeComponent Node, string Key)> nodes);

    /// <summary>Creates the checkpoint snapshot for the current state.</summary>
    ExecutionCheckpoint Snapshot();

    /// <summary>Reads a preserved output registered by a previous pass.</summary>
    bool TryGetRegisteredOutput(INodeComponent node, out object? value);

    /// <summary>Hands a node's own report to the host's error sink, when one is configured.</summary>
    Task ReportNodeAsync(INodeComponent? node, ExecutionReportLevel level, string message);
}
