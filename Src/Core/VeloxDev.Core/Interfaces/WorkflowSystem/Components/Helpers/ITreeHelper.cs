using System.Collections.ObjectModel;
using VeloxDev.AI;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;


/// <summary>The behaviour behind an <see cref="ITreeComponent"/>.</summary>
public interface ITreeHelper : IWorkflowHelper
{
    /// <summary>Raised after a node is added.</summary>
    public event EventHandler<INodeComponent>? NodeAdded;

    /// <summary>Raised after a node is removed.</summary>
    public event EventHandler<INodeComponent>? NodeRemoved;

    /// <summary>Raised after a link is added.</summary>
    public event EventHandler<ILinkComponent>? LinkAdded;

    /// <summary>Raised after a link is removed.</summary>
    public event EventHandler<ILinkComponent>? LinkRemoved;

    /// <summary>Raised when an item enters the visible set.</summary>
    public event EventHandler<IWorkflowComponent>? VisibleItemAdded;

    /// <summary>Raised when an item leaves the visible set.</summary>
    public event EventHandler<IWorkflowComponent>? VisibleItemRemoved;

    /// <summary>The items currently inside the visible set.</summary>
    public ObservableCollection<IWorkflowComponent> VisibleItems { get; set; }

    /// <summary>The current viewport.</summary>
    public Viewport Viewport { get; set; }

    /// <summary>Attaches this helper to <paramref name="tree"/>.</summary>
    public void Install(ITreeComponent tree);

    /// <summary>Detaches this helper from <paramref name="tree"/>.</summary>
    public void Uninstall(ITreeComponent tree);

    /// <summary>Adds <paramref name="node"/> to the tree.</summary>
    public void CreateNode(INodeComponent node);

    /// <summary>Creates the link between <paramref name="sender"/> and <paramref name="receiver"/>.</summary>
    public ILinkComponent CreateLink(ISlotComponent sender, ISlotComponent receiver);

    /// <summary>Creates the provisional link shown while a connection is being built, with both endpoint slots unparented.</summary>
    public ILinkComponent CreateVirtualLink();

    /// <summary>Moves the connection pointer to <paramref name="anchor"/>.</summary>
    public void SetPointer(Anchor anchor);

    /// <summary>Whether a link from <paramref name="sender"/> to <paramref name="receiver"/> is allowed.</summary>
    public bool ValidateConnection(ISlotComponent sender, ISlotComponent receiver);

    /// <summary>Starts a connection from <paramref name="slot"/>.</summary>
    public void SendConnection(ISlotComponent slot);

    /// <summary>Completes a connection at <paramref name="slot"/>.</summary>
    public void ReceiveConnection(ISlotComponent slot);

    /// <summary>Clears the provisional link.</summary>
    public void ResetVirtualLink();

    /// <summary>Rebuilds the visible set for <paramref name="viewport"/>.</summary>
    public void Virtualize(Viewport viewport);

    /// <summary>Submits <paramref name="actionPair"/> to the undo history.</summary>
    public void Submit(IActionPair actionPair);

    /// <summary>Redoes the last undone action.</summary>
    public void Redo();

    /// <summary>Undoes the last action.</summary>
    public void Undo();

    /// <summary>Clears the undo/redo history.</summary>
    public void ClearHistory();

    /// <summary>Flags the tree as changed.</summary>
    public void MarkDirty();
}
