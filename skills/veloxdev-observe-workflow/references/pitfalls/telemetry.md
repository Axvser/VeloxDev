# Telemetry pitfalls

## The Collector receives nothing

**Symptom.** The host attaches telemetry, runs a graph, and `http://localhost:8889/metrics` has no `veloxdev_*` series; Tempo has no `veloxdev.run`.

**Cause.** The provider does not know the package's source/meter, export was disabled, the endpoint is wrong, or the metric interval has not elapsed. `VeloxTelemetry.Attach` builds providers with `TelemetryNames.ActivitySource`/`TelemetryNames.Meter`; a host that builds its own providers must add both names.

**Fix.** Use `Attach` for the session, or register `VeloxDev.WorkflowSystem` on both providers. Check `ExportEnabled`, `OtlpEndpoint` (base URL, not `/v1/traces`), and the Collector health endpoint; wait for `MetricInterval` or call `ForceFlush`. With `ExportEnabled = false`, instruments still record for listeners but no transport is created.

## Every span appears twice

**Symptom.** Grafana/Tempo shows duplicate `veloxdev.run` or node spans for one drive.

**Cause.** `VeloxTelemetry.Attach` was called more than once on the same `RuntimeContext`, or a host provider also listens to `VeloxDev.WorkflowSystem` while `Attach` builds exporting providers.

**Fix.** One `TelemetryAttachment` per `RuntimeContext`; dispose it before attaching another. Keep one exporting provider for the source: either `Attach` with `ExportEnabled = true`, or `Attach` with `ExportEnabled = false` plus host providers.

## Export slows the run or grows memory

**Symptom.** Node latency rises with export enabled, or the process grows while the Collector is down.

**Cause.** A host-built synchronous exporter, a `MaxQueueSize` too large for the process, or export failures not being observed.

**Fix.** Leave transport to the SDK's batched processors; keep `ExportTimeout` finite; watch `veloxdev.telemetry.export_failures` and `veloxdev.telemetry.dropped`; lower `MaxQueueSize` when memory matters. Do not await network work in `IExecutionObserver`.

## Checkpoint health stays empty

**Symptom.** `attachment.Health.LastCheckpointSuccessUtc` is null and there is no `veloxdev.checkpoint.save.duration` series.

**Cause.** `Attach` only wraps a checkpoint store that is already set on the context. A store assigned after `Attach` bypasses `TelemetryCheckpointStore`.

**Fix.** Assign `context.CheckpointStore` before `VeloxTelemetry.Attach`, or register `IExecutionCheckpointStore` in `RuntimeServices` so `WorkflowRunContext.Create` loads it before the telemetry configurator attaches. If the store is replaced later, dispose the attachment and attach again with the new store; `TelemetryCheckpointStore`'s constructor is not public.

## An alert never fires although failures are visible

**Symptom.** The dashboard shows failed runs, but Alertmanager stays quiet.

**Cause.** The rule uses the raw OTel metric name instead of the Prometheus-sanitized name, or the `run_outcome` label spelling, or the alert is routed to an empty receiver.

**Fix.** Use the exporter names in `Src/Test/Functional/Harness/observability/prometheus/rules/veloxdev.rules.yml` (`veloxdev_runs_completed_total`, `run_outcome`, etc.), run `promtool test rules` from the rules directory, and wire the receiver in `alertmanager.yml`. The checkpoint gauge is an **age in seconds**, so its rule compares `max(...)` to 300; do not subtract it from `time()`.
