using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Graph- or run-scoped node method customization.</summary>
public interface INodeScopeHandler
{
    /// <summary>Drives one node receive.</summary>
    Task<object?> ReceiveAsync(
        INodeComponent node, ITaskContext context, NodeReceiveNext next, CancellationToken cancellationToken);

    /// <summary>Validates one dataflow access.</summary>
    Task<bool> AccessAsync(
        INodeComponent node, IAccessContext context, NodeAccessNext next, CancellationToken cancellationToken);

    /// <summary>Broadcasts a value forward.</summary>
    Task BroadcastAsync(
        INodeComponent node, object? parameter, NodeAsyncNext next, CancellationToken cancellationToken);

    /// <summary>Broadcasts a value in reverse.</summary>
    Task ReverseBroadcastAsync(
        INodeComponent node, object? parameter, NodeAsyncNext next, CancellationToken cancellationToken);

    /// <summary>Adds a slot to the node.</summary>
    void CreateSlot(INodeComponent node, ISlotComponent slot, NodeSlotNext next);

    /// <summary>Moves the node by an offset.</summary>
    void Move(INodeComponent node, Offset offset, NodeOffsetNext next);

    /// <summary>Moves the node by a view-space delta.</summary>
    void MoveBy(INodeComponent node, double horizontal, double vertical, NodeMoveByNext next);

    /// <summary>Sets the node's anchor.</summary>
    void SetAnchor(INodeComponent node, Anchor anchor, NodeAnchorNext next);

    /// <summary>Sets the node's size.</summary>
    void SetSize(INodeComponent node, Size size, NodeSizeNext next);

    /// <summary>Deletes the node.</summary>
    void Delete(INodeComponent node, NodeActionNext next);
}
