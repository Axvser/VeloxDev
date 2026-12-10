namespace VeloxDev.WorkflowSystem;

/// <summary>Selects the high-volume observation kinds the pipeline should emit.</summary>
/// <remarks>
/// Lifecycle, decision, error, redirect and checkpoint observations are always emitted. Data, log and status
/// observations are opt-in because they can happen once per variable access or log line.
/// </remarks>
public sealed record PipelineObservationOptions
{
    /// <summary>Emit <see cref="PipelineObservationKind.SharedVariableSet"/> and <see cref="PipelineObservationKind.SharedVariableRead"/>.</summary>
    public bool IncludeDataEvents { get; init; }

    /// <summary>Emit <see cref="PipelineObservationKind.LogWritten"/>.</summary>
    public bool IncludeLogEvents { get; init; }

    /// <summary>Emit <see cref="PipelineObservationKind.NodeStatusChanged"/>.</summary>
    public bool IncludeStatusEvents { get; init; }
}
