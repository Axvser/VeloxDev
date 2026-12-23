# VeloxDev.Cli.Sandbox — 架构

> 代码：`Src/Cli/VeloxDev.Cli.Sandbox/`。启动一个 worker 并给它 OS 级资源边界；不含任务/MCP 语义。

## 一、后端

| 后端 | 平台 | 机制 |
|---|---|---|
| `WindowsJobObjectSandbox` | Windows | Job Object：内存、CPU rate、ActiveProcessLimit、KillOnJobClose。 |
| `UnixSandbox` | Linux/macOS | Linux 尝试 cgroup v2（memory/pids/cpu），worker 自设 rlimit；macOS 仅 rlimit。 |
| `DockerSandbox` | 有 Docker | 每 worker 一个 Linux 容器；任务目录挂到 `/workspace/tasks/<id>`；loopback TCP 控制端口。 |
| `BestEffortSandbox` | 任意 | 无 OS 限制，只有超时与进程树 kill。 |

`SandboxFactory.Create` 按 `SandboxKind` 选择，`Auto` 在 Windows 取 `WindowsJob`、其他取 `UnixSandbox`；`Detect` 只区分 Windows（`WindowsJob`）与非 Windows（`Native`），不探测 Docker。

## 二、类型

- `WorkerStartRequest`：可执行文件、宿主参数、容器参数、工作目录、任务目录、环境、限制、宿主与容器控制端口、token、镜像。
- `IWorkerSandboxProcess`：`Process`、`Kind`、`ControlPort`、`Description`、`IAsyncDisposable` 清理。
- `WorkerProcessStarter`：`ProcessStartInfo` + `ArgumentList`，不经过 shell。
- `LinuxCgroup`：在 `/proc/self/cgroup` 的当前 cgroup 下建子组，写 `memory.max` / `pids.max` / `cpu.max` / `cgroup.procs`，失败即删除子组并回退。
- `PosixLimits`：worker 启动时只设 `RLIMIT_NOFILE`（Linux 7 / macOS 8）；Linux 额外 `PR_SET_PDEATHSIG`。不设 `RLIMIT_AS`（GC 预留虚拟地址远大于托管堆）或 `RLIMIT_NPROC`（按用户而非进程树）。
- `PosixIdentity`：Docker 的 `--user` 取宿主 uid/gid，让 bind mount 写回保持属主。

## 三、不变量

1. **限制在进程外生效**：`DOTNET_GCHeapHardLimit` 只限托管堆，不能替代 Job Object/cgroup。
2. **杀进程树先于清资源**：`WorkerSandboxProcess.DisposeAsync` 先 `Kill(entireProcessTree)`，再删 cgroup/容器。
3. **Docker 只挂任务目录**；容器参数里不出现宿主路径的 allowlist/signer（`TaskWorkerClient.FilterContainerArguments`）。
4. **控制通道是 loopback TCP + 每 worker token**；Docker 用 bridge + 发布端口，因此不是网络隔离后端。
5. **`BestEffortSandbox` 的 `Description` 自报弱隔离**：`best-effort (timeouts and tree kill only)`。

## 四、入口

| 要改 | 先打开 |
|---|---|
| 后端选择/参数 | `SandboxModel.cs` |
| Windows 限制 | `WindowsJobObjectSandbox.cs` |
| Linux/macOS | `UnixSandbox.cs`、`LinuxCgroup.cs`、`PosixLimits.cs` |
| Docker | `DockerSandbox.cs`、`Src/Cli/Dockerfile.taskworker` |
