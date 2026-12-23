# VeloxDev.Cli.Sandbox — 扩展

## 加一个后端

1. `SandboxModel.cs` 加 `SandboxKind`，`SandboxFactory.Create` 加分支，`Detect` 按平台报告（`Auto` 的映射也在 `Create` 里）；
2. 实现 `IWorkerSandbox`，用 `WorkerProcessStarter` 启动；
3. 返回 `WorkerSandboxProcess`，把后端资源清理放进 `cleanup`；
4. 清理顺序必须是「先杀进程树，再清 cgroup/容器」；
5. `TaskRuntimeOptions.ParseSandbox` 接受新名字并补 `CliOptions.Usage`。

**错的做法**：在 worker 里假装有硬限制。托管堆限制不是内存上限；CPU/PID/句柄必须由 OS 后端或容器提供。

## 加一个 Windows 限制

`WindowsJob.TryCreate` 里设置 `JOBOBJECT_EXTENDED_LIMIT_INFORMATION` 或 `JOBOBJECT_CPU_RATE_CONTROL_INFORMATION`。必须保留 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`；不要设置 breakaway。`AssignProcessToJobObject` 失败时返回 `null`，让上层如实降级。

## 加一个 Linux 限制

`LinuxCgroup.TryCreate` 写 `memory.max` / `pids.max` / `cpu.max` / `cgroup.procs`；任何一步失败就删除子组并返回 `null`。`Dispose` 优先写 `cgroup.kill`。宿主不允许委派 cgroup 时不能谎报硬限制（`UnixSandbox` 的 `Description` 要写明 `cgroup delegation unavailable`）。

## 加 Docker 能力

`DockerSandbox` 用 `--memory` / `--cpus` / `--pids-limit` / `--cap-drop ALL` / `--security-opt no-new-privileges` / `--read-only` / tmpfs；`--network bridge` 只挂载任务目录，控制端口用 loopback 发布。需要网络隔离时不能继续用发布 TCP 端口，必须换控制通道。
