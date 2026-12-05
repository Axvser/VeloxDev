using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Telemetry;

/// <summary>Translates engine observations into OpenTelemetry metrics and spans without blocking the run.</summary>
public sealed class TelemetryObserver : IExecutionObserver, IDisposable
{
    private readonly RuntimeContext _context;
    private readonly TelemetryOptions _options;
    private readonly TelemetryMetrics _metrics;
    private readonly TelemetryState _state;
    private readonly ActivitySource _source;
    private readonly ConcurrentDictionary<INodeComponent, Activity> _nodeSpans = new();
    private readonly ConcurrentDictionary<string, Activity> _branchSpans = new();
    private readonly object _gate = new();
    private Activity? _run;
    private long _runStarted;

    internal TelemetryObserver(
        RuntimeContext context,
        TelemetryOptions options,
        TelemetryMetrics metrics,
        TelemetryState state,
        ActivitySource source)
    {
        _context = context;
        _options = options;
        _metrics = metrics;
        _state = state;
        _source = source;
    }

    /// <inheritdoc />
    public Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken)
    {
        try
        {
            switch (observation.Kind)
            {
                case ExecutionObservationKind.RunStarted:
                    OnRunStarted();
                    break;
                case ExecutionObservationKind.RunEnded:
                    OnRunEnded(observation);
                    break;
                case ExecutionObservationKind.BranchStarted:
                    OnBranchStarted(observation);
                    break;
                case ExecutionObservationKind.BranchEnded:
                    OnBranchEnded(observation);
                    break;
                case ExecutionObservationKind.NodeStarted:
                    OnNodeStarted(observation);
                    break;
                case ExecutionObservationKind.NodeSucceeded:
                    OnNodeEnded(observation, failed: false);
                    break;
                case ExecutionObservationKind.NodeFailed:
                    OnNodeEnded(observation, failed: true);
                    break;
                case ExecutionObservationKind.NodeRetried:
                    _metrics.NodeRetried(TypeOf(observation.Node));
                    _run?.AddEvent(new ActivityEvent("retry", tags: new ActivityTagsCollection
                    {
                        { "node.type", TypeOf(observation.Node) },
                        { "node.attempt", observation.Attempt },
                        { "detail", observation.Detail ?? string.Empty },
                    }));
                    break;
            }
        }
        catch (Exception)
        {
            // Telemetry is diagnostic. A broken bridge must never change a run.
            _state.Dropped();
            _metrics.Dropped();
        }

        return Task.CompletedTask;
    }

    private void OnRunStarted()
    {
        _runStarted = Stopwatch.GetTimestamp();
        _state.RunStarted();
        _metrics.RunStarted();
        _run = StartActivity(TelemetryNames.RunSpan, "workflow run");
        if (_run is not null)
        {
            if (!string.IsNullOrEmpty(_context.RunId)) _run.SetTag("veloxdev.run.id", _context.RunId);
            _run.SetTag("veloxdev.attempt", _context.Attempt);
            _state.SetRunContext(_run.Context);
        }
    }

    private void OnRunEnded(ExecutionObservation observation)
    {
        var outcome = (_context as IRuntimeCapabilities)?.Outcome ?? RunOutcome.Unknown;
        var elapsed = observation.Elapsed > TimeSpan.Zero
            ? observation.Elapsed
            : ElapsedSince(_runStarted);
        _metrics.RunEnded(outcome, elapsed);
        _state.RunEnded(outcome);

        var run = _run;
        if (run is not null)
        {
            run.SetTag("veloxdev.outcome", outcome.ToString());
            if (outcome is RunOutcome.Failed or RunOutcome.TimedOut)
                run.SetStatus(ActivityStatusCode.Error, _options.RecordErrorMessages ? observation.Detail : null);
            run.Stop();
            _run = null;
        }

        foreach (var pair in _nodeSpans) pair.Value.Stop();
        _nodeSpans.Clear();
        foreach (var pair in _branchSpans) pair.Value.Stop();
        _branchSpans.Clear();
    }

    private void OnBranchStarted(ExecutionObservation observation)
    {
        _metrics.BranchStarted(observation.Detail);
        var activity = StartActivity(TelemetryNames.BranchSpan, observation.Detail ?? "branch");
        if (activity is not null && observation.Detail is not null)
        {
            activity.SetTag("veloxdev.branch.key", observation.Detail);
            _branchSpans[observation.Detail] = activity;
        }
    }

    private void OnBranchEnded(ExecutionObservation observation)
    {
        _metrics.BranchEnded(observation.Detail, observation.Elapsed);
        if (observation.Detail is not null && _branchSpans.TryRemove(observation.Detail, out var activity))
            activity.Stop();
    }

    private void OnNodeStarted(ExecutionObservation observation)
    {
        var node = observation.Node;
        if (node is null) return;
        _state.NodeStarted();
        _metrics.NodeStarted(TypeOf(node));
        _metrics.NodeActiveChanged(1);
        var activity = StartActivity(TelemetryNames.NodeSpan, TypeOf(node));
        if (activity is not null)
        {
            activity.SetTag("veloxdev.node.type", TypeOf(node));
            activity.SetTag("veloxdev.node.attempt", observation.Attempt);
            if (!string.IsNullOrEmpty(observation.Detail)) activity.SetTag("veloxdev.node.detail", observation.Detail);
            if (_nodeSpans.TryRemove(node, out var previous)) previous.Stop();
            _nodeSpans[node] = activity;
        }
    }

    private void OnNodeEnded(ExecutionObservation observation, bool failed)
    {
        var node = observation.Node;
        if (node is null) return;
        _state.NodeEnded(failed);
        _metrics.NodeEnded(TypeOf(node), failed, observation.Elapsed);
        _metrics.NodeActiveChanged(-1);

        if (_nodeSpans.TryRemove(node, out var activity))
        {
            if (failed)
            {
                activity.SetStatus(ActivityStatusCode.Error,
                    _options.RecordErrorMessages ? observation.Detail : null);
            }
            activity.Stop();
        }
    }

    internal void RecordError(ExecutionError error)
    {
        try
        {
            var run = _run;
            if (run is null) return;
            var type = error.Error?.GetType().FullName ?? error.Phase.ToString();
            var tags = new ActivityTagsCollection
            {
                { "error.type", type },
                { "failure.phase", error.Phase.ToString() },
                { "node.order", error.Order },
                { "node.attempt", error.Attempt },
                { "report.level", error.Level.ToString() },
            };
            if (_options.RecordErrorMessages) tags.Add("error.message", error.Message);
            run.AddEvent(new ActivityEvent("error", tags: tags));

            var node = error.Node;
            if (node is not null && _nodeSpans.TryGetValue(node, out var span))
            {
                span.SetTag("error.type", type);
                span.SetStatus(ActivityStatusCode.Error, _options.RecordErrorMessages ? error.Message : null);
                if (_options.RecordErrorMessages && error.Error is not null)
                    span.AddEvent(new ActivityEvent("exception", tags: ExceptionTags(error.Error)));
            }
        }
        catch (Exception)
        {
            _state.Dropped();
            _metrics.Dropped();
        }
    }

    private static ActivityTagsCollection ExceptionTags(Exception error)
        => new()
        {
            { "exception.type", error.GetType().FullName ?? error.GetType().Name },
            { "exception.message", error.Message },
            { "exception.stacktrace", error.ToString() },
        };

    private Activity? StartActivity(string name, string displayName)
    {
        var parent = _run?.Context ?? Activity.Current?.Context ?? default;
        var activity = _source.StartActivity(name, ActivityKind.Internal, parent);
        activity?.SetTag("veloxdev.span", displayName);
        return activity;
    }

    private static string TypeOf(INodeComponent? node) => node?.GetType().Name ?? "unknown";

    private static TimeSpan ElapsedSince(long started)
        => TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency);

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _run?.Stop();
            _run = null;
        }
        foreach (var pair in _nodeSpans) pair.Value.Stop();
        _nodeSpans.Clear();
        foreach (var pair in _branchSpans) pair.Value.Stop();
        _branchSpans.Clear();
    }
}
