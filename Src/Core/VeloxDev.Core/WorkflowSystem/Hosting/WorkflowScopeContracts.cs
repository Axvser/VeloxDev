using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>Continues a node's receive signal down the scope handler chain.</summary>
public delegate Task<object?> NodeReceiveNext(
    INodeComponent node, ITaskContext context, CancellationToken cancellationToken);

/// <summary>Continues a node's access signal down the scope handler chain.</summary>
public delegate Task<bool> NodeAccessNext(
    INodeComponent node, IAccessContext context, CancellationToken cancellationToken);

/// <summary>Continues an asynchronous node signal down the scope handler chain.</summary>
public delegate Task NodeAsyncNext(
    INodeComponent node, object? parameter, CancellationToken cancellationToken);

/// <summary>Continues a tree link-creation signal down the scope handler chain.</summary>
public delegate ILinkComponent TreeCreateLinkNext(
    ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver);

/// <summary>Continues a connection validation down the scope handler chain.</summary>
public delegate bool TreeValidateNext(
    ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver);

/// <summary>Continues a tree signal carrying a node.</summary>
public delegate void TreeNodeNext(ITreeComponent tree, INodeComponent node);

/// <summary>Continues a tree signal carrying a slot.</summary>
public delegate void TreeSlotNext(ITreeComponent tree, ISlotComponent slot);

/// <summary>Continues a tree signal carrying an anchor.</summary>
public delegate void TreeAnchorNext(ITreeComponent tree, Anchor anchor);

/// <summary>Continues a tree signal carrying a pointer position.</summary>
public delegate void TreePointerPositionNext(
    ITreeComponent tree, double horizontal, double vertical);

/// <summary>Continues a tree signal carrying a viewport.</summary>
public delegate void TreeViewportNext(ITreeComponent tree, Viewport viewport);

/// <summary>Continues a tree signal carrying an action pair.</summary>
public delegate void TreeActionPairNext(ITreeComponent tree, IActionPair actionPair);

/// <summary>Continues a tree signal with no payload.</summary>
public delegate void TreeActionNext(ITreeComponent tree);

/// <summary>Continues a node signal carrying a slot.</summary>
public delegate void NodeSlotNext(INodeComponent node, ISlotComponent slot);

/// <summary>Continues a node signal carrying an offset.</summary>
public delegate void NodeOffsetNext(INodeComponent node, Offset offset);

/// <summary>Continues a node signal carrying a view-space delta.</summary>
public delegate void NodeMoveByNext(
    INodeComponent node, double horizontal, double vertical);

/// <summary>Continues a node signal carrying an anchor.</summary>
public delegate void NodeAnchorNext(INodeComponent node, Anchor anchor);

/// <summary>Continues a node signal carrying a size.</summary>
public delegate void NodeSizeNext(INodeComponent node, Size size);

/// <summary>Continues a node signal with no payload.</summary>
public delegate void NodeActionNext(INodeComponent node);

/// <summary>Continues a slot signal carrying a channel.</summary>
public delegate void SlotChannelNext(ISlotComponent slot, SlotChannel channel);

/// <summary>Continues a slot signal with no payload.</summary>
public delegate void SlotActionNext(ISlotComponent slot);

/// <summary>Continues a link signal carrying a curve.</summary>
public delegate void LinkCurveNext(ILinkComponent link, LinkCurve? curve, object? visual);

/// <summary>Continues a link hit-test signal.</summary>
public delegate bool LinkHitNext(ILinkComponent link, double x, double y, double radius);

/// <summary>Continues a link signal with no payload.</summary>
public delegate void LinkActionNext(ILinkComponent link);

/// <summary>
/// Graph-scoped lifecycle handler shared by every component helper. Registering it replaces the old
/// <c>ITreeBehavior</c> / <c>ISlotBehavior</c> / <c>ILinkBehavior</c> install hooks.
/// </summary>
public interface IWorkflowScopeLifecycleHandler
{
    /// <summary>Called after the helper is installed.</summary>
    void Installed(IWorkflowComponent component);

    /// <summary>Called before the helper is uninstalled.</summary>
    void Uninstalling(IWorkflowComponent component);

    /// <summary>Called before the component closes.</summary>
    void Closing(IWorkflowComponent component);

    /// <summary>Closes the component; call <paramref name="next"/> to continue.</summary>
    Task CloseAsync(IWorkflowComponent component, Func<Task> next);

