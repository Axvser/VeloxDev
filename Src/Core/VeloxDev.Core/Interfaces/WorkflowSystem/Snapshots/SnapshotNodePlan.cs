using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>The per-node metadata of a <see cref="SnapshotPlan"/>.</summary>
public sealed class SnapshotNodePlan
{
    /// <summary>The node's descriptor id.</summary>
    public int NodeId { get; set; }

    /// <summary>The global drive order.</summary>
    public int Order { get; set; }

    /// <summary>The descriptor ids of the upstream sources a join aggregates.</summary>
    public List<int> InputNodeIds { get; set; } = [];

    /// <summary>The join behavior, as a <c>JoinPolicyKind</c> value.</summary>
    public int JoinPolicy { get; set; }

    /// <summary>
    /// The activation mask as one zero/non-zero bit per incoming edge, in edge plan order.
    /// </summary>
    public int[] ActivationBits { get; set; } = [];

    /// <summary>The strongly connected component id, or <c>-1</c> when acyclic.</summary>
    public int SccId { get; set; } = -1;

    /// <summary>The enclosing loop region ids, outermost to innermost.</summary>
    public List<int> LoopPath { get; set; } = [];

    /// <summary>The innermost enclosing region id, or <c>-1</c> outside every loop.</summary>
    public int InnermostLoopRegionId { get; set; } = -1;

    /// <summary>The region this node heads, or <c>-1</c> when it heads none.</summary>
    public int LoopHeaderRegionId { get; set; } = -1;

    /// <summary>Whether the node has no outgoing edges.</summary>
    public bool IsSink { get; set; }

    /// <summary>Whether the node is the header of a loop region.</summary>
    public bool IsLoopHeader { get; set; }

    /// <summary>The multi-entry region entries whose body contains this node.</summary>
    public List<int> LoopEntryIds { get; set; } = [];
}
