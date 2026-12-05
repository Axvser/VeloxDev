using System;

namespace VeloxDev.Extensions.Telemetry;

/// <summary>Configuration for <see cref="VeloxTelemetry"/>.</summary>
public sealed class TelemetryOptions
{
    /// <summary>Logical service name written to every exported signal.</summary>
    public string ServiceName { get; set; } = "veloxdev-workflow";

    /// <summary>Optional service version written as <c>service.version</c>.</summary>
    public string? ServiceVersion { get; set; }

    /// <summary>Optional deployment environment written as <c>deployment.environment</c>.</summary>
    public string? Environment { get; set; }

    /// <summary>OTLP/HTTP endpoint. Defaults to the standard local collector port.</summary>
    public Uri OtlpEndpoint { get; set; } = new("http://localhost:4318");

    /// <summary>Whether to create OTLP exporters. Tests and offline hosts can disable transport while keeping instruments.</summary>
    public bool ExportEnabled { get; set; } = true;

    /// <summary>Head sampling ratio for traces. Errors are still exported when a tail-sampling collector is used.</summary>
    public double TraceSampleRatio { get; set; } = 0.1;

    /// <summary>How often metric readers collect. The SDK batches; nothing is exported from the engine thread.</summary>
    public TimeSpan MetricInterval { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Record exception messages on spans and events. Off by default: messages can contain PII.</summary>
    public bool RecordErrorMessages { get; set; }

    /// <summary>Maximum queued telemetry items before the SDK drops. Zero uses the SDK default.</summary>
    public int MaxQueueSize { get; set; }

    /// <summary>Maximum time one OTLP export may take before it is abandoned and counted as a failure.</summary>
    public TimeSpan ExportTimeout { get; set; } = TimeSpan.FromSeconds(10);

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(ServiceName))
            throw new ArgumentException("ServiceName is required.", nameof(ServiceName));
        if (OtlpEndpoint is null)
            throw new ArgumentNullException(nameof(OtlpEndpoint));
        if (TraceSampleRatio < 0 || TraceSampleRatio > 1)
            throw new ArgumentOutOfRangeException(nameof(TraceSampleRatio), TraceSampleRatio, "TraceSampleRatio must be in [0,1].");
        if (MetricInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(MetricInterval), MetricInterval, "MetricInterval must be positive.");
        if (MaxQueueSize < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxQueueSize), MaxQueueSize, "MaxQueueSize cannot be negative.");
        if (ExportTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ExportTimeout), ExportTimeout, "ExportTimeout must be positive.");
    }
}
