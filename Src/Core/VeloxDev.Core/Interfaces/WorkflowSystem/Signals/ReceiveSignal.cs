namespace VeloxDev.WorkflowSystem;

/// <summary>Asks a node to execute one dataflow step.</summary>
/// <param name="context">The task context the engine built for this drive.</param>
public readonly struct ReceiveSignal(ITaskContext context) : IEngineSignal<object?>
{
    /// <summary>The task context.</summary>
    public ITaskContext Context { get; } = context;

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.Receive;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Runtime;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.EngineToComponent;
}