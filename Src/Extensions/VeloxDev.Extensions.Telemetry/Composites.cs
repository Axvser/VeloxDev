using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Extensions.Telemetry;

/// <summary>Fans an observation out to several observers; one failing does not hide the others.</summary>
public sealed class CompositeExecutionObserver : IExecutionObserver
{
    private readonly IExecutionObserver?[] _observers;

    public CompositeExecutionObserver(params IExecutionObserver?[] observers)
        => _observers = observers ?? Array.Empty<IExecutionObserver?>();

    /// <inheritdoc />
    public async Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken)
    {
        foreach (var observer in _observers)
        {
            if (observer is null) continue;
            try { await observer.OnObservedAsync(observation, cancellationToken).ConfigureAwait(false); }
            catch (Exception) { /* telemetry must not affect the run */ }
        }
    }
}

/// <summary>Fans a failure record out to several sinks; one failing does not hide the others.</summary>
public sealed class CompositeExecutionErrorSink : IExecutionErrorSink
{
    private readonly IExecutionErrorSink?[] _sinks;

    public CompositeExecutionErrorSink(params IExecutionErrorSink?[] sinks)
        => _sinks = sinks ?? Array.Empty<IExecutionErrorSink?>();

    /// <inheritdoc />
    public async Task OnErrorAsync(ExecutionError error, CancellationToken cancellationToken)
    {
        foreach (var sink in _sinks)
        {
            if (sink is null) continue;
            try { await sink.OnErrorAsync(error, cancellationToken).ConfigureAwait(false); }
            catch (Exception) { /* reporting must not add a failure */ }
        }
    }
}

/// <summary>Writes a line to several writers; all are attempted even if one throws.</summary>
public sealed class CompositeLogWriter : ILogWriter
{
    private readonly ILogWriter?[] _writers;

    public CompositeLogWriter(params ILogWriter?[] writers)
        => _writers = writers ?? Array.Empty<ILogWriter?>();

    /// <inheritdoc />
    public void Write(string line)
    {
        Exception? first = null;
        foreach (var writer in _writers)
        {
            if (writer is null) continue;
            try { writer.Write(line); }
            catch (Exception error) { first ??= error; }
        }
        if (first is not null) throw first;
    }
}
