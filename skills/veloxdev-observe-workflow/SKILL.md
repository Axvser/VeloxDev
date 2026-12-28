---
name: veloxdev-observe-workflow
description: Export VeloxDev workflow runs as OpenTelemetry metrics and traces, compose telemetry with existing observers, error sinks and checkpoint stores, expose run health, and operate the reference Collector/Prometheus/Alertmanager/Grafana stack. Use when monitoring compiled workflow runs, adding metrics or tracing, wiring alerts, or diagnosing checkpoint and run health.
---

## Responsibility

Make a compiled workflow observable: run, node, branch and checkpoint spans; run, node and checkpoint metrics; low-cardinality failure records; a health snapshot; and optional log-line correlation. Export runs on the OpenTelemetry SDK's batch processors and periodic readers, not on the engine path.

Package: **`VeloxDev.Extensions.Telemetry`** (namespace `VeloxDev.Extensions.Telemetry`). It depends on `VeloxDev.Core` and `Microsoft.Extensions.DependencyInjection.Abstractions`, and brings `OpenTelemetry` and `OpenTelemetry.Exporter.OpenTelemetryProtocol` transitively. `AddVeloxTelemetry` is the optional DI entry point. This is workflow runtime telemetry, not the Agent Framework instrumentation in `VeloxDev.Extensions.Agent` (`UseAgentTelemetry`).

```powershell
dotnet add package VeloxDev.Extensions.Telemetry
```

⚙ **Register once with the host container.** `services.AddVeloxTelemetry(...)` registers a scoped `IRuntimeContextConfigurator`; `WorkflowRunContext.Create(tree)` attaches the bridge and disposing the run context disposes it. `AddVeloxDev` and `tree.Services(provider)` come from `VeloxDev.Extensions.DependencyInjection`; `WorkflowRunContext` is in `VeloxDev.WorkflowSystem`. `VeloxTelemetry.Attach` is the manual path for hosts without a container.

```powershell
dotnet add package VeloxDev.Extensions.DependencyInjection   # for AddVeloxDev / tree.Services(provider); brings Microsoft.Extensions.DependencyInjection
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.Extensions.Telemetry;
using VeloxDev.WorkflowSystem;

var services = new ServiceCollection();
services.AddVeloxTelemetry(o => o.OtlpEndpoint = new Uri("http://otel-collector:4318"));
services.AddVeloxDev();

using var provider = services.BuildServiceProvider();
using var tree = new TreeDefaultViewModel();
tree.Services(provider);

// tree must contain a mounted ICompileEntryPoint node; ct comes from the host.
var graphs = await WorkflowEngine.CompileAsync(tree);
using var run = WorkflowRunContext.Create(tree);
await WorkflowEngine.RunAsync(graphs[0], run, ct);
```

⚙ **Export is batched.** `OnObservedAsync` records metrics and span events and returns; OTLP export runs on the SDK's readers and processors. A slow or unreachable Collector does not block a node.

⚙ **Metrics are not alerts.** The package exports signals; Prometheus and Alertmanager evaluate rules. The library never pages anyone.

Run semantics — checkpoints, retries, timeouts and fan-out — are documented by [`veloxdev-create-workflow`](../veloxdev-create-workflow/SKILL.md).

## Shortest wiring

```csharp
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.Telemetry;
using VeloxDev.WorkflowSystem;

// graph (CompiledGraph), context (RuntimeContext) and ct come from your host.
using var telemetry = VeloxTelemetry.Attach(context, o =>
{
    o.ServiceName = "workflow-worker";
    o.Environment = "prod";
    o.OtlpEndpoint = new Uri("http://otel-collector:4318");
    o.TraceSampleRatio = 0.1;
});

await WorkflowEngine.RunAsync(graph, context, ct);
```

`TelemetryAttachment` exposes `Observer`, `Health` and `ForceFlush(TimeSpan?)` (default 5 s). `Dispose` restores the previous observer/sink/store and flushes and disposes the providers.

## Where to read next

| You are about to… | Read |
|---|---|
| Wire the package, choose options and read the health snapshot | [references/practices/export.md](references/practices/export.md) |
| Understand span hierarchy, sampling and error records | [references/practices/tracing.md](references/practices/tracing.md) |
| Run the reference stack and wire Prometheus alerts | [references/practices/alerts.md](references/practices/alerts.md) |
| Diagnose missing metrics, duplicate spans, dropped signals or stale checkpoint health | [references/pitfalls/telemetry.md](references/pitfalls/telemetry.md) |

## Pitfalls

| Symptom | Read |
|---|---|
| The Collector receives nothing, or metrics are missing | [references/pitfalls/telemetry.md](references/pitfalls/telemetry.md) |
| Every span appears twice | [references/pitfalls/telemetry.md](references/pitfalls/telemetry.md) |
| The run slows down or memory grows after export starts | [references/pitfalls/telemetry.md](references/pitfalls/telemetry.md) |
| Checkpoint health stays empty or stale | [references/pitfalls/telemetry.md](references/pitfalls/telemetry.md) |
| An alert never fires although the failure is visible | [references/pitfalls/telemetry.md](references/pitfalls/telemetry.md) |

## Reference

⚙ Source-checkout references: optional, and absent when only `skills/` is present.

⚙ `Src/Extensions/VeloxDev.Extensions.Telemetry/` — `VeloxTelemetry.Attach`, `TelemetryOptions`, `TelemetryObserver`, `TelemetryErrorSink`, `TelemetryCheckpointStore`, `TelemetryHealthSnapshot`, `TelemetryNames`, `TelemetryLogWriter`, `CompositeExecutionObserver`, `CompositeExecutionErrorSink` and `CompositeLogWriter`. The observer, error sink and checkpoint store constructors are internal; create them through `Attach` or DI.

⚙ `Src/Test/Functional/Harness/observability/` — the reference Collector, Prometheus, Alertmanager, Tempo, Grafana and Compose stack. Startup, endpoints and rules are in [alerts.md](references/practices/alerts.md).
