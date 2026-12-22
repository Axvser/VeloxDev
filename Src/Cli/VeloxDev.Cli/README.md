# VeloxDev.Cli

A terminal and CI host for VeloxDev workflows, exposed as **one MCP server with one static tool list** over a
workspace of isolated tasks.

The agent loads the server once. `ListTasks` / `CreateTask` manage task directories, and every task-scoped tool
takes a required `taskId`. The router routes that call to the task's own worker process; it never loads a task
archive or component assembly itself. Each worker loads a disposable copy of the task's `source/` directory, so the
imported DLLs are never locked.

```text
veloxdev mcp --workspace C:/work
```

## Install

```powershell
dotnet tool install --global VeloxDev.Cli
dotnet tool update --global VeloxDev.Cli
veloxdev --version
```

Installation requires the .NET 10+ SDK. The CLI is a framework-dependent `net10.0` tool and rolls forward to newer runtimes. On Unix, add `~/.dotnet/tools` to `PATH` if it is not already there.

## Version check

```powershell
veloxdev update --check
veloxdev update --list
```

`update` reads the NuGet V3 service index (default nuget.org, `--source` overrides it), merges the flat container
with the registration metadata, and reports stable/preview channels, publish dates and unlisted versions.
`--list` prints the table; `--json` returns the same data for scripts; `--prerelease` includes previews and
compares against the latest preview. `--check` exits `1` when a newer version is available.

```powershell
dotnet tool update  --global VeloxDev.Cli --version <version>
dotnet tool update  --global VeloxDev.Cli --version <version> --allow-downgrade
dotnet tool install --global VeloxDev.Cli --version <version>
```

The tool never replaces its own files while running. `dotnet tool` owns the install and its signature checks.

## Skills

```powershell
veloxdev skills install --dest ~/.claude/skills
veloxdev skills check   --dest ~/.claude/skills
```

`skills` discovers the skills tree from the GitHub API, downloads each `<skill>/SKILL.md` directory, and keeps a
`.veloxdev-skills.json` manifest so a later run updates, adds and removes only files it manages. `--dry-run`
compares without writing; `--check` exits `1` when changes are pending; `--json` returns the same report as
`fetch_skills.py`; `--no-clean` keeps stale managed files. The default destination is
`~/.veloxdev/skills`; `--repo`, `--ref` and `--subdir` select another tree. Set `GITHUB_TOKEN` for a private
repository or a higher GitHub API rate limit. Writes are atomic and path-checked; skills are never embedded in
the CLI package.

## Templates

```powershell
veloxdev templates list
veloxdev templates check
veloxdev templates install --platform wpf
veloxdev templates update --all
veloxdev templates uninstall --platform wpf
```

The seven `VeloxDev.<Platform>.Templates` packs are versioned independently from the CLI and Core; the command
reads each pack's own latest version from NuGet and never derives it from the CLI version. `dotnet new` remains
the installer and owns signature checking, the template cache and short-name registration; the command only
runs `dotnet new install` / `uninstall`.

`templates install` and `update` remove a local folder mount of the same pack before installing from NuGet, so a
mount used for testing cannot shadow the published package. `--hive <dir>` maps to `--debug:custom-hive` for a
disposable test hive (default `~/.templateengine`); `--dry-run` prints the `dotnet new` commands; `--json`
executes and reports the cleanup/install actions. `check` exits `1` when an installed pack is outdated or a local
mount remains. `--version`, `--prerelease` and `--source` are available on install/update.

## Client configuration

```json
{
  "mcpServers": {
    "veloxdev": {
      "command": "veloxdev",
      "args": ["mcp", "--workspace", "C:/work", "--allow-execution"]
    }
  }
}
```

`--workspace` is the only path root. Tasks live under `<workspace>/tasks/<uuid>/`; imports may also read from
`--import-root` directories, but only to copy files in.

## Host config

For a server deployment, keep host-level settings in one JSON file:

```json
{
  "workspace": "/srv/veloxdev",
  "sandbox": "docker",
  "dockerImage": "veloxdev-taskworker:local",
  "http": true,
  "httpHost": "127.0.0.1",
  "httpPort": 8787,
  "httpTokenFile": "secrets/mcp-token",
  "httpRateLimit": 120,
  "maxTaskWorkers": 4,
  "taskMemoryMb": 1024,
  "logLevel": "info"
}
```

```bash
veloxdev mcp --config /etc/veloxdev/host.json
```

- Command-line options override scalar config values.
- List values (`importRoots`, `allowedCommands`, `allowedTools`, `deniedTools`, `pluginSigners`) merge config first, then command line.
- Relative paths in the file resolve from the config file's directory.
- Unknown keys and wrong JSON types are refused by name.
- The file has host keys only: no `archive`, `manifest`, `assemblies`, restore or inline bearer token. Use `httpTokenFile`.
- `--config` is accepted by `mcp` only; `task` / `run` / `doctor` keep their CLI arguments.

## Tasks

