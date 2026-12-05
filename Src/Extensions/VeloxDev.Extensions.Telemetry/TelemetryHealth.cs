using System;
using System.Diagnostics;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Extensions.Telemetry;

/// <summary>An immutable point-in-time view of the telemetry bridge and the run's health.</summary>
public sealed class TelemetryHealthSnapshot
{
    public long ActiveRuns { get; set; }
    public long ActiveNodes { get; set; }
    public RunOutcome LastOutcome { get; set; } = RunOutcome.Unknown;
    public DateTimeOffset? LastCheckpointSuccessUtc { get; set; }
    public long DroppedObservations { get; set; }
    public long ExportFailures { get; set; }
    public long RunsStarted { get; set; }
    public long RunsCompleted { get; set; }
    public long NodesFailed { get; set; }
}

/// <summary>Mutable state shared by the observer, sink, checkpoint decorator and health snapshot.</summary>
internal sealed class TelemetryState
{
    private readonly object _gate = new();
    private long _activeRuns;
    private long _activeNodes;
    private RunOutcome _lastOutcome = RunOutcome.Unknown;
    private DateTimeOffset? _lastCheckpointSuccessUtc;
    private long _dropped;
    private long _exportFailures;
    private long _runsStarted;
    private long _runsCompleted;
    private long _nodesFailed;
    private ActivityContext _runContext;
    private bool _hasRunContext;

    public void RunStarted()
    {
        lock (_gate)
        {
            _activeRuns++;
            _runsStarted++;
        }
    }

    public void RunEnded(RunOutcome outcome)
    {
        lock (_gate)
        {
            if (_activeRuns > 0) _activeRuns--;
            _runsCompleted++;
            _lastOutcome = outcome;
        }
    }

    public void NodeStarted()
    {
        lock (_gate) _activeNodes++;
    }

    public void NodeEnded(bool failed)
    {
        lock (_gate)
        {
            if (_activeNodes > 0) _activeNodes--;
            if (failed) _nodesFailed++;
        }
    }

    public void CheckpointSucceeded(DateTimeOffset utc)
    {
        lock (_gate) _lastCheckpointSuccessUtc = utc;
    }

    public void SetRunContext(ActivityContext context)
    {
        lock (_gate)
        {
            _runContext = context;
            _hasRunContext = true;
        }
    }

    public bool TryGetRunContext(out ActivityContext context)
    {
        lock (_gate)
        {
            context = _runContext;
            return _hasRunContext;
        }
    }

    public void Dropped()
    {
        lock (_gate) _dropped++;
    }

    public void ExportFailed()
    {
        lock (_gate) _exportFailures++;
    }

    public TelemetryHealthSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new TelemetryHealthSnapshot
            {
                ActiveRuns = _activeRuns,
                ActiveNodes = _activeNodes,
                LastOutcome = _lastOutcome,
                LastCheckpointSuccessUtc = _lastCheckpointSuccessUtc,
                DroppedObservations = _dropped,
                ExportFailures = _exportFailures,
                RunsStarted = _runsStarted,
                RunsCompleted = _runsCompleted,
                NodesFailed = _nodesFailed,
            };
        }
    }

    public DateTimeOffset? LastCheckpointSuccessUtc
    {
        get { lock (_gate) return _lastCheckpointSuccessUtc; }
    }
}
