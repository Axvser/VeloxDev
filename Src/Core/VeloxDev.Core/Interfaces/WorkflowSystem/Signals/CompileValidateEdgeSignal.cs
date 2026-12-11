namespace VeloxDev.WorkflowSystem;

/// <summary>Asks a component whether a compile-time edge is allowed.</summary>
/// <param name="sender">The sender slot.</param>
/// <param name="receiver">The receiver slot.</param>
/// <param name="data">The payload, <see langword="null"/> at compile time.</param>
public readonly struct CompileValidateEdgeSignal(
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
    public EngineSignalKind Kind => EngineSignalKind.CompileValidateEdge;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Compile;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.EngineToComponent;
}