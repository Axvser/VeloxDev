using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// Counts what a compiled run did, as an <see cref="IExecutionObserver"/> a host can attach to a session.
/// </summary>
/// <remarks>
/// <para>
/// The observer seam already carries every event this needs, so the engine gains no dependency on a metrics type:
/// attach an instance as <see cref="RuntimeContext.Observer"/> and take an immutable <see cref="Snapshot"/> at any
/// time, including while the run is still appending.
/// </para>
/// <para>
/// A run may reuse one collector: <see cref="Reset"/> starts a new window, while <see cref="Attach"/> also lets it
/// read the final <see cref="RuntimeContext.Outcome"/> when the run reports <see cref="ExecutionObservationKind.RunEnded"/>.
/// The engine reports node failures through observations; router and redirect failures have no observation kind, so
/// <see cref="ExecutionMetricsSnapshot.FailuresByPhase"/> only counts the node phase.
/// </para>
/// </remarks>
public sealed class ExecutionMetrics : IExecutionObserver
{
    private readonly object _gate = new();
    private RuntimeContext? _context;

    private long _runsStarted;
    private long _runsEnded;
    private long _branchesStarted;
    private long _nodesStarted;
    private long _nodesSucceeded;
    private long _nodesFailed;
    private long _nodesRetried;
    private long _activeNodes;
    private long _nodeTicks;
    private long _nodeSamples;
    private long _nodeTicksMin = long.MaxValue;
    private long _nodeTicksMax;
    private int _maxAttempt;
    private RunOutcome _lastOutcome = RunOutcome.Unknown;

    /// <summary>Attaches this collector to a session, replacing whatever observer it had.</summary>
    /// <param name="context">The session whose outcome is read when the run ends.</param>
    /// <returns>This collector, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    public ExecutionMetrics Attach(RuntimeContext context)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        Volatile.Write(ref _context, context);
        context.Observer = this;
        return this;
    }

    /// <summary>Removes this collector from the session it was attached to, if it is still that session's observer.</summary>
    public void Detach()
    {
        var context = Interlocked.Exchange(ref _context, null);
        if (context is not null && ReferenceEquals(context.Observer, this))
            context.Observer = null;
    }

    /// <summary>Clears the counters for a new measurement window. The attachment, if any, is kept.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _runsStarted = 0;
            _runsEnded = 0;
            _branchesStarted = 0;
            _nodesStarted = 0;
            _nodesSucceeded = 0;
            _nodesFailed = 0;
            _nodesRetried = 0;
            _activeNodes = 0;
            _nodeTicks = 0;
            _nodeSamples = 0;
            _nodeTicksMin = long.MaxValue;
            _nodeTicksMax = 0;
            _maxAttempt = 0;
            _lastOutcome = RunOutcome.Unknown;
        }
    }

    /// <summary>Returns a consistent copy of the counters; safe while observations are still arriving.</summary>
    public ExecutionMetricsSnapshot Snapshot()
    {
        lock (_gate)
        {
            var failures = new Dictionary<ExecutionFailurePhase, int>();
            if (_nodesFailed > 0) failures[ExecutionFailurePhase.Node] = (int)_nodesFailed;

            return new ExecutionMetricsSnapshot(
                _runsStarted,
                _runsEnded,
                _branchesStarted,
                _nodesStarted,
                _nodesSucceeded,
                _nodesFailed,
                _nodesRetried,
                _activeNodes,
                _nodeSamples == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(_nodeTicks / _nodeSamples),
                _nodeSamples == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(_nodeTicksMin),
                TimeSpan.FromTicks(_nodeTicksMax),
                _maxAttempt,
                _lastOutcome,
                failures);
        }
    }

    /// <inheritdoc />
    public Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (observation.Attempt > _maxAttempt) _maxAttempt = observation.Attempt;

            switch (observation.Kind)
            {
                case ExecutionObservationKind.RunStarted:
                    _runsStarted++;
                    break;
                case ExecutionObservationKind.BranchStarted:
                    _branchesStarted++;
                    break;
                case ExecutionObservationKind.NodeStarted:
                    _nodesStarted++;
                    _activeNodes++;
                    break;
                case ExecutionObservationKind.NodeSucceeded:
                    _nodesSucceeded++;
                    _activeNodes = Math.Max(0, _activeNodes - 1);
                    AddElapsed(observation.Elapsed);
                    break;
                case ExecutionObservationKind.NodeFailed:
                    _nodesFailed++;
                    _activeNodes = Math.Max(0, _activeNodes - 1);
                    AddElapsed(observation.Elapsed);
                    break;
                case ExecutionObservationKind.NodeRetried:
                    _nodesRetried++;
                    break;
                case ExecutionObservationKind.RunEnded:
                    _runsEnded++;
                    _lastOutcome = Volatile.Read(ref _context)?.Outcome ?? RunOutcome.Unknown;
                    break;
            }
        }

        return Task.CompletedTask;
    }

    private void AddElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) return;
        var ticks = elapsed.Ticks;
        _nodeTicks += ticks;
        _nodeSamples++;
        if (ticks < _nodeTicksMin) _nodeTicksMin = ticks;
        if (ticks > _nodeTicksMax) _nodeTicksMax = ticks;
    }
}

/// <summary>An immutable reading of an <see cref="ExecutionMetrics"/> collector.</summary>
/// <param name="RunsStarted">How many runs began.</param>
/// <param name="RunsEnded">How many runs ended.</param>
/// <param name="BranchesStarted">How many fan-out branches began.</param>
/// <param name="NodesStarted">How many node drives began.</param>
/// <param name="NodesSucceeded">How many drives succeeded.</param>
/// <param name="NodesFailed">How many drives failed, including attempts that were later retried.</param>
/// <param name="NodesRetried">How many failed drives were retried.</param>
/// <param name="ActiveNodes">Drives started but not yet finished.</param>
/// <param name="AverageNodeElapsed">Mean time reported by successful and failed drives.</param>
/// <param name="MinNodeElapsed">Shortest reported drive.</param>
/// <param name="MaxNodeElapsed">Longest reported drive.</param>
/// <param name="MaxAttempt">Highest pass number seen.</param>
/// <param name="LastOutcome">The outcome read at the last <see cref="ExecutionObservationKind.RunEnded"/>.</param>
/// <param name="FailuresByPhase">Failure counts by phase; observations only describe the node phase.</param>
public sealed record ExecutionMetricsSnapshot(
    long RunsStarted,
    long RunsEnded,
    long BranchesStarted,
    long NodesStarted,
    long NodesSucceeded,
    long NodesFailed,
    long NodesRetried,
    long ActiveNodes,
    TimeSpan AverageNodeElapsed,
    TimeSpan MinNodeElapsed,
    TimeSpan MaxNodeElapsed,
    int MaxAttempt,
    RunOutcome LastOutcome,
    IReadOnlyDictionary<ExecutionFailurePhase, int> FailuresByPhase);
