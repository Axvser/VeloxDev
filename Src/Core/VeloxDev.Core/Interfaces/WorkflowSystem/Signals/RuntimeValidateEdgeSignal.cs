namespace VeloxDev.WorkflowSystem;

/// <summary>Asks a component whether a runtime edge is allowed.</summary>
/// <param name="sender">The sender slot.</param>
/// <param name="receiver">The receiver slot.</param>
/// <param name="data">The payload.</param>
public readonly struct RuntimeValidateEdgeSignal(
    ISlotComponent sender,
    ISlotComponent receiver,
    object? data = null) : IEngineSignal<bool>
{
    /// <summary>The sender slot.</summary>
    public ISlotComponent Sender { get; } = sender;

    /// <summary>The receiver slot.</summary>
    public ISlotComponent Receiver { get; } = receiver;

    /// <summary>The edge payload.</summary>
    public object? Value { get; } = data;

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.RuntimeValidateEdge;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Runtime;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.EngineToComponent;
}