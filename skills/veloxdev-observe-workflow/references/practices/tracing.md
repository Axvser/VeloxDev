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

All names in these tables are public constants on `TelemetryNames`. A host that configures its own `TracerProvider`/`MeterProvider` must add this source and meter by name. With `VeloxTelemetry.Attach`, the package builds providers for you.

⚙ **Composing with a host that already owns providers.** Set `ExportEnabled = false` so the package creates no exporters, and register `VeloxDev.WorkflowSystem` on the host providers with `AddSource` / `AddMeter`. Alternatively, keep `Attach` as the only exporting provider for these signals and do not build a second one in the host.

## Span hierarchy

- `veloxdev.run` is one `RunAsync`; it adopts the host's current `Activity` as parent when one exists. It carries `veloxdev.run.id` when the context has a run id, `veloxdev.attempt`, and `veloxdev.outcome` on end.
- `veloxdev.branch` is one fan-out branch; `BranchEnded` closes it. It carries `veloxdev.branch.key` when a branch key is present.
- `veloxdev.node` is one node drive; it carries `veloxdev.node.type`, `veloxdev.node.attempt` and optional `veloxdev.node.detail`. It is a child of the run span, not of the branch span, because node observations do not carry the branch identity.
- `veloxdev.checkpoint.save` is one checkpoint store save. It carries `veloxdev.checkpoint.format`, `veloxdev.checkpoint.attempt`, `veloxdev.checkpoint.result` (`success` / `failure`) and, when present, `veloxdev.run.id`. On failure it also carries `error.type` (the exception full name) and sets the span status to Error with the exception message.

Retries add a `retry` event to the run span with `node.type`, `node.attempt` and the `detail` string.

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
| `veloxdev.branches.started` | counter | `branch` = `fan-out` when the branch key is present |
| `veloxdev.branch.duration` | histogram | `branch` = `fan-out` when the branch key is present |
| `veloxdev.checkpoint.save.duration` | histogram | `checkpoint.result` (`success` / `failure`) |
| `veloxdev.checkpoint.failures` | counter | `error.type` |
| `veloxdev.checkpoint.last_success_timestamp` | observable gauge | — (the value is **seconds since the last success**, not an epoch timestamp) |
| `veloxdev.telemetry.dropped` | counter | — |
| `veloxdev.telemetry.export_failures` | counter | — |

Duration histograms and the checkpoint gauge are recorded in seconds; the Prometheus exporter appends `_seconds` (and `_total` to counters). Prometheus sanitizes names: `veloxdev.runs.completed` becomes `veloxdev_runs_completed_total`; label dots become underscores (`run.outcome` → `run_outcome`). `run.outcome` carries `RunOutcome` names: `Completed`, `Cancelled`, `Failed`, `TimedOut` (and `Unknown` if a run ends without an outcome).

## Cardinality

The only metric labels are `run.outcome`, `node.type`, `error.type`, `checkpoint.result` and `branch` (fixed value `fan-out`). `failure.phase`, `node.order`, `node.attempt` and `report.level` are span-event attributes. Never add `run.id`, node ids, branch keys, messages or user payloads to a metric. `veloxdev.run.id` and `veloxdev.branch.key` are trace attributes only and are subject to sampling.

## Sampling

Head sampling is `ParentBasedSampler(TraceIdRatioBasedSampler(TraceSampleRatio))`. Keep a tail-sampling Collector in front of storage so failed and slow traces survive even when the ratio is 0.1; see [alerts.md](alerts.md).

## Failure records

`TelemetryErrorSink` receives `ExecutionError` records from the engine and from nodes that call `IRunLog.ErrorAsync`/`WarnAsync`. It adds an `error` event to the run span with `error.type` (the exception full name, or the phase name), `failure.phase`, `node.order`, `node.attempt` and `report.level`. When the record names a node, the node span also gets `error.type` and an Error status. On the `veloxdev.checkpoint.failures` metric, `error.type` is the exception short type name (`unknown` when there is no exception).

`RecordErrorMessages` controls the message text on observer error records: the run event's `error.message`, the run/node error statuses, and the node span's `exception` event (`exception.type`, `exception.message`, `exception.stacktrace`). Exception type and phase are always recorded. The checkpoint-save failure span sets its Error status from the exception message regardless of `RecordErrorMessages`.
