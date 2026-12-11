using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>The position/type table <c>ExecutionCheckpoint.Rekey</c> needs after a restore.</summary>
public sealed class SnapshotBinding
{
    /// <summary>The node's descriptor id.</summary>
    public int NodeId { get; set; }

    /// <summary>The node's stable checkpoint key at capture time.</summary>
    public string NodeKey { get; set; } = "";

    /// <summary>The node's plan drive order.</summary>
    public int Order { get; set; }

    /// <summary>The descriptor ids of the join inputs.</summary>
    public List<int> InputNodeIds { get; set; } = [];
}
