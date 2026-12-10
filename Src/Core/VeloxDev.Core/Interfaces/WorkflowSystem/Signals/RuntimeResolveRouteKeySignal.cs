namespace VeloxDev.WorkflowSystem;

/// <summary>Asks a router for the route key of a dynamic branch.</summary>
/// <param name="payload">The runtime payload.</param>
public readonly struct RuntimeResolveRouteKeySignal(object? payload) : IEngineSignal<object?>
{
    /// <summary>The runtime payload.</summary>
    public object? Payload { get; } = payload;

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.RuntimeResolveRouteKey;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Runtime;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.EngineToComponent;
}