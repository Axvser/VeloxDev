using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// One directed edge of an <see cref="EngineGraph"/>, addressed by the plan edge's id and keyed for checkpoints by
/// its stable string key.
/// </summary>
/// <remarks>
/// <see cref="SenderNodeId"/> and <see cref="ReceiverNodeId"/> are dense engine node ids; a slot id of <c>-1</c>
/// marks an unbound endpoint.
/// </remarks>
public sealed class EngineEdge
{
    internal EngineEdge(
        int id,
        string key,
        int senderNodeId,
        int receiverNodeId,
        int senderSlotId,
        int receiverSlotId,
        object? routeKey,
        bool isConditional,
        bool isBackEdge,
        bool requiresRuntimeValidation,
        int loopRegionId)
    {
        Id = id;
        Key = key;
        SenderNodeId = senderNodeId;
        ReceiverNodeId = receiverNodeId;
        SenderSlotId = senderSlotId;
        ReceiverSlotId = receiverSlotId;
        RouteKey = routeKey;
        IsConditional = isConditional;
        IsBackEdge = isBackEdge;
        RequiresRuntimeValidation = requiresRuntimeValidation;
        LoopRegionId = loopRegionId;
    }

    /// <summary>The edge id, equal to the source <see cref="PlanEdge.Id"/>.</summary>
    public int Id { get; }

    /// <summary>The stable checkpoint key.</summary>
    public string Key { get; }

    /// <summary>The sender engine node id.</summary>
    public int SenderNodeId { get; }

    /// <summary>The receiver engine node id.</summary>
    public int ReceiverNodeId { get; }

    /// <summary>The sender engine slot id, or <c>-1</c> when unbound.</summary>
    public int SenderSlotId { get; }

    /// <summary>The receiver engine slot id, or <c>-1</c> when unbound.</summary>
    public int ReceiverSlotId { get; }

    /// <summary>The router key for a conditional edge; <see langword="null"/> on a plain edge.</summary>
    /// <remarks>Treated as an immutable value; it is the only opaque object on the graph.</remarks>
    public object? RouteKey { get; }

    /// <summary>Whether the edge's presence depends on a condition or route key.</summary>
    public bool IsConditional { get; }

    /// <summary>Whether the edge closes a loop region.</summary>
    public bool IsBackEdge { get; }

    /// <summary>Whether the executor must ask <c>RuntimeValidateEdgeSignal</c> before delivering.</summary>
    public bool RequiresRuntimeValidation { get; }

    /// <summary>The owning loop region id, or <c>-1</c> outside every loop.</summary>
    public int LoopRegionId { get; }
}
