namespace VeloxDev.WorkflowSystem;

/// <summary>Asks a node which loop policy it wants when it is a loop header.</summary>
/// <remarks>
/// Returning <see langword="null"/> leaves the choice to the compiler's resolvers and defaults.
/// </remarks>
public readonly struct ProvideLoopPolicySignal : IEngineSignal<LoopPolicyOptions?>
{
    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.ProvideLoopPolicy;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Compile;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.EngineToComponent;
}
