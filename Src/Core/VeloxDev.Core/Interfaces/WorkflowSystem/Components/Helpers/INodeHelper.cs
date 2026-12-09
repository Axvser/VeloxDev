using System.Collections.ObjectModel;
using VeloxDev.AI;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;


/// <summary>The behaviour behind an <see cref="INodeComponent"/>.</summary>
public interface INodeHelper : IWorkflowHelper
{
    /// <summary>Raised after a slot is added to the node.</summary>
    public event EventHandler<ISlotComponent>? SlotAdded;

    /// <summary>Raised after a slot is removed from the node.</summary>
    public event EventHandler<ISlotComponent>? SlotRemoved;

    /// <summary>Attaches this helper to <paramref name="node"/>.</summary>
    public void Install(INodeComponent node);

    /// <summary>Detaches this helper from <paramref name="node"/>.</summary>
    public void Uninstall(INodeComponent node);

    /// <summary>Adds <paramref name="slot"/> to the node.</summary>
    public void CreateSlot(ISlotComponent slot);

    /// <summary>Moves the node by <paramref name="offset"/>.</summary>
    public void Move(Offset offset);

    /// <summary>Sets the node's anchor to <paramref name="newValue"/>.</summary>
    public void SetAnchor(Anchor newValue);

    /// <summary>Sets the node's size to <paramref name="newValue"/>.</summary>
    public void SetSize(Size newValue);

    /// <summary>
    /// Called when this node receives a dataflow task — the single execution entry.
    /// The source generator's Receive handler forwards the incoming
    /// <see cref="ITaskContext"/> here. Returning a non-null value allows the
    /// Compiler to chain results.
    /// </summary>
    /// <param name="context">The task context (data/sender/receiver, all nullable).</param>
    /// <param name="ct">Cancellation token.</param>
    public Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct);

    /// <summary>Broadcasts <paramref name="parameter"/> forward.</summary>
    public Task BroadcastAsync(object? parameter, CancellationToken ct);

    /// <summary>Broadcasts <paramref name="parameter"/> in reverse.</summary>
    public Task ReverseBroadcastAsync(object? parameter, CancellationToken ct);

    /// <summary>
    /// Dataflow access validation: the same hook is reused across both phases, taking a dataflow access context
    /// <see cref="IAccessContext"/> (carrying the two end slots Sender/Receiver and the payload Data).
    /// - Compile phase: <see cref="IAccessContext.IsCompilePhase"/> is true and Data is null, doing static detection
    ///   without data;
    /// - Runtime phase: <see cref="IAccessContext.IsCompilePhase"/> is false and Data carries the payload, doing
    ///   real-time detection.
    /// Returning false skips that connection as "unconnected" (runtime broadcast does not deliver; the compile
    /// phase does not include it in the compiled graph).
    /// </summary>
    public Task<bool> AccessAsync(IAccessContext context, CancellationToken ct);

    /// <summary>Deletes the node this helper is installed on.</summary>
    public void Delete();
}
