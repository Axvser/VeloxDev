namespace VeloxDev.WorkflowSystem;

/// <summary>Asks a router for the route key at compile time.</summary>
/// <param name="payload">The compile-time payload; always <see langword="null"/>.</param>
public readonly struct CompileResolveRouteKeySignal(object? payload) : IEngineSignal<object?>
{
    /// <summary>The compile-time payload.</summary>
    public object? Payload { get; } = payload;

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.CompileResolveRouteKey;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Compile;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.EngineToComponent;
}