    /// <summary>Called after the component has closed.</summary>
    void Closed(IWorkflowComponent component);
}

/// <summary>Graph-scoped tree method customization. Every method receives the continuation to call.</summary>
public interface ITreeScopeHandler
{
    /// <summary>Creates a link between two slots.</summary>
    ILinkComponent CreateLink(
        ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver, TreeCreateLinkNext next);

    /// <summary>Adds a node to the tree.</summary>
    void CreateNode(ITreeComponent tree, INodeComponent node, TreeNodeNext next);

    /// <summary>Places the connection pointer at an anchor.</summary>
    void SetPointer(ITreeComponent tree, Anchor anchor, TreeAnchorNext next);

    /// <summary>Places the connection pointer at a canvas-local position.</summary>
    void SetPointerPosition(
        ITreeComponent tree, double horizontal, double vertical, TreePointerPositionNext next);

    /// <summary>Rebuilds the visible set for a viewport.</summary>
    void Virtualize(ITreeComponent tree, Viewport viewport, TreeViewportNext next);

    /// <summary>Decides whether a link is allowed.</summary>
    bool ValidateConnection(
        ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver, TreeValidateNext next);

    /// <summary>Starts a connection from a slot.</summary>
    void SendConnection(ITreeComponent tree, ISlotComponent slot, TreeSlotNext next);

    /// <summary>Completes a connection at a slot.</summary>
    void ReceiveConnection(ITreeComponent tree, ISlotComponent slot, TreeSlotNext next);

    /// <summary>Clears the provisional link.</summary>
    void ResetVirtualLink(ITreeComponent tree, TreeActionNext next);

    /// <summary>Submits an action pair to the undo history.</summary>
    void Submit(ITreeComponent tree, IActionPair actionPair, TreeActionPairNext next);

    /// <summary>Redoes the last undone action.</summary>
    void Redo(ITreeComponent tree, TreeActionNext next);

    /// <summary>Undoes the last action.</summary>
    void Undo(ITreeComponent tree, TreeActionNext next);

    /// <summary>Clears the undo history.</summary>
    void ClearHistory(ITreeComponent tree, TreeActionNext next);

    /// <summary>Marks the tree as dirty.</summary>
    void MarkDirty(ITreeComponent tree, TreeActionNext next);
}

/// <summary>Graph-scoped tree event subscription.</summary>
public interface ITreeScopeEvents
{
    /// <summary>Called after a node is added.</summary>
    void NodeAdded(ITreeComponent tree, INodeComponent node);

    /// <summary>Called after a node is removed.</summary>
    void NodeRemoved(ITreeComponent tree, INodeComponent node);

    /// <summary>Called after a link is added.</summary>
    void LinkAdded(ITreeComponent tree, ILinkComponent link);

    /// <summary>Called after a link is removed.</summary>
    void LinkRemoved(ITreeComponent tree, ILinkComponent link);

    /// <summary>Called when an item enters the visible set.</summary>
    void VisibleItemAdded(ITreeComponent tree, IWorkflowComponent item);

    /// <summary>Called when an item leaves the visible set.</summary>
    void VisibleItemRemoved(ITreeComponent tree, IWorkflowComponent item);

    /// <summary>Called before a connection is made; the argument's handle can refuse it.</summary>
    void Connecting(ITreeComponent tree, ConnectionEventArgs args);

    /// <summary>Called after a connection is made.</summary>
    void Connected(ITreeComponent tree, ConnectionEventArgs args);
}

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

/// <summary>Graph-scoped node event subscription.</summary>
public interface INodeScopeEvents
{
    /// <summary>Called after a slot is added to the node.</summary>
    void SlotAdded(INodeComponent node, ISlotComponent slot);

    /// <summary>Called after a slot is removed from the node.</summary>
    void SlotRemoved(INodeComponent node, ISlotComponent slot);

    /// <summary>Called before a node move; the argument's handle can refuse it.</summary>
    void Moving(INodeComponent node, NodeMoveEventArgs args);

    /// <summary>Called after a node move.</summary>
    void Moved(INodeComponent node, NodeMoveEventArgs args);

    /// <summary>Called before a node resize; the argument's handle can refuse it.</summary>
    void Resizing(INodeComponent node, NodeResizeEventArgs args);

