# Tracing and metrics

## Source names

| Signal | Name |
|---|---|
| `Meter` | `VeloxDev.WorkflowSystem` |
| `ActivitySource` | `VeloxDev.WorkflowSystem` |
| Run span | `veloxdev.run` |
| Node span | `veloxdev.node` |
| Branch span | `veloxdev.branch` |
| Checkpoint span | `veloxdev.checkpoint.save` |

A host that configures its own `TracerProvider`/`MeterProvider` must add this source and meter by name. With `VeloxTelemetry.Attach`, the package builds providers for you.

⚙ **Composing with a host that already owns providers.** Set `ExportEnabled = false` so the package creates no exporters, and register `VeloxDev.WorkflowSystem` on the host providers with `AddSource` / `AddMeter`. Alternatively, keep `Attach` as the only exporting provider for these signals and do not build a second one in the host.

## Span hierarchy

- `veloxdev.run` is one `RunAsync`; it adopts the host's current `Activity` as parent when one exists.
- `veloxdev.branch` is one fan-out branch. `BranchEnded` closes it.
- `veloxdev.node` is one node drive; it is a child of the run span, not of the branch span, because node observations do not carry the branch identity.
- `veloxdev.checkpoint.save` is one checkpoint store save. It carries `veloxdev.checkpoint.format`, `veloxdev.checkpoint.attempt`, `veloxdev.checkpoint.result` and, when present, `veloxdev.run.id`.

Retries add a `retry` event with `node.type`, `node.attempt` and the detail string. Errors add `error.type` and, only when `RecordErrorMessages` is true, the exception message.

## Metrics

| Instrument | Type | Labels |
|---|---|---|
| `veloxdev.runs.started` | counter | — |
| `veloxdev.runs.completed` | counter | `run.outcome` |
| `veloxdev.runs.duration` | histogram | `run.outcome` |
| `veloxdev.runs.active` | up/down counter | — |
| `veloxdev.nodes.started` / `completed` / `failed` / `retried` | counters | `node.type` |
| `veloxdev.node.duration` | histogram | `node.type` |
| `veloxdev.node.active` | up/down counter | — |
| `veloxdev.branches.started` | counter | `branch` (fan-out runs only) |
| `veloxdev.branch.duration` | histogram | `branch` (fan-out runs only) |
| `veloxdev.checkpoint.save.duration` | histogram | `checkpoint.result` |
| `veloxdev.checkpoint.failures` | counter | `error.type` |
| `veloxdev.checkpoint.last_success_timestamp` | observable gauge | — (the value is **seconds since the last success**, not an epoch timestamp) |
| `veloxdev.telemetry.dropped` | counter | — |
| `veloxdev.telemetry.export_failures` | counter | — |

Prometheus sanitizes names: `veloxdev.runs.completed` becomes `veloxdev_runs_completed_total`; label dots become underscores (`run.outcome` → `run_outcome`).

## Cardinality

Use `run.outcome`, `node.type`, `error.type` and `checkpoint.result` as metric labels. `failure.phase` is a span-event attribute, not a metric label. Never add `run.id`, node ids, branch keys, messages or user payloads to a metric. `veloxdev.run.id` is a trace attribute only and is subject to sampling.

## Sampling

Head sampling is `ParentBasedSampler(TraceIdRatioBasedSampler(TraceSampleRatio))`. Keep a tail-sampling Collector in front of storage so failed and slow traces survive even when the ratio is 0.1; see [alerts.md](alerts.md).

## Failure records

`TelemetryErrorSink` receives `ExecutionError` records from the engine and from nodes that call `ErrorAsync`/`WarnAsync`. The sink adds low-cardinality failure tags to the run span. `RecordErrorMessages` controls whether the message text is recorded; exception type and phase are always available.
