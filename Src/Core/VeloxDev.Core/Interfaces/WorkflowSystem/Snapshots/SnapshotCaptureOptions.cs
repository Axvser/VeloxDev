namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>What a capture includes.</summary>
public sealed class SnapshotCaptureOptions
{
    /// <summary>Whether each component's own state is written. Defaults to <see langword="true"/>.</summary>
    /// <remarks>
    /// Turning this off keeps the topology and the plan but produces components with their constructor defaults;
    /// it is for a host that only needs the run's position.
    /// </remarks>
    public bool IncludeState { get; set; } = true;

    /// <summary>Whether the execution checkpoint is written. Defaults to <see langword="true"/>.</summary>
    public bool IncludeCheckpoint { get; set; } = true;
}
