# VeloxDev.Extensions.Telemetry

OpenTelemetry export, tracing and health snapshots for VeloxDev compiled workflow runs.

This is **workflow runtime telemetry**, not Agent Framework instrumentation. The Agent package's
`UseAgentTelemetry` remains the place for MAF spans.

## What it does

- `TelemetryObserver` maps `IExecutionObserver` events to run/node/branch metrics and spans.
- `TelemetryErrorSink` adds low-cardinality error records to the run span.
- `TelemetryCheckpointStore` wraps a host checkpoint store with save duration, failures and last-success time.
- `VeloxTelemetry.Attach` composes with existing observer/sink/store, builds the OTel providers and restores the
  previous objects on dispose.
- Nothing is exported synchronously on the engine path: the SDK batches traces and metrics.

## DI wiring

The package carries its own DI adapter; no separate telemetry-DI package is needed.

```csharp
var services = new ServiceCollection();
services.AddVeloxTelemetry(o =>
{
    o.ServiceName = "workflow-worker";
    o.Environment = "prod";
    o.OtlpEndpoint = new Uri("http://otel-collector:4318");
});
services.AddVeloxDev();

using var provider = services.BuildServiceProvider();
using var tree = new TreeDefaultViewModel();
tree.Services(provider);

using var run = WorkflowRunContext.Create(tree);
// run.Context.Observer / ErrorSink / CheckpointStore are already composed.
```

`AddVeloxTelemetry` registers a scoped configurator; the run scope owns the attachment and disposes it.
`WorkflowRunContext.Create(tree)` creates the run as a child of the tree's graph scope, so graph-level resource
attributes can flow into the run without a second attachment path.

## Minimal wiring

```csharp
using VeloxDev.Extensions.Telemetry;

using var telemetry = VeloxTelemetry.Attach(context, o =>
{
    o.ServiceName = "workflow-worker";
    o.Environment = "prod";
    o.OtlpEndpoint = new Uri("http://otel-collector:4318");
    o.TraceSampleRatio = 0.1;
    // Prometheus is served by the OpenTelemetry Collector, not in-process.
});

await new RuntimeEngine().RunAsync(graph, context, ct);

System.Console.WriteLine(telemetry.Health.ActiveRuns);
```

For an offline test or a host that has no collector, set `ExportEnabled = false`; instruments and spans still work
for `MeterListener`/`ActivityListener` and for a later provider.

## Metrics

Counters/histograms: `veloxdev.runs.*`, `veloxdev.nodes.*`, `veloxdev.node.duration`, `veloxdev.branches.started`,
`veloxdev.branch.duration`, `veloxdev.checkpoint.*`, `veloxdev.telemetry.dropped`.

`run.outcome`, `node.type`, `failure.phase`, `error.type` and `checkpoint.result` are the only labels. Run ids and
branch keys never enter metric labels.

## Spans

`veloxdev.run` → `veloxdev.branch` / `veloxdev.node` → `veloxdev.checkpoint.save`. The run span adopts the host's
current `Activity` as parent. `veloxdev.run.id` is a trace attribute only.

## Deployment

The `Src/Test/Functional/Harness/observability/` directory (repository root) contains a reference Collector/Prometheus/Alertmanager/
Grafana/Tempo stack and alert rules. Start it with:

```bash
docker compose -f Src/Test/Functional/Harness/observability/docker-compose.observability.yml up -d
```

The library does not evaluate alerts; Prometheus/Alertmanager own that lifecycle.
