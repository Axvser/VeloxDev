namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>One directed edge of a <see cref="SnapshotPlan"/>.</summary>
public sealed class SnapshotEdge
{
    /// <summary>The edge index within the plan.</summary>
    public int Id { get; set; }

    /// <summary>The stable checkpoint key.</summary>
    public string Key { get; set; } = "";

    /// <summary>The sender node's descriptor id.</summary>
    public int SenderNodeId { get; set; }

    /// <summary>The receiver node's descriptor id.</summary>
    public int ReceiverNodeId { get; set; }

    /// <summary>The sender slot's descriptor id, or <c>-1</c> when unbound.</summary>
    public int SenderSlotId { get; set; } = -1;

    /// <summary>The receiver slot's descriptor id, or <c>-1</c> when unbound.</summary>
    public int ReceiverSlotId { get; set; } = -1;

    /// <summary>The router key for a conditional edge.</summary>
    public object? RouteKey { get; set; }

    /// <summary>
    /// The enum type name recorded beside an enum route key, so the key can be restored after JSON degraded it to
    /// its underlying number. <see langword="null"/> for every other key kind.
    /// </summary>
    public string? RouteKeyTypeName { get; set; }

    /// <summary>Whether the edge's presence depends on a condition or route key.</summary>
    public bool IsConditional { get; set; }

    /// <summary>Whether the edge closes a loop region.</summary>
    public bool IsBackEdge { get; set; }

    /// <summary>Whether the executor must ask <c>RuntimeValidateEdgeSignal</c> before delivering.</summary>
    public bool RequiresRuntimeValidation { get; set; }

    /// <summary>The owning loop region id, or <c>-1</c> outside any loop.</summary>
    public int LoopRegionId { get; set; } = -1;
}