    /// <summary>Called after a node resize.</summary>
    void Resized(INodeComponent node, NodeResizeEventArgs args);

    /// <summary>Called before the node is deleted; the argument's handle can refuse it.</summary>
    void Deleting(INodeComponent node, NodeEventArgs args);

    /// <summary>Called after the node is deleted.</summary>
    void Deleted(INodeComponent node, NodeEventArgs args);
}

/// <summary>Graph-scoped slot method customization.</summary>
public interface ISlotScopeHandler
{
    /// <summary>Sets the slot's channel.</summary>
    void SetChannel(ISlotComponent slot, SlotChannel channel, SlotChannelNext next);

    /// <summary>Recomputes the slot's connection state.</summary>
    void UpdateState(ISlotComponent slot, SlotActionNext next);

    /// <summary>Starts a connection from this slot.</summary>
    void SendConnection(ISlotComponent slot, SlotActionNext next);

    /// <summary>Accepts a connection at this slot.</summary>
    void ReceiveConnection(ISlotComponent slot, SlotActionNext next);

    /// <summary>Deletes the slot and its links.</summary>
    void Delete(ISlotComponent slot, SlotActionNext next);
}

/// <summary>Graph-scoped slot event subscription.</summary>
public interface ISlotScopeEvents
{
    /// <summary>Called after a target slot is added.</summary>
    void TargetAdded(ISlotComponent slot, ISlotComponent target);

    /// <summary>Called after a target slot is removed.</summary>
    void TargetRemoved(ISlotComponent slot, ISlotComponent target);

    /// <summary>Called after a source slot is added.</summary>
    void SourceAdded(ISlotComponent slot, ISlotComponent source);

    /// <summary>Called after a source slot is removed.</summary>
    void SourceRemoved(ISlotComponent slot, ISlotComponent source);

    /// <summary>Called before the channel changes; the argument's handle can refuse it.</summary>
    void ChannelChanging(ISlotComponent slot, SlotChannelEventArgs args);

    /// <summary>Called after the channel changed.</summary>
    void ChannelChanged(ISlotComponent slot, SlotChannelEventArgs args);
}

/// <summary>Graph-scoped link method customization.</summary>
public interface ILinkScopeHandler
{
    /// <summary>Sets the link curve.</summary>
    void SetCurve(ILinkComponent link, LinkCurve? curve, object? visual, LinkCurveNext next);

    /// <summary>Tests whether a point is within the link's hit area.</summary>
    bool Contains(ILinkComponent link, double x, double y, double radius, LinkHitNext next);

    /// <summary>Deletes the link.</summary>
    void Delete(ILinkComponent link, LinkActionNext next);
}

/// <summary>Graph-scoped link event subscription.</summary>
public interface ILinkScopeEvents
{
    /// <summary>Called after the link curve changed.</summary>
    void CurveChanged(ILinkComponent link);
}

/// <summary>Graph-scoped routed input subscription shared by every component helper.</summary>
public interface IInputScopeHandler
{
    /// <summary>Called when the pointer enters the component.</summary>
    void PointerEntered(IWorkflowComponent component, PointerEnteredEventArgs args);

    /// <summary>Called when the pointer leaves the component.</summary>
    void PointerExited(IWorkflowComponent component, PointerExitedEventArgs args);

    /// <summary>Called while the pointer moves over the component.</summary>
    void PointerMoved(IWorkflowComponent component, PointerMovedEventArgs args);

    /// <summary>Called when a pointer button goes down over the component.</summary>
    void PointerPressed(IWorkflowComponent component, PointerPressedEventArgs args);

    /// <summary>Called when a pointer button comes up over the component.</summary>
    void PointerReleased(IWorkflowComponent component, PointerReleasedEventArgs args);

    /// <summary>Called when the wheel turns over the component.</summary>
    void PointerWheelChanged(IWorkflowComponent component, PointerWheelEventArgs args);

    /// <summary>Called when a key goes down while the component is the target.</summary>
    void KeyDown(IWorkflowComponent component, KeyDownEventArgs args);

    /// <summary>Called when a key comes up while the component is the target.</summary>
    void KeyUp(IWorkflowComponent component, KeyUpEventArgs args);
}

/// <summary>Base lifecycle handler that forwards or ignores every hook.</summary>
public abstract class WorkflowScopeLifecycleHandlerBase : IWorkflowScopeLifecycleHandler
{
    /// <inheritdoc />
    public virtual void Installed(IWorkflowComponent component) { }

