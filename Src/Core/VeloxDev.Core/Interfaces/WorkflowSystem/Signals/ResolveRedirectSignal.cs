using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>Asks a failing node where the run should continue.</summary>
/// <param name="context">The runtime session.</param>
public readonly struct ResolveRedirectSignal(IRuntimeContext context) : IEngineSignal<INodeComponent?>
{
    /// <summary>The runtime session.</summary>
    public IRuntimeContext Context { get; } = context;

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.ResolveRedirect;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Runtime;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.EngineToComponent;
}