using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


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
