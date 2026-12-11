using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>
/// The component-free topology a restored <c>GraphPlan</c> is rebuilt from.
/// </summary>
/// <remarks>
/// Descriptor ids in <see cref="NodeIds"/>, <see cref="SnapshotEdge.SenderNodeId"/>, loops and node plans are the
/// same snapshot-local ids as <see cref="WorkflowSnapshot.Components"/>. Nothing here names a component, so the
/// plan survives a change in how the engine numbers its nodes.
/// </remarks>
public sealed class SnapshotPlan
{
    /// <summary>The execution mode, as a <c>GraphMode</c> value.</summary>
    public int Mode { get; set; }

    /// <summary>The graph capabilities, as a <c>GraphCapabilities</c> bit set.</summary>
    public int Capabilities { get; set; }

    /// <summary>The node descriptor ids in plan order.</summary>
    public List<int> NodeIds { get; set; } = [];

    /// <summary>One entry per node, in the same order as <see cref="NodeIds"/>.</summary>
    public List<SnapshotNodePlan> NodePlans { get; set; } = [];

    /// <summary>The directed edges.</summary>
    public List<SnapshotEdge> Edges { get; set; } = [];

    /// <summary>The loop regions; empty for an acyclic plan.</summary>
    public List<SnapshotLoop> Loops { get; set; } = [];
}
