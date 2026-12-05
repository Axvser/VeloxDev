using System;
using System.Collections.Generic;
using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Extensions.Telemetry;

/// <summary>
/// One attachment of the telemetry bridge to a <see cref="RuntimeContext"/>. Disposing restores the host's previous
/// observer, error sink and checkpoint store, then flushes and disposes the providers.
/// </summary>
public sealed class TelemetryAttachment : IDisposable
{
    private readonly RuntimeContext _context;
    private readonly IExecutionObserver? _previousObserver;
    private readonly IExecutionErrorSink? _previousSink;
    private readonly IExecutionCheckpointStore? _previousStore;
    private readonly IExecutionObserver _observerComposite;
    private readonly IExecutionErrorSink _sinkComposite;
    private readonly TelemetryObserver _observer;
    private readonly TelemetryMetrics _metrics;
    private readonly TelemetryState _state;
    private readonly MeterProvider? _meterProvider;
    private readonly TracerProvider? _tracerProvider;
    private readonly ActivitySource _source;
    private bool _disposed;

    internal TelemetryAttachment(
        RuntimeContext context,
        IExecutionObserver observerComposite,
        IExecutionErrorSink sinkComposite,
        TelemetryObserver observer,
        TelemetryMetrics metrics,
        TelemetryState state,
        ActivitySource source,
        MeterProvider? meterProvider,
        TracerProvider? tracerProvider,
        IExecutionObserver? previousObserver,
        IExecutionErrorSink? previousSink,
        IExecutionCheckpointStore? previousStore)
    {
        _context = context;
        _observerComposite = observerComposite;
        _sinkComposite = sinkComposite;
        _observer = observer;
        _metrics = metrics;
        _state = state;
        _source = source;
        _meterProvider = meterProvider;
        _tracerProvider = tracerProvider;
        _previousObserver = previousObserver;
        _previousSink = previousSink;
        _previousStore = previousStore;
    }

    /// <summary>The observer attached to the context; exposed for manual composition/tests.</summary>
    public TelemetryObserver Observer => _observer;

    /// <summary>The current health snapshot.</summary>
    public TelemetryHealthSnapshot Health => _state.Snapshot();

    /// <summary>Flushes both providers without blocking the run. Intended for shutdown and tests.</summary>
    public void ForceFlush(TimeSpan? timeout = null)
    {
        var milliseconds = (int)Math.Max(1, (timeout ?? TimeSpan.FromSeconds(5)).TotalMilliseconds);
        _tracerProvider?.ForceFlush(milliseconds);
        _meterProvider?.ForceFlush(milliseconds);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (ReferenceEquals(_context.Observer, _observerComposite)) _context.Observer = _previousObserver;
        if (ReferenceEquals(_context.ErrorSink, _sinkComposite)) _context.ErrorSink = _previousSink;
        if (_context.CheckpointStore is TelemetryCheckpointStore store &&
            ReferenceEquals(store.Inner, _previousStore))
            _context.CheckpointStore = _previousStore;

        _observer.Dispose();
        _tracerProvider?.Dispose();
        _meterProvider?.Dispose();
        _source.Dispose();
        _metrics.Dispose();
    }
}

/// <summary>Starts and stops the OpenTelemetry bridge for a compiled workflow session.</summary>
public static class VeloxTelemetry
{
    private static Uri SignalEndpoint(Uri baseUri, string signal)
    {
        var text = baseUri.ToString().TrimEnd('/');
        if (text.EndsWith("/" + signal, StringComparison.OrdinalIgnoreCase)) return new Uri(text);
        return new Uri(text + "/" + signal);
    }

