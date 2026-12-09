using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Base node handler that forwards every method to the next handler.</summary>
public abstract class NodeScopeHandlerBase : INodeScopeHandler
{
    /// <inheritdoc />
    public virtual Task<object?> ReceiveAsync(
        INodeComponent node, ITaskContext context, NodeReceiveNext next, CancellationToken cancellationToken)
        => next(node, context, cancellationToken);

    /// <inheritdoc />
    public virtual Task<bool> AccessAsync(
        INodeComponent node, IAccessContext context, NodeAccessNext next, CancellationToken cancellationToken)
        => next(node, context, cancellationToken);

    /// <inheritdoc />
    public virtual Task BroadcastAsync(
        INodeComponent node, object? parameter, NodeAsyncNext next, CancellationToken cancellationToken)
        => next(node, parameter, cancellationToken);

    /// <inheritdoc />
    public virtual Task ReverseBroadcastAsync(
        INodeComponent node, object? parameter, NodeAsyncNext next, CancellationToken cancellationToken)
        => next(node, parameter, cancellationToken);

    /// <inheritdoc />
    public virtual void CreateSlot(INodeComponent node, ISlotComponent slot, NodeSlotNext next)
        => next(node, slot);

    /// <inheritdoc />
    public virtual void Move(INodeComponent node, Offset offset, NodeOffsetNext next)
        => next(node, offset);

    /// <inheritdoc />
    public virtual void MoveBy(INodeComponent node, double horizontal, double vertical, NodeMoveByNext next)
        => next(node, horizontal, vertical);

    /// <inheritdoc />
    public virtual void SetAnchor(INodeComponent node, Anchor anchor, NodeAnchorNext next)
        => next(node, anchor);

    /// <inheritdoc />
    public virtual void SetSize(INodeComponent node, Size size, NodeSizeNext next)
        => next(node, size);

    /// <inheritdoc />
    public virtual void Delete(INodeComponent node, NodeActionNext next) => next(node);
}
