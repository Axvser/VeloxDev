namespace VeloxDev.WorkflowSystem;

/// <summary>Asks a node which join policy it wants when it is a join point.</summary>
/// <remarks>
/// Returning <see langword="null"/> leaves the choice to the compiler's inference and resolvers.
/// </remarks>
public readonly struct ProvideJoinPolicySignal : IEngineSignal<JoinPolicyKind?>
{
    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.ProvideJoinPolicy;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Compile;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.EngineToComponent;
}
