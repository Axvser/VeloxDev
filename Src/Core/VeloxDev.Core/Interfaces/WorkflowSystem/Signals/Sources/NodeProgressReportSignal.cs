namespace VeloxDev.WorkflowSystem;

/// <summary>Reports advisory node progress; the engine keeps the authoritative status.</summary>
/// <param name="progress">The progress in the range 0 through 1.</param>
/// <param name="stage">An optional stage label.</param>
public readonly struct NodeProgressReportSignal(double progress, string? stage = null) : IEngineSignalSource
{
    /// <summary>The progress in the range 0 through 1.</summary>
    public double Progress { get; } = progress;

    /// <summary>An optional stage label.</summary>
    public string? Stage { get; } = stage;

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.NodeProgressReport;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Runtime;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.ComponentToEngine;
}