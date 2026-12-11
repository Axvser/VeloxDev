using System.Runtime.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One directed edge of an <see cref="IExecutionPlan"/>.
/// </summary>
/// <remarks>
/// <see cref="Id"/> indexes the plan's edge list and is the runtime handle. <see cref="Key"/> is the stable,
/// structural identity used by checkpoints, where node references cannot be written down.
/// </remarks>
public sealed class PlanEdge
{
    /// <summary>Creates an empty edge for the archive reader.</summary>
    public PlanEdge()
    {
    }

    /// <summary>Creates an edge.</summary>
    /// <param name="id">The edge index within the plan.</param>
    /// <param name="key">The stable checkpoint key.</param>
    /// <param name="sender">The source node.</param>
    /// <param name="receiver">The destination node.</param>
    /// <param name="senderSlot">The source slot, when known.</param>
    /// <param name="receiverSlot">The destination slot, when known.</param>
    /// <param name="routeKey">The router key for a conditional edge; <see langword="null"/> for a plain edge.</param>
    /// <param name="isConditional">Whether the edge's presence depends on a condition or route key.</param>
    /// <param name="isBackEdge">Whether the edge closes a loop region.</param>
    /// <param name="requiresRuntimeValidation">
    /// Whether the edge must ask <see cref="RuntimeValidateEdgeSignal"/> before it may deliver.
    /// </param>
    /// <param name="loopRegionId">The owning loop region, or <c>-1</c> outside any loop.</param>
    public PlanEdge(
        int id,
        string key,
        INodeComponent sender,
        INodeComponent receiver,
        ISlotComponent? senderSlot = null,
        ISlotComponent? receiverSlot = null,
        object? routeKey = null,
        bool isConditional = false,
        bool isBackEdge = false,
        bool requiresRuntimeValidation = false,
        int loopRegionId = -1)
    {
        Id = id;
        Key = key;
        Sender = sender;
        Receiver = receiver;
        SenderSlot = senderSlot;
        ReceiverSlot = receiverSlot;
        RouteKey = routeKey;
        IsConditional = isConditional;
        IsBackEdge = isBackEdge;
        RequiresRuntimeValidation = requiresRuntimeValidation;
        LoopRegionId = loopRegionId;
    }

    /// <summary>The edge index within <see cref="IExecutionPlan.Edges"/>.</summary>
    public int Id { get; set; }

    /// <summary>The stable checkpoint key, typically <c>"senderKey-&gt;receiverKey#ordinal"</c>.</summary>
    public string Key { get; set; } = "";

    /// <summary>The source node.</summary>
    public INodeComponent Sender { get; set; } = null!;

    /// <summary>The destination node.</summary>
    public INodeComponent Receiver { get; set; } = null!;

    /// <summary>The source slot, when the edge was built from a slot connection.</summary>
    public ISlotComponent? SenderSlot { get; set; }

    /// <summary>The destination slot, when the edge was built from a slot connection.</summary>
    public ISlotComponent? ReceiverSlot { get; set; }

    /// <summary>The router key that activates a conditional edge; <see langword="null"/> on a plain edge.</summary>
    public object? RouteKey { get; set; }

    /// <summary>
    /// <see cref="RouteKey"/>'s type, recorded by the compiler only when the key is an enum — an enum in an
    /// <c>object</c> member comes back from JSON as its number, and a dynamic router would then match no edge.
    /// <c>null</c> for every other key kind, which round-trips as itself.
    /// </summary>
    public string? RouteKeyTypeName { get; set; }

    /// <summary>Restores an enum key after loading; every member is populated before this runs.</summary>
    [OnDeserialized]
    internal void NormalizeRouteKey(StreamingContext _)
        => RouteKey = CompileKeyNormalizer.Normalize(RouteKey, RouteKeyTypeName);

    /// <summary>Whether the edge's presence depends on a condition or route key.</summary>
    public bool IsConditional { get; set; }

    /// <summary>Whether the edge is part of a loop region's feedback path.</summary>
    public bool IsBackEdge { get; set; }

    /// <summary>Whether the executor must ask <see cref="RuntimeValidateEdgeSignal"/> before delivering.</summary>
    public bool RequiresRuntimeValidation { get; set; }

    /// <summary>The owning <see cref="LoopRegion.Id"/>, or <c>-1</c> outside any loop.</summary>
    public int LoopRegionId { get; set; } = -1;
}
