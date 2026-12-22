# VeloxDev.Cli on Kubernetes

These manifests run the CLI as a long-lived HTTP/MCP service. They are a template, not a turnkey SaaS deployment.

## Modes

- **Ingress TLS termination**: the default `configmap.yaml` binds `0.0.0.0:8787` over HTTP and sets
  `httpTrustedProxies` to the ingress pod CIDR. Only `X-Forwarded-For`/`X-Forwarded-Proto` from that peer are
  trusted; `strictSecurity` rejects requests that do not arrive as HTTPS, and rate limiting partitions by the
  forwarded client IP. Replace `10.244.0.0/16` with the real pod or ingress CIDR.
- **End-to-end TLS at the pod**: remove `httpTrustedProxies`, add `--http-cert`/`--http-cert-pem` +
  `--http-key-pem`, mount the certificate Secret, and switch the probes and Service to HTTPS. Certificate files
  are watched and reloaded without a restart.
- **mTLS**: add `httpClientCa` (CA PEM) and/or `httpClientCertThumbprints` (SHA-256) to the host config. Every
  TLS connection must then present a client certificate chained to that CA or listed by thumbprint.
- **OIDC**: replace `httpTokenFile` with `oidcIssuer`, `oidcAudience` and optionally `oidcJwks`. Tokens are
  validated against the provider JWKS (rotated keys refresh on an unknown `kid`); scopes are read from `scope`
  or `scp` with the `veloxdev:` prefix by default.

## Identity and tenancy

- One workspace is one trust domain. Task files carry an `owner` (the authenticated principal); non-admin
  principals only see and mutate their own tasks. Use one Deployment + PVC per tenant when stronger isolation
  (filesystem, workers, credentials) is required.
- The legacy single token (`httpTokenFile`) grants all scopes and is suitable for a single client. For multiple
  clients use `httpCredentialsFile` with per-subject scopes (`read`, `write`, `execute`, `admin`) and optional
  `expiresAt`, or OIDC.
- `--strict-security` requires tokens of at least 16 characters, refuses secrets on argv, and requires TLS or a
  declared trusted proxy outside loopback.

## Operations

- Probes: `/health` and `/ready` are unauthenticated; `/metrics` requires the `read` scope.
- Audit: tool calls and authentication failures append JSON Lines to `/workspace/audit/audit.jsonl`. Add
  `auditOtlpEndpoint` (for example `http://otel-collector:4318/v1/logs`) to mirror records over OTLP/HTTP JSON.
- Scaling: MCP sessions and worker processes are local to one pod and the task store uses file locks. Keep
  `replicas: 1` per workspace, or route each tenant to its own StatefulSet/Deployment and PVC.
- Encryption at rest: the CLI does not encrypt the workspace itself; rely on encrypted PersistentVolumes and
  Kubernetes Secrets, or mount the workspace on an encrypted volume.
- Code execution: `allowExecution` / `allowedCommands` are host-level grants. Keep them off unless tasks are
  trusted, and keep the pod security context (non-root, read-only root filesystem, dropped capabilities) and
  NetworkPolicy in place.

## Create the Secret

```bash
kubectl create secret generic veloxdev-cli-auth \
  --from-file=token=/secure/veloxdev-token
```

The token file must contain one non-empty token; with `strictSecurity` it must be at least 16 characters and
owner-readable only.
