using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Extensions.Telemetry;

/// <summary>Wraps a checkpoint store with save-duration, failure and last-success signals.</summary>
public sealed class TelemetryCheckpointStore : IExecutionCheckpointStore
{
    private readonly IExecutionCheckpointStore _inner;
    private readonly TelemetryMetrics _metrics;
    private readonly TelemetryState _state;
    private readonly ActivitySource _source;

    internal TelemetryCheckpointStore(
        IExecutionCheckpointStore inner, TelemetryMetrics metrics, TelemetryState state, ActivitySource source)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _metrics = metrics;
        _state = state;
        _source = source;
    }

    /// <inheritdoc />
    public async Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var parent = _state.TryGetRunContext(out var context) ? context : default;
        using var activity = _source.StartActivity(TelemetryNames.CheckpointSpan, ActivityKind.Internal, parent);
        activity?.SetTag("veloxdev.checkpoint.format", checkpoint.FormatVersion);
        activity?.SetTag("veloxdev.checkpoint.attempt", checkpoint.Attempt);
        if (!string.IsNullOrEmpty(checkpoint.RunId)) activity?.SetTag("veloxdev.run.id", checkpoint.RunId);
        try
        {
            await _inner.SaveAsync(checkpoint, cancellationToken).ConfigureAwait(false);
            var elapsed = ElapsedSince(started);
            _metrics.CheckpointSaved(elapsed);
            activity?.SetTag("veloxdev.checkpoint.result", "success");
        }
        catch (Exception error)
        {
            var elapsed = ElapsedSince(started);
            _metrics.CheckpointFailed(elapsed, error);
            activity?.SetTag("veloxdev.checkpoint.result", "failure");
            activity?.SetTag("error.type", error.GetType().FullName ?? error.GetType().Name);
            activity?.SetStatus(ActivityStatusCode.Error, error.Message);
            throw;
        }
    }

    /// <inheritdoc />
    public Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
        => _inner.LoadAsync(cancellationToken);

    /// <summary>The wrapped store, for hosts that need to keep a typed reference.</summary>
    public IExecutionCheckpointStore Inner => _inner;

    private static TimeSpan ElapsedSince(long started)
        => TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency);
}