    /// <summary>
    /// Attaches telemetry to <paramref name="context"/>. Existing observer/sink/store are composed rather than replaced.
    /// No export is performed synchronously on the engine path.
    /// </summary>
    public static TelemetryAttachment Attach(RuntimeContext context, Action<TelemetryOptions>? configure = null)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        var options = new TelemetryOptions();
        configure?.Invoke(options);
        return Attach(context, options);
    }

    /// <summary>Attaches telemetry using an explicit options object.</summary>
    public static TelemetryAttachment Attach(RuntimeContext context, TelemetryOptions options)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        if (options is null) throw new ArgumentNullException(nameof(options));
        options.Validate();

        var state = new TelemetryState();
        var metrics = new TelemetryMetrics(state);
        var source = new ActivitySource(TelemetryNames.ActivitySource, "14.0.0");
        var observer = new TelemetryObserver(context, options, metrics, state, source);
        var sink = new TelemetryErrorSink(observer);

        var previousObserver = context.Observer;
        var previousSink = context.ErrorSink;
        var previousStore = context.CheckpointStore;

        var observerComposite = new CompositeExecutionObserver(previousObserver, observer);
        var sinkComposite = new CompositeExecutionErrorSink(previousSink, sink);
        context.Observer = observerComposite;
        context.ErrorSink = sinkComposite;
        if (previousStore is not null)
            context.CheckpointStore = new TelemetryCheckpointStore(previousStore, metrics, state, source);

        var resource = ResourceBuilder.CreateDefault()
            .AddService(options.ServiceName, serviceVersion: options.ServiceVersion);
        if (!string.IsNullOrEmpty(options.Environment))
            resource.AddAttributes(new[] { new KeyValuePair<string, object>("deployment.environment", options.Environment!) });

        MeterProvider? meterProvider = null;
        TracerProvider? tracerProvider = null;
        try
        {
            var meterBuilder = Sdk.CreateMeterProviderBuilder()
                .SetResourceBuilder(resource)
                .AddMeter(TelemetryNames.Meter);

            if (options.ExportEnabled)
            {
                var metricExporter = new CountingExporter<Metric>(new OtlpMetricExporter(new OtlpExporterOptions
                {
                    Endpoint = SignalEndpoint(options.OtlpEndpoint, "v1/metrics"),
                    Protocol = OtlpExportProtocol.HttpProtobuf,
                    TimeoutMilliseconds = (int)Math.Max(100, options.ExportTimeout.TotalMilliseconds),
                }), state, metrics);
                meterBuilder.AddReader(new PeriodicExportingMetricReader(
                    metricExporter,
                    (int)Math.Max(1000, options.MetricInterval.TotalMilliseconds)));
            }

            meterProvider = meterBuilder.Build();

            var traceBuilder = Sdk.CreateTracerProviderBuilder()
                .SetResourceBuilder(resource)
                .AddSource(TelemetryNames.ActivitySource)
                .SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(options.TraceSampleRatio)));

            if (options.ExportEnabled)
            {
                var traceExporter = new CountingExporter<Activity>(new OtlpTraceExporter(new OtlpExporterOptions
                {
                    Endpoint = SignalEndpoint(options.OtlpEndpoint, "v1/traces"),
                    Protocol = OtlpExportProtocol.HttpProtobuf,
                    TimeoutMilliseconds = (int)Math.Max(100, options.ExportTimeout.TotalMilliseconds),
                }), state, metrics);
                var queue = options.MaxQueueSize > 0 ? options.MaxQueueSize : 2048;
                traceBuilder.AddProcessor(new BatchActivityExportProcessor(traceExporter, queue));
            }

            tracerProvider = traceBuilder.Build();
        }
        catch
        {
            if (ReferenceEquals(context.Observer, observerComposite)) context.Observer = previousObserver;
            if (ReferenceEquals(context.ErrorSink, sinkComposite)) context.ErrorSink = previousSink;
            if (context.CheckpointStore is TelemetryCheckpointStore store && ReferenceEquals(store.Inner, previousStore))
                context.CheckpointStore = previousStore;
            meterProvider?.Dispose();
            tracerProvider?.Dispose();
            source.Dispose();
            metrics.Dispose();
            throw;
        }

        return new TelemetryAttachment(
            context, observerComposite, sinkComposite, observer, metrics, state, source,
            meterProvider, tracerProvider, previousObserver, previousSink, previousStore);
    }
}
