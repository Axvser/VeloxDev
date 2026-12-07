# Launch and configure

## Install

```powershell
dotnet tool install --global VeloxDev.Cli
dotnet tool update --global VeloxDev.Cli
veloxdev --version
```

The package is a tool, not a library. `veloxdev mcp --help` is the flag reference for the task mode.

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

- `--workspace` is required. Tasks live under `<workspace>/tasks/<uuid>/`.
- `--import-root <dir>` is repeatable and only permits copying from that tree during task creation/import.
- `--allow-execution` and `--allow-command` are host grants; a task manifest cannot add them.
- `--read-only`, `--allow-tool` and `--deny-tool` freeze the advertised/invocable surface. Deny wins.
- `--plugin-allowlist` / `--plugin-signer` verify an assembly before it is copied into a task.

## Host config

For a server, put host keys in one file and pass it explicitly:

```powershell
veloxdev mcp --config C:/srv/veloxdev/host.json
```

```json
{
  "workspace": "C:/srv/veloxdev",
  "sandbox": "docker",
  "http": true,
  "httpHost": "127.0.0.1",
  "httpPort": 8787,
  "httpTokenFile": "secrets/mcp-token",
  "maxTaskWorkers": 4,
  "taskMemoryMb": 1024
}
```

Command-line flags override scalars; lists merge config first. Paths in the file resolve from its directory. Unknown keys are refused. The file cannot name an archive, manifest, assembly or inline token; use `httpTokenFile`.

## HTTP

```powershell
veloxdev mcp --workspace C:/work --http --http-token-file C:/work/token.txt --allow-execution
```

- Default bind `127.0.0.1:8787`; the MCP endpoint is `/`.
- `/health` and `/ready` are unauthenticated; `/metrics` and MCP require `Authorization: Bearer <token>`.
- Token precedence: `--http-token-file` > `VELOXDEV_MCP_TOKEN` > `--http-token`.
- `--http-cert` serves PKCS#12; `--http-cert-pem` + `--http-key-pem` serve PEM. `--strict-security` requires
  HTTPS outside loopback.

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
| `native` / `auto` | Windows Job Object; Linux cgroup v2 (when delegated) + rlimits; macOS rlimits. |
| `windows` | Windows Job Object only. |
| `docker` | One Linux container per worker. |
| `best-effort` | Timeouts and process-tree kill only. |

Limits: `--task-memory-mb`, `--task-cpu-percent`, `--task-max-processes`, `--task-max-open-files`. Pool:
`--max-task-workers`, `--task-idle-minutes`, `--task-start-timeout-ms`, `--task-call-timeout-ms`,
`--task-max-failures`, `--max-tasks`.

Docker:

```powershell
docker build -f Src/Cli/Dockerfile.taskworker -t veloxdev-taskworker:local .
veloxdev mcp --workspace C:/work --sandbox docker
```

The task directory is mounted at `/workspace/tasks/<id>`. Docker on Windows runs Linux containers, so Windows-only
node libraries must use the native Windows backend. The Docker backend publishes a loopback control port and uses
a bridge network; it is a filesystem/resource boundary, not a network-isolated sandbox.

## Diagnostics

`WorkspaceInfo` reports the workspace, tool-surface hash, sandbox mode, limits and scan warnings. `/health` and
`/ready` describe the router, not an individual task. `DescribeTask(taskId)` carries live worker state.
