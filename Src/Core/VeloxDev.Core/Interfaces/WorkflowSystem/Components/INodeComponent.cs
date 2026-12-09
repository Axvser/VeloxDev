using System.Collections.ObjectModel;
using VeloxDev.AI;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;


/// <summary>A workflow node: the geometry, slots and dataflow commands of one node.</summary>
public interface INodeComponent : IWorkflowComponent
{
    /// <summary>The parent <see cref="ITreeComponent"/> this node lives in.</summary>
    public ITreeComponent? Parent { get; set; }

    /// <summary>The node's anchor position on the canvas.</summary>
    /// <remarks>
    /// The setter is responsible for raising <see cref="IWorkflowComponent.OnPropertyChanged"/> for
    /// <see cref="Anchor"/>: the framework assigns through this property and does not raise a second notification.
    /// </remarks>
    public Anchor Anchor { get; set; }

    /// <summary>The node's size.</summary>
    /// <remarks>
    /// The setter is responsible for raising <see cref="IWorkflowComponent.OnPropertyChanged"/> for
    /// <see cref="Size"/>: the framework assigns through this property and does not raise a second notification.
    /// </remarks>
    public Size Size { get; set; }

    /// <summary>The slots owned by this node.</summary>
    public ObservableCollection<ISlotComponent> Slots { get; set; }

    /// <summary>Moves the node by an <see cref="Offset"/>.</summary>
    [AgentCommandParameter(typeof(Offset))]
    public IVeloxCommand MoveCommand { get; }

    /// <summary>Sets the anchor position; the parameter is an <see cref="Anchor"/>.</summary>
    [AgentCommandParameter(typeof(Anchor))]
    public IVeloxCommand SetAnchorCommand { get; }

    /// <summary>Sets the node size; the parameter is a <see cref="Size"/>.</summary>
    [AgentCommandParameter(typeof(Size))]
    public IVeloxCommand SetSizeCommand { get; }

    /// <summary>Creates a slot; the parameter is an <see cref="ISlotComponent"/>.</summary>
    [AgentCommandParameter(typeof(ISlotComponent))]
    public IVeloxCommand CreateSlotCommand { get; }

    /// <summary>Deletes this node along with its slots and links.</summary>
    [AgentCommandParameter]
    public IVeloxCommand DeleteCommand { get; }

    /// <summary>Receives data and runs the node; the parameter is a nullable <see cref="ITaskContext"/>.</summary>
    [AgentCommandParameter(typeof(ITaskContext))]
    public IVeloxCommand ReceiveCommand { get; }

    /// <summary>Broadcasts data forward; the parameter is nullable.</summary>
    [AgentCommandParameter]
    public IVeloxCommand BroadcastCommand { get; }

    /// <summary>Broadcasts data in reverse; the parameter is nullable.</summary>
    [AgentCommandParameter]
    public IVeloxCommand ReverseBroadcastCommand { get; }

    /// <summary>Gets the helper that carries this node's behaviour.</summary>
    public INodeHelper GetHelper();

    /// <summary>Sets the helper that carries this node's behaviour.</summary>
    /// <param name="helper">The helper to install.</param>
    public void SetHelper(INodeHelper helper);
}
