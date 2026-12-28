# VeloxDev.Cli — 架构

> 代码：`Src/Cli/VeloxDev.Cli/`。一个**路由器型** MCP 宿主：只加载一次，只暴露一份静态工具面；任务存储与沙箱分别在 `Src/Cli/VeloxDev.Cli.Tasks/`、`Src/Cli/VeloxDev.Cli.Sandbox/`。

## 一、它解决什么

把 `<workspace>/tasks/<uuid>/` 下的一组独立任务暴露给一个 MCP 客户端：

```text
veloxdev mcp --workspace C:/work
        │  静态工具面，所有任务共享
        ▼
路由器 ── taskId ──► TaskWorker（每个打开的任务一个进程）
```

路由器不加载任务归档或组件程序集；worker 只加载任务 `runtime/<openId>/` 快照。任务之间通过独立进程、独立 `.lock`、独立快照隔离。

## 二、分层

| 层 | 类型 | 职责 |
|---|---|---|
| 入口 | `Program` / `TaskRuntimeOptions` / `HostConfig` | `mcp` 先读可选 `--config` host JSON，再交给 `TaskMcpHost`；`taskworker` 交给 `TaskWorkerHost`；`task` / `run` 交给 `TaskCli`；`doctor` 交给 `TaskDoctor`；`update`/`skills`/`templates` 各自命令。 |
| 路由 MCP | `TaskMcpHost` | stdio/HTTP 传输、静态工具注册、路由级 metrics。模板会话只用来生成 schema，随即销毁。HTTP 模式下封装安全头、认证、限流与全局中间件顺序。 |
| 工具面 | `TaskToolCatalog` / `TaskScopedAIFunction` / `AuthorizedAIFunction` / `SessionBoundAIFunction` | 从模板会话（`WorkflowSessionHost.CreateToolFunctions`）与 `ArchiveTools` 生成工具面；`RedirectTools` 仅在 `ExecutionEnabled` 时加入、`MetricsTools` 仅在 `MetricsEnabled` 时加入；排除 `LoadArchive`/`LoadAssemblies`/`LoadWorkflow`/`LoadWorkflowFromFile`/`SaveWorkflowToFile`。给每个任务工具加必填 `taskId`；调用时解析 taskId，检查作用域与任务属主后转发并记录审计。工具面哈希覆盖名称、参数 schema 与 MCP 注解。`SessionBoundAIFunction` 把单会话调用绑到 `WorkflowSessionHost.InvokeToolAsync`。 |
| 任务管理 | `TaskAdminTools` | `WorkspaceInfo` / `ListTasks` / `CreateTask` / `DescribeTask` / `RenameTask` / `CloseTask` / `DeleteTask` / `ResetTask` / `ImportTaskResources`；经 `AuthorizedAIFunction` 注册，按 `AdminRequiredScope` 区分 read/write/admin，`ListTasks` 与 `WorkspaceInfo` 按属主过滤。 |
| 会话池 | `TaskRegistry` / `TaskWorkerClient` | 懒启动 worker、每任务串行、最大 worker 数、空闲淘汰、调用超时、熔断与 `faulted` 状态。 |
| 任务 worker | `TaskWorkerHost` | 取 `.lock`、建 runtime 快照、建 `WorkflowSessionHost`、通过 loopback TCP 接收 `ping`/`status`/`invoke`/`shutdown`；`SaveArchive` 时写回 `source/workflow.vxwf` 并更新 `.task.json`。 |
| 任务存储 | `VeloxDev.Cli.Tasks` | UUIDv7、`.task.json`、目录扫描、创建去重、原子写、导入/快照、`.lock`。 |
| 沙箱 | `VeloxDev.Cli.Sandbox` | Windows Job Object、Linux cgroup v2/rlimit、macOS rlimit、Docker 容器、best-effort；统一启动/杀进程树。 |
| 传输 | `HttpHosting` / `ReadinessState` | HTTP 协议入口、`/health`、`/ready`、`/metrics`；stdio 默认。 |
| 安全 | `HttpSecurity.cs` / `HttpHosting` | `CredentialStore` 校验静态令牌、凭据文件、OIDC JWT 与 mTLS 客户端证书；`CliPrincipalContext` 把主体作用域（`read`/`write`/`execute`/`admin`）传给工具包装；`TrustedProxySet` 解析受信任代理头；`AuthFailureLimiter` 做认证失败限流；`ReloadingCertificateProvider` 热加载 TLS 证书与中间证书链；`CliAudit` 写 JSONL 与可选 OTLP。 |
| 策略 | `ToolPolicy` / `ToolRegistrar` | `--read-only` / `--allow-tool` / `--deny-tool` 过滤管理工具与任务工具；调用时再检查一次。 |
| 结果上限 | `CappedMcpServerTool` | 包在任务工具外层，按 `--max-result-chars` 截断。 |
| 信任 | `PluginTrustPolicy` / `AuthenticodeVerifier` | 在导入时校验程序集；worker 只接收任务目录，不接收 allowlist/signer 路径。 |

## 三、不变量

