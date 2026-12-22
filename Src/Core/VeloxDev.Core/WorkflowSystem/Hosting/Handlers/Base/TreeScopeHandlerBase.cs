using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Base tree handler that forwards every method to the next handler.</summary>
public abstract class TreeScopeHandlerBase : ITreeScopeHandler
{
    /// <inheritdoc />
    public virtual ILinkComponent CreateLink(
        ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver, TreeCreateLinkNext next)
        => next(tree, sender, receiver);

    /// <inheritdoc />
    public virtual ILinkComponent CreateVirtualLink(ITreeComponent tree, TreeVirtualLinkNext next)
        => next(tree);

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
