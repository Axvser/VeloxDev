using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Metrics;

namespace VeloxDev.Extensions.Telemetry;

/// <summary>Counts exporter failures without changing the exporter's result.</summary>
internal sealed class CountingExporter<T> : BaseExporter<T>
    where T : class
{
    private readonly BaseExporter<T> _inner;
    private readonly TelemetryState _state;
    private readonly TelemetryMetrics _metrics;

    public CountingExporter(BaseExporter<T> inner, TelemetryState state, TelemetryMetrics metrics)
    {
        _inner = inner;
        _state = state;
        _metrics = metrics;
    }

    public override ExportResult Export(in Batch<T> batch)
    {
        var result = _inner.Export(batch);
        if (result == ExportResult.Failure)
        {
            _state.ExportFailed();
            _metrics.ExportFailed();
        }
        return result;
    }

    protected override bool OnShutdown(int timeoutMilliseconds) => _inner.Shutdown(timeoutMilliseconds);
}
