# Export and health

## Attach once, to the session that runs

```csharp
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.Telemetry;

var context = new RuntimeContext();

using var telemetry = VeloxTelemetry.Attach(context, o =>
{
    o.ServiceName = "workflow-worker";
    o.ServiceVersion = "1.2.3";
    o.Environment = "prod";
    o.OtlpEndpoint = new Uri("http://otel-collector:4318");
    o.TraceSampleRatio = 0.1;
    o.MetricInterval = TimeSpan.FromSeconds(30);
});

await new RuntimeEngine().RunAsync(graph, context, ct);
```

`Attach` composes the existing `Observer`, `ErrorSink` and `CheckpointStore` and restores them on disposal. Keep the returned `TelemetryAttachment` alive for the lifetime of the session.

## Options

| Option | Default | Meaning |
|---|---|---|
| `ServiceName` | `veloxdev-workflow` | `service.name` on every signal; required. |
| `ServiceVersion` | null | Optional `service.version`. |
| `Environment` | null | Optional `deployment.environment`. |
| `OtlpEndpoint` | `http://localhost:4318` | OTLP/HTTP base; `/v1/metrics` and `/v1/traces` are appended when absent. |
| `ExportEnabled` | `true` | `false` keeps instruments for `MeterListener`/`ActivityListener` and skips transport. |
| `TraceSampleRatio` | `0.1` | Head sampling ratio; a tail-sampling Collector keeps errors and slow traces. |
| `MetricInterval` | 60 s | Periodic metric reader interval. |
| `RecordErrorMessages` | `false` | Include exception messages in span events. A span with `error.type` but no message is this default, not a failure. Leave off where messages may contain PII. |
| `MaxQueueSize` | 2048 when zero | Batched trace queue capacity. |
| `ExportTimeout` | 10 s | Per-export timeout; failures are counted, not thrown into the run. |

## Health snapshot

```csharp
var health = telemetry.Health;
Console.WriteLine($"{health.ActiveRuns} runs, {health.NodesFailed} failed nodes, " +
                  $"last checkpoint {health.LastCheckpointSuccessUtc}");
```

`TelemetryHealthSnapshot` exposes `ActiveRuns`, `ActiveNodes`, `LastOutcome`, `LastCheckpointSuccessUtc`, `DroppedObservations`, `ExportFailures`, `RunsStarted`, `RunsCompleted` and `NodesFailed`. Expose it from your host's health endpoint rather than parsing logs.

## Shutdown

Call `telemetry.ForceFlush(TimeSpan.FromSeconds(5))` before process exit when the last seconds of metrics matter; `Dispose` also flushes. Do not dispose the attachment while a run is still driving the same `RuntimeContext`.

## What the package does not do

- It does not start a Prometheus listener in-process. The Collector exposes `/metrics` from OTLP; see [alerts.md](alerts.md).
- It does not configure TLS, authentication or a vendor backend. Point `OtlpEndpoint` at a Collector that owns those concerns.
- It does not export Agent Framework spans. `UseAgentTelemetry` in `VeloxDev.Extensions.Agent` covers those; do not attach both to the same source.
