# VeloxDev observability test harness

This directory is a runnable integration-test harness for the signals emitted by
`VeloxDev.Extensions.Telemetry`. The library exports OTLP; the Collector fans out to Prometheus,
Tempo and (optionally) any vendor exporter.

## Start

```bash
docker compose -f Src/Test/Functional/Harness/observability/docker-compose.observability.yml up -d
```

- OTLP/HTTP: `http://localhost:4318`
- OTLP/gRPC: `http://localhost:4317`
- Prometheus: <http://localhost:9090>
- Alertmanager: <http://localhost:9093>
- Grafana: <http://localhost:3000> (admin/admin)
- Tempo: <http://localhost:3200>

Point the package at the Collector:

```csharp
using var telemetry = VeloxTelemetry.Attach(context, o =>
{
    o.ServiceName = "workflow-worker";
    o.OtlpEndpoint = new Uri("http://localhost:4318");
});
```

## Verify

```bash
curl -s http://localhost:8889/metrics | grep veloxdev
curl -s http://localhost:9090/-/ready
curl -s http://localhost:3200/ready
```

Generate a run through any demo or test host, then query Grafana's **VeloxDev Workflow** dashboard.
Traces are sampled at 10%; the Collector's tail sampler keeps every error and every trace slower than 500 ms.

## Alerts

`prometheus/rules/veloxdev.rules.yml` carries failure-rate, p95-duration, checkpoint-staleness, retry-rate and
telemetry-drop alerts. `promtool test rules` is the intended gate; the rule expressions use the metric names
exported by the OTel Prometheus exporter (`veloxdev_runs_completed_total`, etc.).

## Notes

- This stack is for development and integration tests. Production should use a managed or HA Collector,
  TLS on OTLP, authentication, retention and PII review.
- The Alertmanager receiver is intentionally empty: wire it to your own Slack/PagerDuty/webhook receiver.
- The Collector image is the contrib distribution because tail sampling lives there.
