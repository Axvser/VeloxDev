
namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Lightweight read-only carrier of <see cref="ITaskContext"/>: the dataflow context constructed for broadcast
/// delivery, manual Run, or AI-driven node activation. Only <see cref="Value"/> and <see cref="Sender"/> /
/// <see cref="Receiver"/> are nullable; <see cref="Input"/> defaults to <see cref="NodeInput.Empty"/>.
/// </summary>
public struct TaskContext : ITaskContext, IInputSettable
{
    /// <summary>Runtime dataflow carrier, always false (only the compile phase is true).</summary>
    public bool IsCompilePhase => false;

    /// <summary>The node's input for this delivery; empty for a manually constructed context.</summary>
    public NodeInput Input { get; set; }

    /// <summary>The edge payload; derived from a single-arrival input, null otherwise.</summary>
    public object? Value { get; set; }

    /// <summary>The current pass; zero for a manually constructed context.</summary>
    public int Attempt { get; set; }

    /// <summary>The compile-time order of the node, or -1 when there is none.</summary>
    public int CurrentOrder { get; set; } = -1;

    /// <summary>The run status; idle for a manually constructed context.</summary>
    public string Status { get; set; } = "Idle";

    /// <summary>Upstream output slot (sender), nullable.</summary>
    public ISlotComponent? Sender { get; }

    /// <summary>This node's input slot (receiver), nullable.</summary>
    public ISlotComponent? Receiver { get; }

    /// <summary>Creates a task context from its parts.</summary>
    /// <param name="input">The node input; the default empty input means no delivery.</param>
    /// <param name="sender">Upstream output slot (sender), nullable.</param>
    /// <param name="receiver">This node's input slot (receiver), nullable.</param>
    public TaskContext(NodeInput input = default,
        ISlotComponent? sender = null,
        ISlotComponent? receiver = null)
    {
        Input = input;
        Value = input.Count == 1 ? input.Value : null;
        Sender = sender;
        Receiver = receiver;
    }

    /// <summary>Deconstructs the context into its input, sender and receiver parts.</summary>
    public void Deconstruct(out NodeInput input,
        out ISlotComponent? sender,
        out ISlotComponent? receiver)
    {
        input = Input;
        sender = Sender;
        receiver = Receiver;
    }
}
