namespace VeloxDev.WorkflowSystem;

/// <summary>Asks a router for its compile-time branch table.</summary>
public readonly struct ProvideRouterContextSignal : IEngineSignal<RouteTable?>
{
    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.ProvideRouterContext;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Compile;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.EngineToComponent;
}