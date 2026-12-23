# Export and health

## Attach once, to the session that runs

```csharp
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.Telemetry;
using VeloxDev.WorkflowSystem;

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

// graph (CompiledGraph) and ct come from your host.
await WorkflowEngine.RunAsync(graph, context, ct);
```

`Attach` composes the existing `Observer`, `ErrorSink` and `CheckpointStore` and restores them on disposal. Keep the returned `TelemetryAttachment` alive for the lifetime of the session.

The checkpoint decorator is installed only when `context.CheckpointStore` is already non-null at `Attach`. With `VeloxDev.Extensions.DependencyInjection`, register the store in `RuntimeServices` — `services.AddVeloxDev(w => w.RuntimeServices.AddSingleton<IExecutionCheckpointStore, MyStore>())` — so `WorkflowRunContext.Create` loads it before the telemetry configurator attaches. `IExecutionCheckpointStore` is in `VeloxDev.Core.WorkflowSystem.CompilerEx`.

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
| `RecordErrorMessages` | `false` | Include exception messages in run/node error records and span events. When off, error records still carry `error.type` and `failure.phase`; checkpoint-save failure spans always carry the exception message in their Error status. |
| `MaxQueueSize` | 2048 when zero | Batched trace queue capacity. |
| `ExportTimeout` | 10 s | Per-export timeout; failures are counted, not thrown into the run. |

`Attach` and `AddVeloxTelemetry` validate options: `ServiceName` must not be blank, `OtlpEndpoint` must be non-null, `TraceSampleRatio` must be in `[0, 1]`, `MetricInterval` and `ExportTimeout` must be positive, and `MaxQueueSize` must not be negative. `MetricInterval` is clamped to at least 1 s and `ExportTimeout` to at least 100 ms.

## Health snapshot

```csharp
var health = telemetry.Health;
Console.WriteLine($"{health.ActiveRuns} runs, {health.NodesFailed} failed nodes, " +
                  $"last checkpoint {health.LastCheckpointSuccessUtc}");
```

`TelemetryHealthSnapshot` exposes `ActiveRuns`, `ActiveNodes`, `LastOutcome` (`RunOutcome`), `LastCheckpointSuccessUtc`, `DroppedObservations`, `ExportFailures`, `RunsStarted`, `RunsCompleted` and `NodesFailed`. Read a host health endpoint from `telemetry.Health`.

## Shutdown

Call `telemetry.ForceFlush(TimeSpan.FromSeconds(5))` before process exit when the last seconds of metrics matter; `Dispose` also flushes. Do not dispose the attachment while a run is still driving the same `RuntimeContext`.

## Composition and log correlation

⚙ `Attach` creates its observer, error sink and checkpoint decorator internally (constructors are internal); read the observer through `TelemetryAttachment.Observer`.

⚙ **Composition helpers.** `CompositeExecutionObserver(params IExecutionObserver?[])` and `CompositeExecutionErrorSink(params IExecutionErrorSink?[])` call every child; a throwing child is swallowed so it cannot disturb the run. `CompositeLogWriter(params ILogWriter?[])` attempts every writer and rethrows the first exception after all were tried.

⚙ **Log correlation.** `TelemetryLogWriter(ILogWriter inner)` prefixes each line with `trace_id=<id> span_id=<id> ` while `Activity.Current` is non-null, and passes the line through otherwise. It is never attached automatically; set it on the session:

```csharp
context.LogWriter = new TelemetryLogWriter(existingWriter);
```

## What the package does not do

- It does not start a Prometheus listener in-process. The Collector exposes `/metrics` from OTLP; see [alerts.md](alerts.md).
- It does not configure TLS, authentication or a vendor backend. Point `OtlpEndpoint` at a Collector that owns those concerns.
- It does not export Agent Framework spans. `UseAgentTelemetry` in `VeloxDev.Extensions.Agent` instruments the agent with the framework's own source name, which the host registers on its providers; instrument either the agent or the chat client, not both.
