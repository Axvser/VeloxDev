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
| 入口 | `Program` / `TaskRuntimeOptions` / `HostConfig` | `mcp` 先读可选 `--config` host JSON，再交给 `TaskMcpHost`；`taskworker` 交给 `TaskWorkerHost`；`task` / `run` 交给 `TaskCli`；`doctor` 交给 `TaskDoctor`。 |
| 路由 MCP | `TaskMcpHost` | stdio/HTTP 传输、静态工具注册、路由级 metrics。模板会话只用来生成 schema，随即销毁。 |
| 工具面 | `TaskToolCatalog` / `TaskScopedAIFunction` | 从模板会话和高权限 `ArchiveTools` 生成一份工具面；给每个任务工具加必填 `taskId`；调用时解析 taskId 并转发。工具面哈希覆盖名称、参数 schema 与 MCP 注解。 |
| 任务管理 | `TaskAdminTools` | `WorkspaceInfo` / `ListTasks` / `CreateTask` / `DescribeTask` / `RenameTask` / `CloseTask` / `DeleteTask` / `ResetTask` / `ImportTaskResources`。 |
| 会话池 | `TaskRegistry` / `TaskWorkerClient` | 懒启动 worker、每任务串行、最大 worker 数、空闲淘汰、调用超时、熔断与 `faulted` 状态。 |
| 任务 worker | `TaskWorkerHost` | 取 `.lock`、建 runtime 快照、建 `WorkflowSessionHost`、通过 loopback TCP 接收 `invoke`/`status`/`shutdown`；`SaveArchive` 时写回 `source/workflow.vxwf` 并更新 `.task.json`。 |
| 任务存储 | `VeloxDev.Cli.Tasks` | UUIDv7、`.task.json`、目录扫描、创建去重、原子写、导入/快照、`.lock`。 |
| 沙箱 | `VeloxDev.Cli.Sandbox` | Windows Job Object、Linux cgroup v2/rlimit、macOS rlimit、Docker 容器、best-effort；统一启动/杀进程树。 |
| 传输 | `HttpHosting` / `ReadinessState` | HTTP 鉴权、`/health`、`/ready`、`/metrics`；stdio 默认。 |
| 策略 | `ToolPolicy` / `ToolRegistrar` | `--read-only` / `--allow-tool` / `--deny-tool` 过滤管理工具与任务工具；调用时再检查一次。 |
| 结果上限 | `CappedMcpServerTool` | 包在任务工具外层，按 `--max-result-chars` 截断。 |
| 信任 | `PluginTrustPolicy` / `AuthenticodeVerifier` | 在导入时校验程序集；worker 只接收任务目录，不接收 allowlist/signer 路径。 |

## 三、不变量

1. **路由器不碰任务代码。** 模板会话只加载 `TreeDefaultViewModel` 与宿主程序集；任务程序集只在 worker 内出现。
2. **工具面只由 host 级配置决定。** 任务内容只能作为数据出现在工具结果里，不能增加工具、参数或执行权限。
3. **surface hash 必须一致。** 路由器用模板会话生成哈希；worker 握手报告自己的哈希，不一致就拒绝该任务。
4. **一任务一写者。** worker 打开时持 `<task>/.lock`；删除/重命名/导入在关闭时也先取同一把锁。
5. **`source/` 永不加载。** 打开任务复制到 `runtime/<openId>/`；worker 只从快照加载。关闭/崩溃后快照可删。
6. **持久化只走 `SaveArchive(taskId)`。** 编辑在 worker 内存里；关闭、淘汰、崩溃的保存语义由 `CloseTask(save)` 决定。
7. **任务 manifest 不授权。** `allowExecution` / `allowedCommands` 不改变工具面；`--allow-execution` 与 `--allow-command` 是 host 决定。
8. **`update`、`skills` 与 `templates` 不在 MCP 工具面。** 三者只由终端命令触发：`update`/`templates` 读 NuGet V3，`skills` 读 GitHub；它们都不经过路由器，也不改变 surface hash。
9. **模板由 `dotnet new` 安装。** `templates` 只负责查 NuGet、扫描 hive、识别本地挂载并拼装 `dotnet new install/uninstall`；不直接下载或解包 nupkg。

## 四、入口

| 要改 | 先打开 |
|---|---|
| MCP 传输、HTTP 鉴权、静态工具注册 | `TaskMcpHost.cs` |
| 工具面生成/哈希/`taskId` 注入 | `TaskToolCatalog.cs`、`TaskScopedAIFunction.cs` |
| 任务管理语义 | `TaskAdminTools.cs`、`TaskCli.cs` |
| worker 启动/握手/调用/关闭 | `TaskRegistry.cs`、`TaskWorkerClient.cs` |
| worker 进程内部 | `TaskWorkerHost.cs` |
| 任务目录格式/导入/快照 | `Src/Cli/VeloxDev.Cli.Tasks/` |
| 平台限制 | `Src/Cli/VeloxDev.Cli.Sandbox/` |
| 参数解析 | `TaskRuntimeOptions.cs`、`HostConfig.cs`、`TaskCli.cs` |
| 一次性执行/预检 | `TaskCli.RunTaskAsync`、`TaskDoctor.cs` |
| 版本列表/更新检查 | `UpdateCommand.cs`、`CliVersion.cs` |
| skills 安装/更新 | `SkillsCommand.cs`、`GitHubSkillsClient.cs`、`SkillsInstaller.cs` |
| 模板列表/安装/清理 | `TemplatesCommand.cs`、`TemplateHive.cs`、`DotnetNewRunner.cs`、`TemplatePackages.cs`、`NuGetPackageClient.cs` |
