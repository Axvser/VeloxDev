using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Extensions.Telemetry;

/// <summary>Adds structured failure records to the run span without changing how the engine handles them.</summary>
public sealed class TelemetryErrorSink : IExecutionErrorSink
{
    private readonly TelemetryObserver _observer;

    internal TelemetryErrorSink(TelemetryObserver observer) => _observer = observer;

    /// <inheritdoc />
    public Task OnErrorAsync(ExecutionError error, CancellationToken cancellationToken)
    {
        _observer.RecordError(error);
        return Task.CompletedTask;
    }
}