```text
<workspace>/tasks/<uuid>/
  .task.json                 schema, id, description, revision, resources, hashes
  .lock                      exclusive worker open/edit lock
  source/
    workflow.vxwf
    workflow.vxwf.manifest.json
    lib/                     copied assemblies
  runtime/<openId>/          disposable snapshot loaded by the worker
  runs/
  checkpoints/
```

- The id is a UUIDv7; the directory name and `.task.json.id` must match.
- There is no workspace-wide registry. `ListTasks` scans direct child directories for `.task.json`; a broken or
  orphan directory is reported and skipped.
- Task creation claims a fresh directory with an atomic `mkdir`; a UUID collision retries. A short
  `.create.lock` makes the optional `requestId` idempotency key safe.
- `source/` is the canonical copy and is never loaded. Opening the task copies it to `runtime/<openId>/` and the
  worker loads only that copy. Closing or crashing the worker makes the snapshot disposable; Windows never locks
  the original DLLs.

## Tool surface

The list is a function of host flags, not of task content. A worker that reports a different surface hash is
rejected before a call reaches it.

Management tools (router-local): `WorkspaceInfo`, `ListTasks`, `CreateTask`, `DescribeTask`, `RenameTask`,
`CloseTask`, `DeleteTask`, `ResetTask`, `ImportTaskResources`.

Task-scoped tools add a required `taskId` to the library's native inspection, mutation, graph, layout, analytics
and execution tools, plus `ArchiveInfo`, `GetCapabilities`, `GetHostDiagnostics`, `SaveArchive`, `ApplyBatch` and
the redirect tools.

Deliberately absent: `LoadArchive`, `LoadAssemblies`, `LoadWorkflow`, `LoadWorkflowFromFile`,
`SaveWorkflowToFile`. A task owns one archive; changing resources is an import and a fresh open, not an in-place
runtime mutation.

Task content is data. `ArchiveInfo(taskId)`, `GetCapabilities(taskId)`, `ListCreatableTypes(taskId)` and resources
report it; they never change schemas or add tools. Execution and command tools are host-level grants:
`--allow-execution` and `--allow-command`.

## Sandbox and limits

| Host | Backend |
| --- | --- |
| Windows | Job Object: memory, CPU rate, active-process limit, kill-on-close. |
| Linux | cgroup v2 when delegated, plus rlimits and parent-death signal. |
| macOS | rlimits and process-tree kill; no cgroup. |
| Docker | `--sandbox docker`: one Linux container per worker, task directory mounted at `/workspace/tasks/<id>`. |
| Fallback | `--sandbox best-effort`: timeouts and process-tree kill only. |

Per-worker knobs: `--task-memory-mb`, `--task-cpu-percent`, `--task-max-processes`, `--task-max-open-files`.
Pool knobs: `--max-task-workers`, `--task-idle-minutes`, `--task-start-timeout-ms`, `--task-call-timeout-ms`,
`--task-max-failures`, `--max-tasks`.

Build the Docker worker image with:

```powershell
docker build -f Src/Cli/Dockerfile.taskworker -t veloxdev-taskworker:local .
```

Docker on Windows runs Linux containers; a task that needs Windows-only node libraries must use the native
Windows backend.

## Save and lifecycle

- Editing tools change the worker's in-memory graph.
- `SaveArchive(taskId)` writes the graph to `source/workflow.vxwf` and updates `.task.json` revision/hash.
- `CloseTask(taskId, save=true)` saves before eviction; `save=false` discards edits. A worker crash loses edits.
- Idle eviction saves by default. `ResetTask` clears a faulted backoff; the on-disk source is unchanged.
- `DeleteTask` closes the worker and moves the directory to `tasks/.trash` unless `permanent=true`.

## Terminal management

```text
veloxdev task list   --workspace <dir> [--query text] [--limit n] [--json]
veloxdev task create --workspace <dir> --description text
                     [--source-archive path] [--manifest path]
                     [--assembly path]... [--root-type name]
                     [--import-root dir]... [--request-id id]
veloxdev task show   --workspace <dir> --id <task-id>
veloxdev task import --workspace <dir> --id <task-id> --source-archive path
                     [--manifest path] [--assembly path]... [--root-type name]
veloxdev task delete --workspace <dir> --id <task-id> [--permanent]
```

## One-shot run and doctor

```powershell
veloxdev run --workspace C:/work --task <task-id> --start 0
veloxdev run --workspace C:/work --task <task-id> --start 3 --node-result --timeout-ms 60000
veloxdev doctor --workspace C:/work --json
```

`run` opens the task through the same worker protocol, invokes `RunCompiledWorkflow` or `GetNodeResult`, and exits
`0` only when the result's `status` is `ok`. It never saves unsaved graph edits. `doctor` checks the workspace,
task metadata scan, atomic write, exclusive lock, sandbox backend and runtime; errors exit `1`, warnings alone do
not.

## HTTP

```powershell
veloxdev mcp --workspace C:/work --http --http-token-file C:/work/token.txt --allow-execution
```

