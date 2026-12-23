# Launch and configure

## Install

```powershell
dotnet tool install --global VeloxDev.Cli
dotnet tool update --global VeloxDev.Cli
veloxdev --version
```

The package is a .NET tool, not a library. Installation requires the .NET 10+ SDK; the CLI is a
framework-dependent `net10.0` tool and rolls forward to newer runtimes. On Unix, add `~/.dotnet/tools` to
`PATH` if `veloxdev` is not found. `veloxdev --help` prints every command; `veloxdev mcp --help` is the flag
reference for task mode.

## MCP configuration

stdio is the default:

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

- `--workspace <dir>` is required; it must exist. Tasks live under `<workspace>/tasks/<uuid>/`.
- `--import-root <dir>` is repeatable and only permits copying from that tree during task creation/import.
- `--allow-execution` exposes node execution tools. `--allow-command <name>` is repeatable and exposes the
  generic command tools for the named component commands (a missing `Command` suffix is appended).
- `--read-only`, `--allow-tool <name>` and `--deny-tool <name>` freeze the advertised and invocable surface;
  `--deny-tool` wins over `--allow-tool`, and `--read-only` removes mutation, layout, execution, command,
  redirect and archive-write tools.
- `--plugin-allowlist <path>` and `--plugin-signer <thumbprint>` verify an imported assembly before it is
  copied into a task; the allowlist format and signing rules are in [plugins.md](plugins.md#trust).
- `--strict-plugin-versions` refuses an imported plugin whose VeloxDev reference has a different major
  version from the host; without it the mismatch is reported as a warning.
- `--max-result-chars <n>` truncates tool results above `n` characters (default `0`, no CLI cap).
- `--metrics` exposes the `GetMetrics` tool. `--audit-file <path>` appends one JSON line per tool call;
  `--log-level trace|debug|info|warn|error` defaults to `warn`; `--log-format text|json` defaults to `text`;
  `--save-lock-timeout-ms` defaults to `10000`.

## Host config

For a server, put host keys in one file and pass it explicitly:

```powershell
veloxdev mcp --config C:/srv/veloxdev/host.json
```

```json
{
  "workspace": "C:/srv/veloxdev",
  "sandbox": "docker",
  "dockerImage": "veloxdev-taskworker:local",
  "http": true,
  "httpHost": "127.0.0.1",
  "httpPort": 8787,
  "httpTokenFile": "secrets/mcp-token",
  "maxTaskWorkers": 4,
  "taskMemoryMb": 1024,
  "logLevel": "info"
}
```

Key names are the camelCase form of the flags (`taskMemoryMb`, `maxTaskWorkers`, `httpTokenFile`,
`pluginAllowlist`, ...). Command-line flags override scalar keys; list keys (`importRoots`, `allowedCommands`,
`allowedTools`, `deniedTools`, `pluginSigners`, ...) merge config first, then command line. Paths in the file
resolve from its directory. Unknown keys and wrong JSON types are refused by name. The file has host keys
only: no archive, manifest, assembly or inline bearer token; use `httpTokenFile`. `--config` is accepted by
`mcp` only.

## HTTP

```powershell
veloxdev mcp --workspace C:/work --http --http-token-file C:/work/token.txt --allow-execution
```

`--http` requires an authentication mechanism. The simple path is a bearer token:

- `--http-token-file <path>` reads the first non-empty line; `VELOXDEV_MCP_TOKEN` supplies the same value
  from the environment; `--http-token <token>` puts it on the command line.
- Token precedence: `--http-token-file` > `VELOXDEV_MCP_TOKEN` > `--http-token`.
- `--http-credentials-file`, OIDC (`--oidc-issuer`/`--oidc-audience`) and client certificates
  (`--http-client-ca`/`--http-client-cert`) are alternative mechanisms.

Transport and endpoints:

- Default bind `127.0.0.1:8787`; the MCP endpoint is `/`.
- `/health` and `/ready` are unauthenticated and describe the router; `/ready` returns `503` while shutting
  down. `/metrics` and the MCP endpoint require authentication.
- `--http-cert <pfx>` serves PKCS#12 (`--http-cert-password-file` or `VELOXDEV_HTTP_CERT_PASSWORD` supplies
  the password); `--http-cert-pem` + `--http-key-pem` serve PEM. Changing certificate or key files reloads
  them and briefly restarts the HTTPS listener; tasks and audit state stay in the process.
- `--http-tls-min-version` accepts `1.2` (default) or `1.3`.
- `--strict-security` refuses `--http-token` and `--http-cert-password` on the command line and requires
  HTTPS when binding a non-loopback host.
- `--http-rate-limit` defaults to `600` requests/minute per principal or IP (`0` disables);
  `--http-max-body-bytes` defaults to `4194304`.

Client shape:

```json
{
  "mcpServers": {
    "veloxdev": {
      "type": "http",
      "url": "http://127.0.0.1:8787/",
      "headers": { "Authorization": "Bearer ${VELOXDEV_MCP_TOKEN}" }
    }
  }
}
```

The client environment variable must contain the first non-empty line of the token file.

## Sandbox

| Mode | Backend |
| --- | --- |
| `native` / `auto` | `auto` picks the strongest available: Windows Job Object; Linux cgroup v2 (when delegated) + rlimits; macOS rlimits. |
| `windows` | Windows Job Object only (also accepts `job`). |
| `docker` | One Linux container per worker; image from `--docker-image` (default `veloxdev-taskworker:local`). |
| `best-effort` | Timeouts and process-tree kill only (also accepts `none`). |

Per-worker limits: `--task-memory-mb` (default `1024`), `--task-cpu-percent` (default `100`),
`--task-max-processes` (default `64`), `--task-max-open-files` (default `4096`). Pool settings:
`--max-task-workers` (default `4`), `--task-idle-minutes` (default `15`), `--task-start-timeout-ms`
(default `60000`), `--task-call-timeout-ms` (default `300000`), `--task-max-failures` (default `3`),
`--max-tasks` (default `10000`).

Docker, built from a repository checkout:

```powershell
docker build -f Src/Cli/Dockerfile.taskworker -t veloxdev-taskworker:local .
veloxdev mcp --workspace C:/work --sandbox docker
```

The task directory is mounted at `/workspace/tasks/<id>`. Docker on Windows runs Linux containers, so
Windows-only node libraries must use the native Windows backend. The backend publishes a loopback control
port and uses a bridge network; it is a filesystem/resource boundary, not a network-isolated sandbox. On
Linux bind mounts the task directory must be writable by the container user.

## Diagnostics

`WorkspaceInfo` reports the workspace root, tasks directory, task count, scan warnings, tool-surface hash,
sandbox mode, limits, import roots and worker pool settings. `/health` and `/ready` describe the router, not
an individual task. `DescribeTask(taskId)` carries live worker state: `open`, `closed` or `faulted`, with pid,
surface hash, dirty flag, revision, failure count and backend.

Further reading (repository checkout): `Src/Cli/VeloxDev.Cli/README.md` covers scoped tokens, OIDC, mTLS,
audit logs and container/Kubernetes deployment.
