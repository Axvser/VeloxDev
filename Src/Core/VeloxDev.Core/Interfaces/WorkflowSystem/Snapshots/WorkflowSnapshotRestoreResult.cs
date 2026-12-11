using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>What a restore produced.</summary>
/// <remarks>
/// A restore is all-or-nothing: this object is returned only after every descriptor resolved and every edge, slot,
/// loop and engine topology validated. A failed restore throws and returns nothing.
/// </remarks>
public sealed class WorkflowSnapshotRestoreResult
{
    internal WorkflowSnapshotRestoreResult(
        CompiledGraph? graph,
        ITreeComponent? tree,
        ExecutionCheckpoint? checkpoint,
        IReadOnlyList<INodeComponent> nodes,
        IReadOnlyList<ISlotComponent> slots,
        IReadOnlyList<ILinkComponent> links,
        IReadOnlyList<WorkflowSnapshotDiagnostic> diagnostics)
    {
        Graph = graph;
        Tree = tree;
        Checkpoint = checkpoint;
        Nodes = nodes;
        Slots = slots;
        Links = links;
        Diagnostics = diagnostics;
    }

    /// <summary>The rebuilt graph, or <see langword="null"/> when the document carried no plan.</summary>
    public CompiledGraph? Graph { get; }

    /// <summary>The restored editable tree, or <see langword="null"/> for an engine-scope restore.</summary>
    public ITreeComponent? Tree { get; }

    /// <summary>The checkpoint re-keyed onto the restored nodes, or <see langword="null"/> when none was captured.</summary>
    public ExecutionCheckpoint? Checkpoint { get; }

    /// <summary>The restored nodes, in descriptor order.</summary>
    public IReadOnlyList<INodeComponent> Nodes { get; }

    /// <summary>The restored slots, in descriptor order.</summary>
    public IReadOnlyList<ISlotComponent> Slots { get; }

    /// <summary>The restored links, in descriptor order; empty for an engine-scope restore.</summary>
    public IReadOnlyList<ILinkComponent> Links { get; }

    /// <summary>Non-fatal observations made during the restore.</summary>
    public IReadOnlyList<WorkflowSnapshotDiagnostic> Diagnostics { get; }
}
