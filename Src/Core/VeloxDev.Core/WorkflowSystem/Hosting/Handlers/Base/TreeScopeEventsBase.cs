using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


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
