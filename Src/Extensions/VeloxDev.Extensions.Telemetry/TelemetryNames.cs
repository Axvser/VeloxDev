namespace VeloxDev.Extensions.Telemetry;

/// <summary>Names shared by the meter, activity source and dashboards.</summary>
public static class TelemetryNames
{
    /// <summary>The meter every metric is published on.</summary>
    public const string Meter = "VeloxDev.WorkflowSystem";

    /// <summary>The activity source every span is published on.</summary>
    public const string ActivitySource = "VeloxDev.WorkflowSystem";

    public const string RunsStarted = "veloxdev.runs.started";
    public const string RunsCompleted = "veloxdev.runs.completed";
    public const string RunsDuration = "veloxdev.runs.duration";
    public const string RunsActive = "veloxdev.runs.active";
    public const string NodesStarted = "veloxdev.nodes.started";
    public const string NodesCompleted = "veloxdev.nodes.completed";
    public const string NodesFailed = "veloxdev.nodes.failed";
    public const string NodesRetried = "veloxdev.nodes.retried";
    public const string NodeDuration = "veloxdev.node.duration";
    public const string NodesActive = "veloxdev.node.active";
    public const string BranchesStarted = "veloxdev.branches.started";
    public const string BranchDuration = "veloxdev.branch.duration";
    public const string CheckpointSaveDuration = "veloxdev.checkpoint.save.duration";
    public const string CheckpointFailures = "veloxdev.checkpoint.failures";
    public const string CheckpointLastSuccess = "veloxdev.checkpoint.last_success_timestamp";
    public const string TelemetryDropped = "veloxdev.telemetry.dropped";
    public const string TelemetryExportFailures = "veloxdev.telemetry.export_failures";

    public const string RunSpan = "veloxdev.run";
    public const string NodeSpan = "veloxdev.node";
    public const string BranchSpan = "veloxdev.branch";
    public const string CheckpointSpan = "veloxdev.checkpoint.save";
}
