using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>One loop region of a <see cref="SnapshotPlan"/>.</summary>
public sealed class SnapshotLoop
{
    /// <summary>The region id, unique within the plan.</summary>
    public int Id { get; set; }

    /// <summary>The header node's descriptor id.</summary>
    public int HeaderNodeId { get; set; }

    /// <summary>The region members' descriptor ids, header included.</summary>
    public List<int> BodyNodeIds { get; set; } = [];

    /// <summary>The feedback edges' plan ids.</summary>
    public List<int> BackEdgeIds { get; set; } = [];

    /// <summary>The entries of a multi-entry or cyclic-cluster region; empty for a natural region.</summary>
    public List<SnapshotLoopEntry> Entries { get; set; } = [];

    /// <summary>The enclosing region id, or <c>-1</c> for a top-level region.</summary>
    public int ParentId { get; set; } = -1;

    /// <summary>The nesting depth; <c>0</c> for a top-level region.</summary>
    public int Depth { get; set; }

    /// <summary>The iteration cap.</summary>
    public int MaxIterations { get; set; } = 1000;

    /// <summary>The termination behavior, as a <c>LoopPolicyKind</c> value.</summary>
    public int Policy { get; set; }

    /// <summary>The region kind, as a <c>LoopRegionKind</c> value.</summary>
    public int Kind { get; set; }
}
