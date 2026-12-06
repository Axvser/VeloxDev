---
name: veloxdev-observe-workflow
description: Export VeloxDev workflow runs as OpenTelemetry metrics and traces, compose telemetry with existing observers, error sinks and checkpoint stores, expose run health, and operate the reference Collector/Prometheus/Alertmanager/Grafana stack. Use when monitoring compiled workflow runs, adding metrics or tracing, wiring alerts, or diagnosing checkpoint and run health.
---

## Responsibility

Make a compiled workflow observable from the outside: one run trace, node and branch spans, run/node/checkpoint metrics, low-cardinality failure records and a health snapshot — without putting exporter I/O on the engine path.

Package: **`VeloxDev.Extensions.Telemetry`** (namespace `VeloxDev.Extensions.Telemetry`). It depends on `VeloxDev.Core`; its optional DI adapter uses `Microsoft.Extensions.DependencyInjection.Abstractions`. It is workflow runtime telemetry, not the Agent Framework instrumentation in `VeloxDev.Extensions.Agent` (`UseAgentTelemetry`).

```powershell
dotnet add package VeloxDev.Extensions.Telemetry
```

⚙ **Register once with the host container.** `services.AddVeloxTelemetry(...)` registers a scoped `IRuntimeContextConfigurator`; `WorkflowApp.CreateRun(tree)` attaches the bridge and the run scope disposes it. The package owns this adapter itself — no separate telemetry-DI package is needed. `VeloxTelemetry.Attach` remains the manual path for hosts without a container.

```csharp
services.AddVeloxTelemetry(o => o.OtlpEndpoint = new Uri("http://otel-collector:4318"));
services.AddVeloxDev();
provider.UseVeloxDev();
using var run = WorkflowApp.CreateRun(tree);
```

⚙ **Export is batched.** `OnObservedAsync` records metrics and span events and returns; OTLP export runs on the OpenTelemetry SDK's readers and processors. A slow or unreachable Collector does not block a node.

⚙ **Metrics are not alerts.** The package exports signals. Prometheus and Alertmanager evaluate rules; the library never pages anyone.

The run semantics being observed — checkpoints, retries, timeouts and fan-out — are documented by [`veloxdev-create-workflow`](../veloxdev-create-workflow/SKILL.md).

## Shortest wiring

```csharp
using VeloxDev.Extensions.Telemetry;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

// context, graph and ct come from your host.
using var telemetry = VeloxTelemetry.Attach(context, o =>
{
    o.ServiceName = "workflow-worker";
    o.Environment = "prod";
    o.OtlpEndpoint = new Uri("http://otel-collector:4318");
    o.TraceSampleRatio = 0.1;
});

await new RuntimeEngine().RunAsync(graph, context, ct);
```

`TelemetryAttachment` exposes `Observer`, `Health` and `ForceFlush(TimeSpan?)`. Dispose flushes and restores the previous observer/sink/store.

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

⚙ `Src/Extensions/VeloxDev.Extensions.Telemetry/` — `VeloxTelemetry.Attach`, `TelemetryOptions`, `TelemetryObserver`, `TelemetryErrorSink`, `TelemetryCheckpointStore`, `TelemetryHealthSnapshot`, `TelemetryNames`.

⚙ `Src/Test/Harness/observability/` — Collector, Prometheus, Alertmanager, Tempo, Grafana and Compose. Start with `docker compose -f Src/Test/Harness/observability/docker-compose.observability.yml up -d`; see [alerts.md](references/practices/alerts.md).
