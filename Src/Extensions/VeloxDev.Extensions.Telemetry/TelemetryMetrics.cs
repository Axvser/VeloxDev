using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Extensions.Telemetry;

internal sealed class TelemetryMetrics : IDisposable
{
    private readonly Meter _meter;
    private readonly Counter<long> _runsStarted;
    private readonly Counter<long> _runsCompleted;
    private readonly Histogram<double> _runsDuration;
    private readonly UpDownCounter<long> _runsActive;
    private readonly Counter<long> _nodesStarted;
    private readonly Counter<long> _nodesCompleted;
    private readonly Counter<long> _nodesFailed;
    private readonly Counter<long> _nodesRetried;
    private readonly Histogram<double> _nodeDuration;
    private readonly UpDownCounter<long> _nodesActive;
    private readonly Counter<long> _branchesStarted;
    private readonly Histogram<double> _branchDuration;
    private readonly Histogram<double> _checkpointDuration;
    private readonly Counter<long> _checkpointFailures;
    private readonly Counter<long> _dropped;
    private readonly Counter<long> _exportFailures;
    private readonly TelemetryState _state;

    public TelemetryMetrics(TelemetryState state)
    {
        _state = state;
        _meter = new Meter(TelemetryNames.Meter, "14.0.0");
        _runsStarted = _meter.CreateCounter<long>(TelemetryNames.RunsStarted);
        _runsCompleted = _meter.CreateCounter<long>(TelemetryNames.RunsCompleted);
        _runsDuration = _meter.CreateHistogram<double>(TelemetryNames.RunsDuration, "s");
        _runsActive = _meter.CreateUpDownCounter<long>(TelemetryNames.RunsActive);
        _nodesStarted = _meter.CreateCounter<long>(TelemetryNames.NodesStarted);
        _nodesCompleted = _meter.CreateCounter<long>(TelemetryNames.NodesCompleted);
        _nodesFailed = _meter.CreateCounter<long>(TelemetryNames.NodesFailed);
        _nodesRetried = _meter.CreateCounter<long>(TelemetryNames.NodesRetried);
        _nodeDuration = _meter.CreateHistogram<double>(TelemetryNames.NodeDuration, "s");
        _nodesActive = _meter.CreateUpDownCounter<long>(TelemetryNames.NodesActive);
        _branchesStarted = _meter.CreateCounter<long>(TelemetryNames.BranchesStarted);
        _branchDuration = _meter.CreateHistogram<double>(TelemetryNames.BranchDuration, "s");
        _checkpointDuration = _meter.CreateHistogram<double>(TelemetryNames.CheckpointSaveDuration, "s");
        _checkpointFailures = _meter.CreateCounter<long>(TelemetryNames.CheckpointFailures);
        _dropped = _meter.CreateCounter<long>(TelemetryNames.TelemetryDropped);
        _exportFailures = _meter.CreateCounter<long>(TelemetryNames.TelemetryExportFailures);
        _meter.CreateObservableGauge(
            TelemetryNames.CheckpointLastSuccess,
            ObserveCheckpointAge,
            "s",
            "Seconds since the last successful checkpoint.");
    }

    private IEnumerable<Measurement<double>> ObserveCheckpointAge()
    {
        var last = _state.LastCheckpointSuccessUtc;
        if (last is null) yield break;
        yield return new Measurement<double>(Math.Max(0, (DateTimeOffset.UtcNow - last.Value).TotalSeconds));
    }

    public void RunStarted()
    {
        _runsStarted.Add(1);
        _runsActive.Add(1);
    }

    public void RunEnded(RunOutcome outcome, TimeSpan elapsed)
    {
        _runsActive.Add(-1);
        var tags = new TagList { { "run.outcome", outcome.ToString() } };
        _runsCompleted.Add(1, tags);
        _runsDuration.Record(Math.Max(0, elapsed.TotalSeconds), tags);
    }

    public void NodeStarted(string type)
        => _nodesStarted.Add(1, new TagList { { "node.type", type } });

    public void NodeEnded(string type, bool failed, TimeSpan elapsed)
    {
        var tags = new TagList { { "node.type", type } };
        if (failed) _nodesFailed.Add(1, tags);
        else _nodesCompleted.Add(1, tags);
        _nodeDuration.Record(Math.Max(0, elapsed.TotalSeconds), tags);
    }

    public void NodeRetried(string type)
        => _nodesRetried.Add(1, new TagList { { "node.type", type } });

    public void NodeActiveChanged(int delta)
        => _nodesActive.Add(delta);

    public void BranchStarted(string? key)
        => _branchesStarted.Add(1, BranchTags(key));

    public void BranchEnded(string? key, TimeSpan elapsed)
        => _branchDuration.Record(Math.Max(0, elapsed.TotalSeconds), BranchTags(key));

    public void CheckpointSaved(TimeSpan elapsed)
    {
        _checkpointDuration.Record(Math.Max(0, elapsed.TotalSeconds), new TagList { { "checkpoint.result", "success" } });
        _state.CheckpointSucceeded(DateTimeOffset.UtcNow);
    }

    public void CheckpointFailed(TimeSpan elapsed, Exception? error)
    {
        _checkpointDuration.Record(Math.Max(0, elapsed.TotalSeconds), new TagList { { "checkpoint.result", "failure" } });
        _checkpointFailures.Add(1, new TagList { { "error.type", error?.GetType().Name ?? "unknown" } });
    }

    public void Dropped() => _dropped.Add(1);

    public void ExportFailed() => _exportFailures.Add(1);

    private static TagList BranchTags(string? key)
    {
        // Branch keys are caller-controlled; only their presence is low-cardinality enough for a metric label.
        var tags = new TagList();
        if (!string.IsNullOrEmpty(key)) tags.Add("branch", "fan-out");
        return tags;
    }

    public void Dispose() => _meter.Dispose();
}