1. **路由器不碰任务代码。** 模板会话只加载 `TreeDefaultViewModel` 与宿主程序集；任务程序集只在 worker 内出现。
2. **路由器工具面只由 host 级配置决定。** 任务内容只能作为数据出现在工具结果里；manifest 的执行/命令字段对 worker 工具面的影响见 #7。
3. **surface hash 必须一致。** 路由器用模板会话生成哈希；worker 握手报告自己的哈希，不一致就拒绝该任务。
4. **一任务一写者。** worker 打开时持 `<task>/.lock`；删除/重命名/导入在关闭时也先取同一把锁。
5. **`source/` 永不加载。** 打开任务复制到 `runtime/<openId>/`；worker 只从快照加载。关闭/崩溃后快照可删。
6. **持久化只走 `SaveArchive(taskId)`。** 编辑在 worker 内存里；关闭、淘汰、崩溃的保存语义由 `CloseTask(save)` 决定。
7. **任务 manifest 的 `allowExecution` / `allowedCommands` 会合入 worker 会话，但不能越过 host 工具面。** `WorkflowSession` 计算 `execution = executionEnabled ?? (options.AllowExecution || archive.ManifestAllowsExecution)`，`allowedCommands = options.AllowedCommands ∪ archive.ManifestAllowedCommands`。路由器模板会话建在空任务/无 manifest 上，只带 `WorkerHostArguments`；manifest 声明更多能力时 worker 的工具面哈希与路由器不一致，`TaskRegistry.EnsureClientAsync` 按 `surfaceHash` 拒绝该任务。
8. **`update`、`skills` 与 `templates` 不在 MCP 工具面。** 三者只由终端命令触发：`update`/`templates` 读 NuGet V3，`skills` 默认读随 CLI 程序集嵌入的资源、显式 `--repo`/`--ref`/`--subdir` 才读 GitHub；它们都不经过路由器，也不改变 surface hash。
9. **模板由 `dotnet new` 安装。** `templates` 只负责查 NuGet、扫描 hive、识别本地挂载并拼装 `dotnet new install/uninstall`；不直接下载或解包 nupkg。
10. **鉴权主体只经 `CliPrincipalContext` 传递。** HTTP 认证中间件写入 `AsyncLocal` 与 `HttpContext.Items[HttpHosting.PrincipalItemKey]`；stdio 与离线 CLI 回落为 `CliPrincipal.Local`（全部作用域）。工具包装在转发前同时检查作用域与任务属主。
11. **任务属主是软边界。** `TaskMetadata.Owner` 记录创建者主体；无 `admin` 的主体只能看到和修改自己的任务（`TaskSummary.Owner` 与 `TaskResources` 同步过滤）。workspace 文件系统仍是单一信任域。
12. **HTTP 审计不静默丢失。** `CliAudit` 每次调用追加 JSONL 并 flush；写失败让调用显式失败（见 [pitfalls.md](pitfalls.md)）。认证失败与管理/任务工具调用都进入审计。

## 四、入口

| 要改 | 先打开 |
|---|---|
| MCP 传输、HTTP 鉴权、静态工具注册 | `TaskMcpHost.cs` |
| 凭据/OIDC/mTLS/代理/限流/审计/TLS 重载 | `HttpSecurity.cs`、`HttpHosting.cs` |
| 工具面生成/哈希/`taskId` 注入/会话绑定 | `TaskToolCatalog.cs`、`TaskScopedAIFunction.cs`、`SessionBoundAIFunction.cs`、`AuthorizedAIFunction.cs`、`CappedMcpServerTool.cs` |
| 工具主体（存档、跳转、指标） | `ArchiveTools.cs`、`RedirectTools.cs`、`MetricsTools.cs`、`WorkflowSession.cs`、`WorkflowArchive.cs`、`WorkflowSessionHost.cs` |
| 任务管理语义 | `TaskAdminTools.cs`、`TaskResources.cs`、`TaskCli.cs` |
| worker 启动/握手/调用/关闭 | `TaskRegistry.cs`、`TaskWorkerClient.cs`、`WorkerProtocol.cs` |
| worker 进程内部 | `TaskWorkerHost.cs` |
| 任务目录格式/导入/快照 | `Src/Cli/VeloxDev.Cli.Tasks/` |
| 平台限制 | `Src/Cli/VeloxDev.Cli.Sandbox/` |
| 参数解析 | `TaskRuntimeOptions.cs`、`HostConfig.cs`、`TaskCli.cs` |
| 一次性执行/预检 | `TaskCli.RunTaskAsync`、`TaskDoctor.cs` |
| 版本列表/更新检查 | `UpdateCommand.cs`、`CliVersion.cs` |
| skills 安装/更新 | `SkillsCommand.cs`、`SkillsInstaller.cs`、`BundledSkills.cs`、`GitHubSkillsClient.cs` |
| 模板列表/安装/清理 | `TemplatesCommand.cs`、`TemplateHive.cs`、`DotnetNewRunner.cs`、`TemplatePackages.cs`、`NuGetPackageClient.cs` |
