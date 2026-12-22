using System;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>Graph-scoped tree method customization. Every method receives the continuation to call.</summary>
public interface ITreeScopeHandler
{
    /// <summary>Creates a link between two slots.</summary>
    ILinkComponent CreateLink(
        ITreeComponent tree, ISlotComponent sender, ISlotComponent receiver, TreeCreateLinkNext next);

    /// <summary>Creates the provisional link shown while a connection is being built.</summary>
    ILinkComponent CreateVirtualLink(ITreeComponent tree, TreeVirtualLinkNext next);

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
