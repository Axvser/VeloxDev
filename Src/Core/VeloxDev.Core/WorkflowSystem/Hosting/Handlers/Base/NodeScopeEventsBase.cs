using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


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
