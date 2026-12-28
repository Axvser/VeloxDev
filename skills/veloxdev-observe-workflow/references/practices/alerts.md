# Alerts and the reference stack

## Start the stack

The Compose stack and the rule files below live in the VeloxDev source checkout; the package ships the signals, not the stack. Any OTLP-compatible Collector plus Prometheus can evaluate the same rules.

```bash
docker compose -f Src/Test/Functional/Harness/observability/docker-compose.observability.yml up -d
```

| Endpoint | Address | Notes |
|---|---|---|
| OTLP/HTTP | `http://localhost:4318` | used by `TelemetryOptions.OtlpEndpoint` |
| OTLP/gRPC | `http://localhost:4317` | for host-built gRPC exporters |
| Collector metrics | `http://localhost:8889/metrics` | scraped by Prometheus |
| Collector health | `http://localhost:13133` | |
| Prometheus | `http://localhost:9090` | |
| Alertmanager | `http://localhost:9093` | |
| Grafana | `http://localhost:3000` | admin / admin |
| Tempo | `http://localhost:3200` | |

Point `TelemetryOptions.OtlpEndpoint` at `http://localhost:4318` (the package's built-in exporter is OTLP/HTTP). The reference dashboard is **VeloxDev Workflow** in Grafana.

## Verify signals

```bash
curl -s http://localhost:8889/metrics | grep veloxdev
curl -s http://localhost:13133/
curl -s http://localhost:9090/-/ready
curl -s http://localhost:3200/ready
```

Set `TraceSampleRatio = 1` for this check: the default `0.1` head-samples at the root, so a single run usually produces no trace. The Collector's tail sampler keeps errors and traces slower than 500 ms and baseline-samples 10% of the rest, so a fast successful trace may still not reach Tempo. After a run, wait for one `MetricInterval` (default 60 s) or call `ForceFlush`; metrics then include `veloxdev_runs_started_total`, and a kept trace appears as `veloxdev.run` in Tempo.

## Rules

`Src/Test/Functional/Harness/observability/prometheus/rules/veloxdev.rules.yml` ships symptom rules:

| Alert | Rule | For | Severity |
|---|---|---|---|
| `VeloxDevRunFailureRateHigh` | `Failed`/`TimedOut` rate over 5m divided by all completed runs > 5% | 10m | `page` |
| `VeloxDevRunDurationP95High` | p95 run duration over a 5m window > 300 s | 10m | `ticket` |
| `VeloxDevCheckpointStale` | max `veloxdev_checkpoint_last_success_timestamp_seconds` (age in seconds) > 300 | 5m | `page` |
| `VeloxDevRetryRateHigh` | retried/started rate over 5m > 10% | 15m | `ticket` |
| `VeloxDevTelemetryDropping` | dropped observations rate over 5m > 0 | 10m | `warning` |

The rules use the OTel Prometheus exporter names (`veloxdev_runs_completed_total`, `veloxdev_runs_duration_seconds_bucket`, `veloxdev_checkpoint_last_success_timestamp_seconds`, `veloxdev_nodes_started_total`, `veloxdev_nodes_retried_total`, `veloxdev_telemetry_dropped_total`) and the sanitized `run_outcome` label.

The rule test uses relative paths; run it from the rules directory:

```bash
cd Src/Test/Functional/Harness/observability/prometheus/rules
promtool test rules veloxdev.rules.test.yml
```

## Alert routing

The reference `alertmanager/alertmanager.yml` has an empty receiver on purpose. The shipped rules label alerts `severity: page`, `ticket` or `warning`; wire your own Slack, PagerDuty or webhook receiver and route `page` to on-call and `ticket` to a queue. The library never owns paging.

## Production notes

The Compose stack is for development and integration tests. Production needs an HA Collector, TLS and authentication on OTLP, retention limits, a PII review and an alert receiver. The Collector is the contrib distribution (tail sampling).
