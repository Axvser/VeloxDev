# VeloxDev.Cli — 扩展

> 代码：`Src/Cli/VeloxDev.Cli/`。这份回答「要加一个 X，动哪几处」。

## 一、加一个任务管理工具

1. 在 `TaskAdminTools` 加一个带 `[McpServerTool]` / `[Description]` 的 public 方法；
2. 返回值按 `{"status":"ok"|"error"}` 约定序列化；
3. `TaskMcpHost` 的 `ToolRegistrar.Create(admin, policy)` 自动注册，不需要改工具清单；
4. 它是 host 级工具，不带 `taskId`；需要访问任务时自己调 `TaskStore` / `TaskRegistry`。

**错的做法**：把它注册成 `TaskScopedAIFunction`，或让任务内容决定它是否出现。任务工具面必须由 host 配置固定。

## 二、加一个任务级图工具

1. 工具实现仍只放在 `VeloxDev.Extensions.Agent` 的 `WorkflowAgentToolkit`（见该模块的 extension.md）；
2. `TaskToolCatalog.Build` 从模板会话的 `CreateToolFunctions` 自动发现；
3. 模板与 worker 必须在同一 CLI 版本、同一 host 参数下构建；worker 握手比较 `surfaceHash`，不一致会拒绝；
4. 新增类别/条件工具时，同时检查 `TaskWorkerHost.BuildOptions` 是否把对应 host 参数传给了 worker。

**错的做法**：在路由器里直接实现图工具，或按任务动态注册工具。前者绕过 Agent 的工具治理，后者破坏静态工具面。

## 三、加一个 host config 键

1. `HostConfig.KnownKeys` 加键名，`HostConfig` 加属性；
2. `HostConfig.Load` 用 `ReadString/ReadInt/ReadBool/ReadStrings` 读取并校验；路径字段必须走 `ResolvePath`；
3. `TaskRuntimeOptions.ConfigHostArguments` 把键翻译成 `CliOptions` 参数；只影响 worker 的键补进 `WorkerHostArguments`；
4. `HostConfigTests` 加合法值、类型错误、路径解析和 CLI 覆盖；
5. 文档只写 host 键；不要加 archive / manifest / assemblies / restore / inline token。

**错的做法**：让配置文件携带归档或程序集路径，或把 token 明文放进 `httpToken`。host config 只描述宿主运行参数；资源由任务导入，token 用 `httpTokenFile`。

## 三、加一个 host 参数

1. `TaskRuntimeOptions.Parse` 加分支；决定它是路由器参数、worker 参数，还是两者都要；
2. 影响工具面的参数（如 `--allow-execution` / `--allow-command` / `--read-only`）必须同时进入模板会话与 worker 的 `TaskWorkerSettings.WorkerHostArguments`；
3. 只影响传输/路由器的不必传给 worker；
4. 补 `CliOptions.Usage` 与 `TaskCli.UsageText`（如适用）。

**错的做法**：只改路由器或只改 worker。表面哈希或行为会分叉，worker 会在握手时被拒绝或工具调用缺能力。

## 四、加一个 Sandbox 后端

1. `SandboxModel.cs` 加 `SandboxKind`，`SandboxFactory.Create` 加分支；
2. 实现 `IWorkerSandbox`，返回 `WorkerSandboxProcess`；清理顺序是**先杀进程树，再清 cgroup/容器**；
3. Windows 资源限制用 Job Object，Linux 用 cgroup v2，macOS 用 rlimit；无能力时退 `BestEffort` 并在描述里说清；
4. `TaskRuntimeOptions.ParseSandbox` 接受新名字；`TaskWorkerClient` 只在 Docker 下构造 `ContainerArguments`。

**错的做法**：在 worker 内声称有硬内存限制却只设 `DOTNET_GCHeapHardLimit`；它只限托管堆。进程外资源必须由 OS 后端或容器限制。

## 五、改任务目录/元数据

1. `TaskMetadata` 加字段并考虑 `schema`；
2. `TaskStore.ValidateMetadata` 校验路径与值；
3. `TaskDirectory.Read/Write` 与 `TaskImporter` 同步；
4. `TaskStore.List` 仍只依赖 `.task.json`，不要新增根注册表；
5. 任务管理工具/CLI 输出同步。

**错的做法**：在 workspace 根新增索引文件来「加速列表」。它会把单一损坏点带回来；扫描 `tasks/*/.task.json` 是设计的一部分。

## 六、原生工具/插件

节点库仍实现 `ICliPlugin`；worker 在反序列化前 attach 服务 root。程序集由 `TaskAdminTools` / `TaskCli` 在导入时按 `--plugin-allowlist` / `--plugin-signer` 校验并复制；worker 不接收宿主 allowlist 路径。

**错的做法**：把 allowlist 路径传进 Docker 容器或让 worker 直接读 workspace 外的源 DLL；两者都会破坏隔离或路径约束。

## 七、联动清单

| 位置 | 为什么 |
|---|---|
| `TaskToolCatalog` / `TaskWorkerHost` | 工具面必须同源、同哈希 |
| `TaskMcpHost` | 管理工具与任务工具的注册、传输 |
| `TaskRegistry` / `TaskWorkerClient` | worker 生命周期、超时、熔断 |
| `VeloxDev.Cli.Tasks` | 目录/元数据/导入/快照 |
| `VeloxDev.Cli.Sandbox` | 平台限制与进程树 |
| `skills/veloxdev-use-workflow-cli/` | agent 操作面必须与工具名/语义一致 |