    /// <inheritdoc />
    public virtual void Uninstalling(IWorkflowComponent component) { }

    /// <inheritdoc />
    public virtual void Closing(IWorkflowComponent component) { }

    /// <inheritdoc />
    public virtual Task CloseAsync(IWorkflowComponent component, Func<Task> next) => next();

    /// <inheritdoc />
    public virtual void Closed(IWorkflowComponent component) { }
}

/// <summary>Base tree handler that forwards every method to the next handler.</summary>
public abstract class TreeScopeHandlerBase : ITreeScopeHandler
{
    /// <inheritdoc />
    public virtual ILinkComponent CreateLink(
        ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver, TreeCreateLinkNext next)
        => next(tree, sender, receiver);

    /// <inheritdoc />
    public virtual void CreateNode(ITreeComponent tree, INodeComponent node, TreeNodeNext next)
        => next(tree, node);

    /// <inheritdoc />
    public virtual void SetPointer(ITreeComponent tree, Anchor anchor, TreeAnchorNext next)
        => next(tree, anchor);

    /// <inheritdoc />
    public virtual void SetPointerPosition(
        ITreeComponent tree, double horizontal, double vertical, TreePointerPositionNext next)
        => next(tree, horizontal, vertical);

    /// <inheritdoc />
    public virtual void Virtualize(ITreeComponent tree, Viewport viewport, TreeViewportNext next)
        => next(tree, viewport);

    /// <inheritdoc />
    public virtual bool ValidateConnection(
        ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver, TreeValidateNext next)
        => next(tree, sender, receiver);

    /// <inheritdoc />
    public virtual void SendConnection(ITreeComponent tree, ISlotComponent slot, TreeSlotNext next)
        => next(tree, slot);

    /// <inheritdoc />
    public virtual void ReceiveConnection(ITreeComponent tree, ISlotComponent slot, TreeSlotNext next)
        => next(tree, slot);

    /// <inheritdoc />
    public virtual void ResetVirtualLink(ITreeComponent tree, TreeActionNext next) => next(tree);

    /// <inheritdoc />
    public virtual void Submit(ITreeComponent tree, IActionPair actionPair, TreeActionPairNext next)
        => next(tree, actionPair);

    /// <inheritdoc />
    public virtual void Redo(ITreeComponent tree, TreeActionNext next) => next(tree);

    /// <inheritdoc />
    public virtual void Undo(ITreeComponent tree, TreeActionNext next) => next(tree);

    /// <inheritdoc />
    public virtual void ClearHistory(ITreeComponent tree, TreeActionNext next) => next(tree);

    /// <inheritdoc />
    public virtual void MarkDirty(ITreeComponent tree, TreeActionNext next) => next(tree);
}

/// <summary>Base tree event handler that ignores every event.</summary>
public abstract class TreeScopeEventsBase : ITreeScopeEvents
{
    /// <inheritdoc />
    public virtual void NodeAdded(ITreeComponent tree, INodeComponent node) { }

    /// <inheritdoc />
    public virtual void NodeRemoved(ITreeComponent tree, INodeComponent node) { }

    /// <inheritdoc />
    public virtual void LinkAdded(ITreeComponent tree, ILinkComponent link) { }

    /// <inheritdoc />
    public virtual void LinkRemoved(ITreeComponent tree, ILinkComponent link) { }

    /// <inheritdoc />
    public virtual void VisibleItemAdded(ITreeComponent tree, IWorkflowComponent item) { }

    /// <inheritdoc />
    public virtual void VisibleItemRemoved(ITreeComponent tree, IWorkflowComponent item) { }

    /// <inheritdoc />
    public virtual void Connecting(ITreeComponent tree, ConnectionEventArgs args) { }

    /// <inheritdoc />
    public virtual void Connected(ITreeComponent tree, ConnectionEventArgs args) { }
}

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

/// <summary>Base node event handler that ignores every event.</summary>
public abstract class NodeScopeEventsBase : INodeScopeEvents
{
    /// <inheritdoc />
    public virtual void SlotAdded(INodeComponent node, ISlotComponent slot) { }

    /// <inheritdoc />
    public virtual void SlotRemoved(INodeComponent node, ISlotComponent slot) { }

    /// <inheritdoc />
    public virtual void Moving(INodeComponent node, NodeMoveEventArgs args) { }

