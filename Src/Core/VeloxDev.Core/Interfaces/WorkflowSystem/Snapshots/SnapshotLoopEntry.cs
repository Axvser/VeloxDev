using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>One entry of a multi-entry or cyclic-cluster <see cref="SnapshotLoop"/>.</summary>
public sealed class SnapshotLoopEntry
{
    /// <summary>The entry id, unique within the plan.</summary>
    public int Id { get; set; }

    /// <summary>The header node's descriptor id.</summary>
    public int HeaderNodeId { get; set; }

    /// <summary>The entry body's descriptor ids.</summary>
    public List<int> BodyNodeIds { get; set; } = [];

    /// <summary>The feedback edges' plan ids.</summary>
    public List<int> BackEdgeIds { get; set; } = [];

    /// <summary>The entries whose body strictly contains this entry's body.</summary>
    public List<int> ParentEntryIds { get; set; } = [];

    /// <summary>The iteration cap for this entry.</summary>
    public int MaxIterations { get; set; } = 1000;

    /// <summary>The termination behavior, as a <c>LoopPolicyKind</c> value.</summary>
    public int Policy { get; set; }
}
