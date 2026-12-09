namespace VeloxDev.WorkflowSystem;


/// <summary>One directed link of a layout problem, expressed as two node indices.</summary>
/// <remarks>
/// The edge carries indices only. The snapshot deliberately keeps no link reference: a stage or cost must
/// never reach back into the live model to read geometry it did not snapshot itself.
/// </remarks>
public readonly struct WorkflowLayoutEdge
{
    /// <summary>Creates a snapshot edge.</summary>
    /// <param name="sender">The index of the node that owns the sender slot.</param>
    /// <param name="receiver">The index of the node that owns the receiver slot.</param>
    public WorkflowLayoutEdge(int sender, int receiver)
    {
        Sender = sender;
        Receiver = receiver;
    }

    /// <summary>The index of the node that owns the sender slot.</summary>
    public int Sender { get; }

    /// <summary>The index of the node that owns the receiver slot.</summary>
    public int Receiver { get; }
}
