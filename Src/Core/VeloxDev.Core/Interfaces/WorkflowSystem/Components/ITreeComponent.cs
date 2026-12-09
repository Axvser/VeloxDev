using System.Collections.ObjectModel;
using VeloxDev.AI;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;


/// <summary>A workflow tree: the workspace holding all nodes, slots and links.</summary>
public interface ITreeComponent : IWorkflowComponent
{
    /// <summary>The canvas layout: its size and offset.</summary>
    public CanvasLayout Layout { get; set; }

    /// <summary>The provisional link shown while a connection is being built.</summary>
    public ILinkComponent VirtualLink { get; set; }

    /// <summary>All nodes in the workspace.</summary>
    public ObservableCollection<INodeComponent> Nodes { get; set; }

    /// <summary>All links in the workspace.</summary>
    public ObservableCollection<ILinkComponent> Links { get; set; }

    /// <summary>Link lookup keyed by sender slot and receiver slot.</summary>
    public Dictionary<ISlotComponent, Dictionary<ISlotComponent, ILinkComponent>> LinksMap { get; set; }

    /// <summary>Creates a node; the parameter is an <see cref="INodeComponent"/>.</summary>
    [AgentCommandParameter(typeof(INodeComponent))]
    public IVeloxCommand CreateNodeCommand { get; }

    /// <summary>Updates the pointer position; the parameter is an <see cref="Anchor"/>.</summary>
    [AgentCommandParameter(typeof(Anchor))]
    public IVeloxCommand SetPointerCommand { get; }

    /// <summary>Clears the provisional link.</summary>
    [AgentCommandParameter]
    public IVeloxCommand ResetVirtualLinkCommand { get; }

    /// <summary>Starts building a connection; the parameter is the sender <see cref="ISlotComponent"/>.</summary>
    [AgentCommandParameter(typeof(ISlotComponent))]
    public IVeloxCommand SendConnectionCommand { get; }

    /// <summary>Completes a connection; the parameter is the receiver <see cref="ISlotComponent"/>.</summary>
    [AgentCommandParameter(typeof(ISlotComponent))]
    public IVeloxCommand ReceiveConnectionCommand { get; }

    /// <summary>Submits an action; the parameter is an <see cref="IActionPair"/>.</summary>
    [AgentCommandParameter(typeof(IActionPair))]
    public IVeloxCommand SubmitCommand { get; }

    /// <summary>Redoes the last undone action.</summary>
    [AgentCommandParameter]
    public IVeloxCommand RedoCommand { get; }

    /// <summary>Undoes the last action.</summary>
    [AgentCommandParameter]
    public IVeloxCommand UndoCommand { get; }

    /// <summary>Gets the helper that carries this tree's behaviour.</summary>
    public ITreeHelper GetHelper();

    /// <summary>Sets the helper that carries this tree's behaviour.</summary>
    /// <param name="helper">The helper to install.</param>
    public void SetHelper(ITreeHelper helper);
}