    /// <inheritdoc />
    public virtual void Moved(INodeComponent node, NodeMoveEventArgs args) { }

    /// <inheritdoc />
    public virtual void Resizing(INodeComponent node, NodeResizeEventArgs args) { }

    /// <inheritdoc />
    public virtual void Resized(INodeComponent node, NodeResizeEventArgs args) { }

    /// <inheritdoc />
    public virtual void Deleting(INodeComponent node, NodeEventArgs args) { }

    /// <inheritdoc />
    public virtual void Deleted(INodeComponent node, NodeEventArgs args) { }
}

/// <summary>Base slot handler that forwards every method to the next handler.</summary>
public abstract class SlotScopeHandlerBase : ISlotScopeHandler
{
    /// <inheritdoc />
    public virtual void SetChannel(ISlotComponent slot, SlotChannel channel, SlotChannelNext next)
        => next(slot, channel);

    /// <inheritdoc />
    public virtual void UpdateState(ISlotComponent slot, SlotActionNext next) => next(slot);

    /// <inheritdoc />
    public virtual void SendConnection(ISlotComponent slot, SlotActionNext next) => next(slot);

    /// <inheritdoc />
    public virtual void ReceiveConnection(ISlotComponent slot, SlotActionNext next) => next(slot);

    /// <inheritdoc />
    public virtual void Delete(ISlotComponent slot, SlotActionNext next) => next(slot);
}

/// <summary>Base slot event handler that ignores every event.</summary>
public abstract class SlotScopeEventsBase : ISlotScopeEvents
{
    /// <inheritdoc />
    public virtual void TargetAdded(ISlotComponent slot, ISlotComponent target) { }

    /// <inheritdoc />
    public virtual void TargetRemoved(ISlotComponent slot, ISlotComponent target) { }

    /// <inheritdoc />
    public virtual void SourceAdded(ISlotComponent slot, ISlotComponent source) { }

    /// <inheritdoc />
    public virtual void SourceRemoved(ISlotComponent slot, ISlotComponent source) { }

    /// <inheritdoc />
    public virtual void ChannelChanging(ISlotComponent slot, SlotChannelEventArgs args) { }

    /// <inheritdoc />
    public virtual void ChannelChanged(ISlotComponent slot, SlotChannelEventArgs args) { }
}

/// <summary>Base link handler that forwards every method to the next handler.</summary>
public abstract class LinkScopeHandlerBase : ILinkScopeHandler
{
    /// <inheritdoc />
    public virtual void SetCurve(ILinkComponent link, LinkCurve? curve, object? visual, LinkCurveNext next)
        => next(link, curve, visual);

    /// <inheritdoc />
    public virtual bool Contains(
        ILinkComponent link, double x, double y, double radius, LinkHitNext next)
        => next(link, x, y, radius);

    /// <inheritdoc />
    public virtual void Delete(ILinkComponent link, LinkActionNext next) => next(link);
}

/// <summary>Base link event handler that ignores every event.</summary>
public abstract class LinkScopeEventsBase : ILinkScopeEvents
{
    /// <inheritdoc />
    public virtual void CurveChanged(ILinkComponent link) { }
}

/// <summary>Base input handler that ignores every input event.</summary>
public abstract class InputScopeHandlerBase : IInputScopeHandler
{
    /// <inheritdoc />
    public virtual void PointerEntered(IWorkflowComponent component, PointerEnteredEventArgs args) { }

    /// <inheritdoc />
    public virtual void PointerExited(IWorkflowComponent component, PointerExitedEventArgs args) { }

    /// <inheritdoc />
    public virtual void PointerMoved(IWorkflowComponent component, PointerMovedEventArgs args) { }

    /// <inheritdoc />
    public virtual void PointerPressed(IWorkflowComponent component, PointerPressedEventArgs args) { }

    /// <inheritdoc />
    public virtual void PointerReleased(IWorkflowComponent component, PointerReleasedEventArgs args) { }

    /// <inheritdoc />
    public virtual void PointerWheelChanged(IWorkflowComponent component, PointerWheelEventArgs args) { }

    /// <inheritdoc />
    public virtual void KeyDown(IWorkflowComponent component, KeyDownEventArgs args) { }

    /// <inheritdoc />
    public virtual void KeyUp(IWorkflowComponent component, KeyUpEventArgs args) { }
}
