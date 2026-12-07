# VeloxDev.Cli.Sandbox — 架构

> 代码：`Src/Cli/VeloxDev.Cli.Sandbox/`。启动一个 worker 并给它 OS 级资源边界；不含任务/MCP 语义。

## 一、后端

| 后端 | 平台 | 机制 |
|---|---|---|
| `WindowsJobObjectSandbox` | Windows | Job Object：内存、CPU rate、ActiveProcessLimit、KillOnJobClose。 |
| `UnixSandbox` | Linux/macOS | Linux 尝试 cgroup v2（memory/pids/cpu），worker 自设 rlimit；macOS 仅 rlimit。 |
| `DockerSandbox` | 有 Docker | 每 worker 一个 Linux 容器；任务目录挂到 `/workspace/tasks/<id>`；loopback TCP 控制端口。 |
| `BestEffortSandbox` | 任意 | 无 OS 限制，只有超时与进程树 kill。 |

`SandboxFactory.Create` 按 `SandboxKind` 选择；`Detect` 报告本机最强后端。

## 二、类型

- `WorkerStartRequest`：可执行文件、宿主参数、容器参数、工作目录、任务目录、环境、限制、控制端口/token、镜像。
- `IWorkerSandboxProcess`：`Process`、`Kind`、`ControlPort`、`Description`、异步清理。
- `WorkerProcessStarter`：`ProcessStartInfo` + `ArgumentList`，不经过 shell。
- `LinuxCgroup`：在 `/proc/self/cgroup` 的当前 cgroup 下建子组，写 `memory.max` / `pids.max` / `cpu.max`，失败即回退。
- `PosixLimits`：worker 启动时 `setrlimit`；Linux 额外 `PR_SET_PDEATHSIG`。

## 三、不变量

1. **限制在进程外生效**：`DOTNET_GCHeapHardLimit` 只限托管堆，不能替代 Job Object/cgroup。
2. **杀进程树先于清资源**：`WorkerSandboxProcess.DisposeAsync` 先 `Kill(entireProcessTree)`，再删 cgroup/容器。
3. **Docker 只挂任务目录**；容器参数里不出现宿主路径的 allowlist/signer。
4. **控制通道是 loopback TCP + 每 worker token**；Docker 用 bridge + 发布端口，因此不是网络隔离后端。
5. `BestEffort` 必须如实报告弱隔离。

## 四、入口

| 要改 | 先打开 |
|---|---|
| 后端选择/参数 | `SandboxModel.cs` |
| Windows 限制 | `WindowsJobObjectSandbox.cs` |
| Linux/macOS | `UnixSandbox.cs`、`LinuxCgroup.cs`、`PosixLimits.cs` |
| Docker | `DockerSandbox.cs`、`Src/Cli/Dockerfile.taskworker` |
