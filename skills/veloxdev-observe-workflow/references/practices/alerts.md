# Alerts and the reference stack

## Start the stack

The Compose stack and the rule files below live in the VeloxDev source checkout; the package ships the signals,
not the stack. Any OTLP-compatible Collector plus Prometheus can evaluate the same rules.

```bash
docker compose -f Src/Test/Harness/observability/docker-compose.observability.yml up -d
```

| Endpoint | Address |
|---|---|
| OTLP/HTTP | `http://localhost:4318` |
| OTLP/gRPC | `http://localhost:4317` |
| Collector metrics | `http://localhost:8889/metrics` |
| Collector health | `http://localhost:13133` |
| Prometheus | `http://localhost:9090` |
| Alertmanager | `http://localhost:9093` |
| Grafana | `http://localhost:3000` |
| Tempo | `http://localhost:3200` |

Point `TelemetryOptions.OtlpEndpoint` at the Collector. The reference dashboard is **VeloxDev Workflow** in Grafana.

## Verify signals

```bash
curl -s http://localhost:8889/metrics | grep veloxdev
curl -s http://localhost:13133/
curl -s http://localhost:9090/-/ready
curl -s http://localhost:3200/ready
```

Set `TraceSampleRatio = 1` for this check: the default `0.1` head-samples at the root, so a single verification run has a 90% chance of producing no trace. A run through any host should then produce `veloxdev_runs_started_total` and a `veloxdev.run` trace in Tempo.

## Rules

`Src/Test/Harness/observability/prometheus/rules/veloxdev.rules.yml` ships symptom rules:

| Alert | Signal |
|---|---|
| `VeloxDevRunFailureRateHigh` | `Failed`/`TimedOut` over 5 minutes exceeds 5% |
| `VeloxDevRunDurationP95High` | p95 run duration exceeds 5 minutes |
| `VeloxDevCheckpointStale` | `veloxdev_checkpoint_last_success_timestamp_seconds` (age in seconds) exceeds 300 |
| `VeloxDevRetryRateHigh` | retry/start ratio exceeds 10% |
| `VeloxDevTelemetryDropping` | dropped observations exceed zero |

The rules use the OTel Prometheus exporter names (`veloxdev_runs_completed_total`, `veloxdev_runs_duration_seconds_bucket`, `veloxdev_checkpoint_last_success_timestamp_seconds`, `veloxdev_nodes_started_total`, `veloxdev_nodes_retried_total`, `veloxdev_telemetry_dropped_total`) and the sanitized `run_outcome` label.

Run the rule gate before changing them:

```bash
promtool check config Src/Test/Harness/observability/prometheus/prometheus.yml
promtool test rules Src/Test/Harness/observability/prometheus/rules/veloxdev.rules.test.yml
```

## Alert routing

The reference `alertmanager/alertmanager.yml` has an empty receiver on purpose. Wire your own Slack, PagerDuty or webhook receiver; the library never owns paging. Set `severity` routes so `page` reaches on-call and `ticket` goes to a queue.

## Production notes

The Compose stack is for development and integration tests. Production needs an HA Collector, TLS and authentication on OTLP, retention limits, a PII review and an alert receiver with an owner. The Collector is the contrib distribution because tail sampling lives there.
