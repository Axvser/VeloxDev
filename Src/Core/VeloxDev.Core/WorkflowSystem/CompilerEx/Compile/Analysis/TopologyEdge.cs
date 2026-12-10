using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One edge of an <see cref="VeloxDev.WorkflowSystem.IGraphTopology"/>: the compile-time structural fact.
/// </summary>
/// <remarks>
/// Runtime <c>Id</c> / <c>Key</c> are assigned later by the plan emitter; this type stays a pure topology edge.
/// </remarks>
public readonly record struct TopologyEdge(
    INodeComponent Sender,
    INodeComponent Receiver,
    ISlotComponent? SenderSlot,
    ISlotComponent? ReceiverSlot,
    object? RouteKey,
    bool IsConditional);
