using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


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