Streamable HTTP is served at `/`; `/health` and `/ready` are unauthenticated; `/metrics` and the MCP endpoint
require authentication. The legacy single token precedence is `--http-token-file` > `VELOXDEV_MCP_TOKEN` >
`--http-token`; a file token is re-read when the file changes, so rotation does not need a restart.

### Authentication and authorization

- **Static tokens**: `--http-credentials-file <json>` supplies `tokens` with per-principal `subject`, `scopes`
  (`read`, `write`, `execute`, `admin`) and optional `expiresAt`, plus `clientCertificates` mappings. The legacy
  single token grants all scopes and the subject from `--http-token-subject` (default `default`).
- **OIDC/JWT**: `--oidc-issuer`, `--oidc-audience` and optional `--oidc-jwks` validate asymmetric JWT bearer
  tokens (RS/PS/ES families). Scopes are read from `scope`/`scp`, with `--oidc-scope-prefix` (default
  `veloxdev:`) stripped when present; issuer/jwks URLs must be HTTPS outside loopback.
- **mTLS**: `--http-client-ca <pem>` and/or repeated `--http-client-cert <sha256>` require a client certificate
  on every TLS connection; CA-only certificates receive `--http-client-scopes`.
- Tool scope mapping: read-only tools need `read`; graph edits, `CreateTask` and `CloseTask` need `write`;
  execution tools need `execute`; `RenameTask`, `DeleteTask`, `ResetTask` and `ImportTaskResources` need `admin`.
  Tasks record the creating principal as `owner`; non-admin principals only see and change their own tasks.
- Failed logins are throttled per IP (`--http-auth-max-failures`, `--http-auth-failure-window-seconds`) and
  audited.

### Transport and operations

- TLS is `--http-cert` (PKCS#12) or `--http-cert-pem` + `--http-key-pem`; PEM files may carry the full chain
  (leaf first, intermediates after) and PKCS#12 files may carry intermediate certificates in the same collection.
  Certificate or key file changes reload the certificate and restart the HTTPS listener briefly (tasks and audit
  state stay in the process; MCP clients reconnect). `--http-cert-password` should come from
  `--http-cert-password-file` or `VELOXDEV_HTTP_CERT_PASSWORD`. `--http-tls-min-version` accepts `1.2` (default)
  or `1.3`.
- Post-quantum transport: TLS 1.3 hybrid key exchange (`X25519MLKEM768`, RFC 10024) follows the host TLS stack —
  OpenSSL 3.5+ on Linux (use a newer base image) or Windows Schannel with the hybrid curve enabled. Certificates
  and JWTs remain RSA/ECDSA; PQC signatures are not yet part of mainstream public PKI. Encryption at rest stays
  with the platform (encrypted volumes, Kubernetes Secrets).
- A non-loopback bind over plain HTTP is refused unless HTTPS is configured or `--http-trusted-proxy <ip|cidr>`
  declares the TLS-terminating ingress peers. Only those peers may supply `X-Forwarded-For`/`X-Forwarded-Proto`;
  `--strict-security` additionally requires the forwarded scheme to be HTTPS outside loopback.
- Security headers (`X-Content-Type-Options`, `Cache-Control: no-store`, `Referrer-Policy`, HSTS on HTTPS) are set;
  the `Server` header is suppressed.
- `--http-rate-limit` (default 600 requests/minute, `0` disables) applies to every endpoint, partitioned by
  principal when authenticated and by client IP otherwise. `--http-max-body-bytes` caps request bodies.
- `--audit-file` writes append-only JSON Lines; HTTP mode defaults to `<workspace>/audit/audit.jsonl`. It records
  tool calls (principal, tool, task, scope, outcome, duration, result size, truncated arguments) and access
  failures. `--audit-otlp-endpoint` mirrors records as OTLP/HTTP JSON logs. A failed audit write fails the tool
  call explicitly instead of silently dropping the record.
- Deploying as a container/Kubernetes service: see `Src/Cli/Dockerfile.router` and `Src/Cli/deploy/kubernetes/`.

## Trust

- Imported assemblies are verified by `--plugin-allowlist` (SHA-256) and/or `--plugin-signer` (Authenticode) before
  they are copied into a task. The worker loads only the verified, hash-pinned snapshot.
- A task manifest carries assemblies, packages and `rootType`; it does not grant execution or commands.
- Loading an assembly is code execution. Each task records its creating principal; the workspace files remain one
  trust domain, so use separate workspaces/servers for stronger tenant isolation.
- Docker mode strips host-side allowlist/signer paths from the container command; verification happens in the
  router before the copy.

## Known limits

- One task owns one archive.
- Per-task custom tools are not supported; the surface is static.
- Tool approval is per tool, not per task.
- Unsaved in-memory edits are lost when a worker is killed or crashes.
- The stdio server does not promise transparent restart after the router process dies; use HTTP plus a service
  manager for unattended deployments.
- Docker mode publishes a loopback control port, so it uses a bridge network; it is a filesystem/resource
  boundary, not a network-isolated sandbox. Use `--network none` only with a non-TCP control channel, which this
  version does not implement.
