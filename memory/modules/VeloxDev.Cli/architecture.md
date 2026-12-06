# VeloxDev.Cli — 架构

> 代码：`Src/Cli/VeloxDev.Cli/`。一个无头宿主，同时是一个 stdio MCP 服务。
> 它不重写图模型、命令、编译器或运行时 —— 它把 `VeloxDev.Extensions.Agent` 已经治理过的那套工具原样发出去。

---

**构建**：项目总是 `ProjectReference` 工作区的 `VeloxDev.Extensions.Agent`；打包时这条引用会变成对
Core.Extension 当前 `<Version>` 的包依赖。Debug 直接构建；Release 下如果 Extension 的 Release 档引用的
Core / Generator 版本还不在 NuGet 上，就要 `-p:VeloxDevLocalCore=true`，否则还原失败、CLI 编译失败。
`Src/Directory.Build.targets` 在该属性下同时把 Core 和 Generator 换成工作区工程
（`Examples/Directory.Build.targets` 对示例做同一件事）。

**`TargetFramework` 必须留在 `net8.0`**：`RollForward=LatestMajor` 是「.NET 8 or newer」的兑现方式，而 `McpProtocolTests.CliLocation()` 直接拼 `bin/<Configuration>/net8.0/veloxdev.dll` 启动进程。提到更高 TFM 时，测试会静默启动 `bin/` 里旧的 net8.0 产物，或在全新 clone 上 `File.Exists` 失败。

**Agent 使用指南**：`skills/veloxdev-use-workflow-cli/`（`SKILL.md` + `references/practices/{launch,tools}.md`
+ `references/pitfalls/runtime.md`）。安装/启动、工具循环、执行与 job 语义、路径/重定向/日志规则都在这份里；
CLI 的行为改了要同步它，否则 agent 会按旧工具名或旧语义操作。

## 一、它解决什么问题

把「工作流归档 + 依赖程序集」变成一个 agent 可以直接操作和执行的进程：

```
graph.json + lib/*.dll
        │
        ├─ veloxdev mcp   →  stdio MCP：检查 / 编辑 / 编译 / 执行 / 保存
        └─ veloxdev run   →  一次性执行，给人和 CI 用
```

## 二、分层与数据流

| 层 | 类型 | 职责 |
|---|---|---|
| 参数 | `CliOptions` | 解析 `mcp` / `run` / `init` / `doctor` / `version`，拒绝未知项；`--archive` 除 doctor 外必填，`run` 还要 `--start` |
| 归档 | `WorkflowArchive` | 读文档与 sidecar 清单；把程序集路径解析为绝对路径并锁在清单目录内 |
| 依赖 | `PluginLoader` | 把程序集载入默认 ALC；`AssemblyDependencyResolver` + 目录探测；强制跑模块初始化器。默认先复制到每进程的 `tasks/{pid-rand}_{timestamp}/` 再加载，源 bin 不再被锁 |
| 会话 | `WorkflowSession` | 反序列化树、建 `WorkflowAgentScope` / `WorkflowAgentToolkit`、生成工具面、保存归档 |
| 会话宿主 | `WorkflowSessionHost` / `SessionBoundAIFunction` / `SessionLease` | 持有当前会话；工具是稳定代理，`LoadArchive` 换会话时不重注册工具；旧会话等最后一个 lease 释放再销毁；持有 `ToolPolicy`、`CliMetrics` 与审计文件 |
| 宿主 | `McpHost` | 建 Host、把日志改去 stderr、注册 stdio 或 HTTP 传输；HTTP 侧配置绑定地址、请求体上限、限流、TLS 与固定端点 |
| HTTP | `HttpHosting` / `ReadinessState` | 加载 PKCS#12/PEM 证书（PEM 在 Windows 上重导入）、判定免鉴权路径、把 `ApplicationStopping` 落到 `/ready` 的 503 |
| 策略 | `ToolPolicy` / `ToolRegistrar` | `--allow-tool` / `--deny-tool` / `--read-only`；注册时过滤工具面，调用时 `SessionBoundAIFunction` 与 `ArchiveTools` 再校验；手写工具用反射按属性注册 |
| 结果上限 | `CappedMcpServerTool` | 包在全部已注册工具的最外层，超长结果换成 `status:truncated` 信封；`--max-result-chars` 为 0 时不包 |
| 观测 | `CliLog` / `CliMetrics` / `RecordedMcpServerTool` | stderr 文本或 JSONL；每工具 count/duration/failures 与 run 计数；执行/句柄/重定向这类不自记的工具由 `RecordedMcpServerTool` 统一记录 |
| 预检 | `DoctorCommand` | 只读检查运行时、归档/清单、程序集元数据、漂移、工作区、HTTP token、执行模式；不加载插件代码 |
| 归档工具 | `ArchiveTools` | `ArchiveInfo` / `LoadArchive` / `SaveArchive` / `LoadAssemblies` / `GetCapabilities` / `GetHostDiagnostics` / `GetAuditLog` / `ApplyBatch` 这些非图命令 |
| 插件宿主 | `CliPluginHost` / `CliServiceRegistry` / `CliCompositeHelperLocator` | 扫描显式加载的程序集里的 `ICliPlugin`，在反序列化前建 `WorkflowServices` root 并 attach；多个 locator 合成一个 `IHelperLocator`；`GetHostDiagnostics` 报告插件、服务与每个节点的 helper 类型 |
| 执行隔离 | `WorkerRunner` / `ExecutionTools` / `WorkerHandleTools` / `WorkerJobRegistry` / `WorkerEnvironment` | 默认把节点代码放到 `veloxdev run` 子进程里跑；子进程拿的是当前内存图的临时快照，跑完写回 post-run 树（`stateFile`）。句柄式运行与节点级执行走 `WorkerControlClient` 的长驻 worker；节点级操作使用独立的快照会话，返回 `stateFile`。后台任务用 `StartWorkflow` 起，`GetWorkflowJob`/`CancelWorkflowJob` 管理；`WorkerEnvironment` 把堆上限写进子进程环境。`GetCompiledRunStatus` 的 `maxDataChars`/`dataOffset` 原样透传到 worker，隔离与 in-process 的分页结果一致 |
| 重定向 | `RedirectPolicy` / `RedirectTools` | 会话级的 `RuntimeContext.HostRedirect`，只对没有 `IRedirectable` 的失败节点生效；MCP 面是 `SetRedirectOnError` / `ClearRedirectOnError`，仅在执行开启时注册 |
| 上下文 | `SessionResources` / `SessionPrompts` | 只读 resources（`veloxdev://archive/info`、`.../manifest`）与 `workflow-operator` prompt；都走 `host.Acquire()`，换档后读新会话 |
| 路径沙箱 | `WorkspaceRule` / `WorkerStatePaths` | `--workspace` 可选；启动路径、`LoadArchive`、`SaveArchive`、`LoadAssemblies`、检查点、日志、审计文件、`--output-tree` 都必须在其下；先解析已有路径分量上的链接再做前缀比较。worker 的临时快照由 `CliOptions.HostTransientArchive` 豁免 archive 检查；可采纳的 `stateFile` 由 `WorkerStatePaths` 写到 `<workspace>/.veloxdev/worker`（无工作区时落 `%TEMP%/veloxdev-worker`），因此 `LoadArchive(stateFile)` 仍在沙箱内 |
| 插件信任 | `PluginTrustPolicy` / `AuthenticodeVerifier` | `--plugin-allowlist`（SHA-256，宿主输入）与 `--plugin-signer`（Windows Authenticode 签名者指纹）；`PluginLoader` 对显式、传递依赖与原生库逐个 `Enforce`；清单不是信任根；worker 继承同一策略；诊断与 doctor 报告 `pluginTrust` |
| 启动配置 | `CliConfigLoader` / `CliConfig` | 用户级启动配置 → 从 cwd 向上最近的项目级启动配置 → `--config` → 命令行；配置内路径相对配置文件；项目配置默认不可信，代码相关键需 `--trust-project-config` 或 `VELOXDEV_TRUST_PROJECT_CONFIG=1`；worker 用 `--no-config` |

`run` 与 `mcp` 走同一个 `WorkflowSession`，并且 `run` 调的是同一个 `RunCompiledWorkflow` AIFunction ——
两条路径的执行语义不会分叉。

## 三、不变量

1. **依赖必须先于反序列化载入。** 序列化器通过 `VeloxJsonRegistry.TypeOf(name)` 解 `$type`，**没有**
   `Type.GetType` 兜底。插件的生成注册代码在模块初始化器里；`PluginLoader.Load` 用
   `RuntimeHelpers.RunModuleConstructor` 强制它跑，否则文档里的自定义类型会报「没有注册 reader」。
   **根类型不在文档里**：序列化器只在「运行时类型 ≠ 声明类型」时写 `$type`，宿主用
   `treeViewModel.Serialize()`（声明类型就是具体树）时根节点没有标记。CLI 因此支持清单的 `rootType`
   与 `--root-type`；缺省才是 `TreeDefaultViewModel`。`WorkflowSession.ResolveRootType` 先查注册表、
   再查 `Type.GetType`、最后扫已加载程序集，所以插件类型只要已载入就能被指名。
2. **保存会补上根 `$type`。** `SaveArchive` 通过 `Scope.Tree.Serialize()`（静态类型是
   `ITreeComponent`）写盘，运行时类型与声明类型不同，所以保存的文件自带根类型标记；下次加载无需
   清单的 `rootType`。
3. **换归档是换会话，不是换树。** 工具包的 `LoadWorkflow` 仍被排除（`WorkflowStateTracker` 持有构造时的树）。
   `LoadArchive` 新建整个 `WorkflowSession`，由 `WorkflowSessionHost` 原子换引用；原生工具是
   `SessionBoundAIFunction` 代理，schema 来自启动会话、调用落到当前会话，所以工具列表不用变。旧会话在最后
   一个 `SessionLease` 释放后销毁。**in-process 模式拒绝换档**：工具包的运行句柄属于旧会话，没有安全迁移。
   隔离 worker 是独立快照，换档不影响它们。
4. **执行工具是显式开关，而且默认在子进程里跑。** `--allow-execution` 或清单的 `allowExecution` 才开放执行；
   默认工具面只有 `RunCompiledWorkflow` / `GetNodeResult`，由 `ExecutionTools` → `WorkerRunner` 起一个
   `veloxdev run` 子进程。临时快照是 `Scope.Tree.Serialize()`（带根 `$type`），依赖路径来自
   `Plugins.LoadedPaths`，重定向设置与检查点文件一并传给子进程。`--in-process-execution` 才把工具包的
   `Execution` 类别放回来（可用暂停/续跑/句柄），代价是节点代码回到服务进程。`run` 模式本身就是短命进程，
   强制 in-process。
5. **stdout 是协议。** Hosting 默认的 console logger 写 stdout，`McpHost` 必须
   `ClearProviders()` + `LogToStandardErrorThreshold = Trace`；否则一行日志就破坏 JSON-RPC 流。
6. **工具名不另起一套。** 图工具直接从 `CreateTools(...)` 取 `AIFunction`，用启动会话的模板做 schema，
   再包成 `SessionBoundAIFunction` 交给 `McpServerTool.Create`。新增工具应改工具包，而不是在 CLI 里写第二份。
7. **编辑只改内存。** `SaveArchive` 才落盘：默认 compact，先写临时文件，存在旧档时复制为 `<path>.bak`，再替换并更新 `ArchivePath`。`dryRun` 只序列化并报告 bytes/format/counts，不建目录、不写盘、不改 `ArchivePath`。MCP 的编辑工具没有隐式写文件。
8. **默认的执行边界是进程。** `WorkerRunner` 的子进程死掉只会得到一个 `{status:error, stderr}` 结果，
   MCP 服务继续活着；超时/取消后父进程 `Kill(entireProcessTree)`，返回 `outcome: Cancelled`（不是基础设施
   错误）。`--max-concurrent-runs` 用宿主级 `SemaphoreSlim` 限流；`--worker-kill-grace-ms` 控制超时后的
   强杀宽限。后台任务在 `WorkerJobRegistry` 里：Start 时**立即拿一个会话 lease**（快照语义，之后换档不影响它），
   再等 worker 槽；任务结束才释放 lease/槽。`--in-process-execution` 明确放弃这条边界。
9. **重定向是会话级宿主策略。** `RedirectPolicy` 装在 `WithSessionConfiguration` 里，`HostRedirect` 只被
   引擎用于**没有** `IRedirectable` 的失败节点；节点自己的契约（包括返回 null 继续）优先。非法宿主目标
   会结束整轮而不是被忽略；策略抛异常按 Redirect 档失败。引擎每次失败都会重新校验上游关系，所以单个
   会话设置不会替所有失败背书。
10. **检查点默认在内存。** `--checkpoint-file` 换 `FileCheckpointStore`；隔离模式下子进程写同一个文件，
    但目前只有 in-process 面暴露 `ContinueCompiledWorkflow`。
11. **日志与状态都有落盘出口。** `--log-file` 在 in-process 模式下由宿主持有 `TextWriterLogWriter`（跨换档
    不关）；**隔离模式宿主不打开 writer**，只解析路径并传给 worker —— `TextWriterLogWriter.For` 用
    `FileShare.Read`，父子各开一个会冲突。运行结果因此带 `logFile`；否则结果只有受 64 KiB 上限约束的日志。
    隔离 worker 跑完写 post-run 树，结果带 `stateFile`，由 `LoadArchive` 显式采纳 —— **不自动合并**，
    避免覆盖运行期间的编辑。
12. **插件版本不匹配要说出来。** 默认 ALC 按简单名统一，`PluginLoader` 加载后检查直接引用的
    `VeloxDev.Core` / `VeloxDev.Extensions.Agent` 版本，写进 `Warnings`，并由 `ArchiveInfo.compatibility`
    给出 `exact | unified | incompatible`（major 不同才是 incompatible）。默认只警告；
    `--strict-plugin-versions` 让 major 不匹配在 `Load` 时直接抛错。检查只发生在显式 `Load` 的程序集上：
    由 `AssemblyDependencyResolver` / 目录探测自动解析的传递依赖走 `LoadResolved`，不经过
    `CheckVersionsUnsafe` —— 想在兼容性里看到某个 DLL，就得把它写进 manifest 或 `--assembly`。
    这三个状态只是**漂移标签**，不是兼容性判定：真正的耦合在视图模型层，`Core` 的组件引用
    `wanted >= loaded` 一律可用，`wanted < loaded` 可低到 `10.0.1`（AOT 友好序列化完善后的首个版本），
    再低才需要重建；`Core.Extension` 不是统一模型层、变动频繁，任何版本差异都应当作风险告知用户。
    审计环在 `WorkflowSessionHost`：原生工具经 `InvokeToolAsync` 自动记录，`ArchiveTools` 的
    `LoadArchive` / `SaveArchive` / `LoadAssemblies` / `ApplyBatch` 显式调用 `RecordToolCall`；`GetAuditLog`
    读最近 500 条。`GetCapabilities` 列出实际暴露的工具名（含 `McpHost` 直接注册的执行/归档/**重定向**工具）、
    执行模式与结果上限。重定向工具在两种执行模式下都注册，所以 `ExecutionEnabled` 时两份名单都要加；
    漏掉时 `toolCount` 会小于 `ListTools` 的实际数量（`WorkflowSession.DescribeCapabilities`）。`ApplyBatch` 只接受 `Mutation` / `Layout` 工具，最多 100 条；`stopOnError` 时先把当前树写成
    归档目录下的临时快照，首个失败后用 `ReloadAsync` 以快照换会话（`stateFile` 保留，原归档不动），
    `--in-process-execution` 下拒绝这种回滚。`--single-archive` 在 `WorkflowSessionHost.ReloadAsync` 入口直接拒绝
    换档：一个进程只服务一份文档，运行时 ID 因此在整个进程生命周期内稳定；`ArchiveInfo` 的
    `runtimeIdScope` / `idStability` 区分 `process` 与 `loaded-graph`。
13. **路径沙箱是 opt-in，并解析已有链接。** `WorkspaceRule.Normalize` 要求工作区目录存在；`Ensure` 先把工作区与
    目标路径逐分量解析 symlink/junction（`ResolveLinkTarget(returnFinalTarget:true)`），再用平台相关的大小写比较
    `工作区 + 分隔符` 前缀；尚不存在的分量按字符串拼接。`WorkflowSession` 在启动、换档、保存、加载程序集、
    检查点/日志/审计文件/输出树处都调用它。`WorkerControlClient` 会把 `--workspace` 传给长驻 worker（插件与用户路径需要它），
    但 worker 的 snapshot 是父进程写在 `%TEMP%/veloxdev-control` 的宿主文件；`CliOptions.CreateWorker` 置
    `HostTransientArchive`，`WorkflowSession.Create` 据此跳过 archive 检查，其余用户路径仍受沙箱约束。
14. **只读上下文也走 MCP。** `SessionResources` 提供 archive info/manifest 两个资源，`SessionPrompts`
    提供 `workflow-operator`；两者都用 lease 取当前会话，换档后自然读新归档。
15. **工具包是本地包。** `PackAsTool` + `ToolCommandName=veloxdev`，`dotnet pack -c Release
    -p:VeloxDevLocalCore=true` 生成 nupkg 与 snupkg；包内已带 Core/Extension/MCP 依赖。许可证与 README 由
    `PackageLicenseFile` 加对应 `None Include` 两条共同提供；SourceLink 读 git 远端写 repository commit，副本没有
    远端时只警告、包仍生成。发布仍走仓库的 release skill。
16. **依赖先复制再加载。** `PluginLoader.Load` / `OnResolving` 把解析到的 DLL 复制到 CLI 目录下的
    `tasks/{pid-rand}_{timestamp}/`（目录不可写时回退 `LocalAppData/VeloxDev/tasks` 或 `%TEMP%`），
    每个进程一个目录；`tasks/.lock` 只包住建目录这一步，冲突时用带 `-independent` 的唯一目录继续。
    加载的是副本，所以源 `bin` 不被句柄锁住、可以在服务运行时重新构建；原生库同样复制到 `native/`。
    `--no-assembly-copy` 关闭复制，`ArchiveInfo.assemblyCopy` / `assemblyStaging` 报告状态与目录。
17. **执行日志默认落 CSV。** `RunLogCsv.TryWrite` 把结果的 `logs`（逐行）与 `failures`（逐条）写到任务目录的
    `runs/<时间戳>_<工具>.csv`，UTF-8 带 BOM；`WorkflowSession.AttachRunCsv` 再给结果加 `csvFile`。
    隔离执行在 `ExecutionTools`、后台任务在 `WorkerJobRegistry`、in-process 执行在
    `WorkflowSessionHost.InvokeToolAsync` 三处接入；`--no-run-csv` 关闭。编译计划没有独立日志流，仍是
    `CompileWorkflow` / `CompileNodeResult` 的 JSON。
18. **HTTP 的鉴权边界是固定的。** `/health` 与 `/ready` 不鉴权，MCP 端点与 `/metrics` 要 bearer；token 优先级
    `--http-token-file` > `VELOXDEV_MCP_TOKEN` > `--http-token`，生效来源为命令行时打一条警告，任何路径都不打印
    token 值。限流只挂在 `MapMcp()`，按远端 IP 固定窗口；`MaxRequestBodySize` 在 Kestrel 上统一设置；
    `ApplicationStopping` 把 `/ready` 置 503。TLS 只由显式证书开关打开，默认仍是 HTTP。
19. **工具策略在注册与调用两处执行。** `ToolPolicy` 的 deny 优先于 allow，`--allow-tool` 非空时其余工具全部移除；
    `--read-only` 用工具包类别判定（Query/Graph/Analytics/State），Mutation 与 Execution 除外，Layout 整类不纳入。
    `ToolRegistrar` 按 `[McpServerTool]` 反射注册手写工具，`GetCapabilities.tools` 与 `toolPolicy` 用同一策略。
20. **结果上限在 MCP 最外层。** `CappedMcpServerTool` 包住全部已注册工具；超长文本返回 `status:truncated`
    信封（含 originalLength/limit）。`--max-result-chars` 为 0 时不包，工具包自己的 64 KiB 上限仍然独立生效。
21. **观测与审计各自落盘。** `CliLog` 写 stderr，默认 warn、可 JSONL；`CliMetrics` 由 `RecordToolCall` 更新，
    `GetMetrics` 与 `/metrics` 读同一份；`RecordedMcpServerTool` 只补记原生/归档之外的工具，避免重复计数。
    `--audit-file` 在环形缓冲锁之外逐条 `File.AppendAllText`（关闭即 flush），写失败只警告一次，不影响调用结果。
22. **保存有跨进程锁。** `ArchiveTools.SaveArchive` 在非 dryRun 时用 `FileShare.None` 持有 `<archive>.lock`，
    按 `--save-lock-timeout-ms` 重试，超时返回明确错误；只有持锁者删除锁文件。真实写入仍是临时文件 + 备份 + 替换。
23. **doctor 不执行用户代码。** 插件漂移由 `PEReader`/`MetadataReader` 读程序集名与引用；归档/清单复用
    `WorkflowArchive.Load`；`--archive` 可缺省，`--http` 缺 token 记 error 而不是用法错误；无 error 退出 0。
24. **签名校验保持 opt-in。** 默认值不变；`--verify-package-signatures` 与包级 `requireSignature` 显式开启，
    `--strict-security` 只在有 `--restore` 时隐含全量校验，并拒绝命令行 token 与非 loopback 明文绑定。
25. **worker 环境在父进程设置。** `WorkerEnvironment.Apply` 把 `--worker-max-memory-mb` 写成
    `DOTNET_GCHeapHardLimit` 十六进制字节，`WorkerRunner` 与 `WorkerControlClient` 起子进程时都调用。
26. **插件 root 必须先于树的反序列化。** `WorkflowSession.Create` 在 `VeloxJsonSerializer.Deserialize` 之前调用
    `CliPluginHost.Create`；节点构造函数会立刻安装 `ContainerNodeHelper`，locator 必须在那一刻可从
    `WorkflowServices.Root` 解析。`ICliPlugin.Configure` 只注册，`Initialize` 在 attach 之后、反序列化之前；
    `Configure`/实例化失败是启动错误，`Initialize` 失败只记 warning 并保留服务注册。每个会话一个 root；
    `Dispose` 只在 `WorkflowServices.Root` 仍是自己时 detach。插件发现只扫描 `PluginLoader.LoadedAssemblies`
    （manifest/`--assembly` 显式加载的），不扫传递依赖。`LoadAssemblies` 之后发现的插件只报「需要重启」。
27. **多个 locator 必须合成。** `CliServiceRegistry` 把每个插件的 `IHelperLocator` 收进列表，
    `CliCompositeHelperLocator` 按注册顺序取第一个非空答案；其他服务类型重复注册是错误。
    Demo Lib 的 `DemoCliPlugin` 与第三方库因此可以共存；`TreeViewModel` 的 `DemoWorkflowServices.EnsureAttached`
    仍是 GUI 宿主的兜底。
28. **通用命令与节点级执行是显式能力。** `--allow-command` / manifest `allowedCommands` 为空时 `Command` 类别
    不注册；非空时 `ExecuteCommandOnNode` / `ExecuteCommandById` 出现，并且在 MCP 元数据里算 Execute。
    它们跑在服务器进程、对活树生效。隔离模式下 `WorkerHandleTools` 把 `ExecuteNode` / `ExecuteNodes` /
    `BroadcastNode` / `ReverseBroadcastNode` 代理给 worker 的独立节点快照会话，结果带 `stateFile`；不与正在跑的
    run 句柄共用会话，也不自动合并回父树。
29. **换档必须把旧树一起关掉。** `WorkflowSession.DisposeAsync` 在 `Scope.DisposeAsync` 之后关 `Scope.Tree`
    （优先 `IAsyncDisposable`）：卸载组件 helper，释放它们对 `WorkflowServices` root 的订阅与 tick 注册。
    `WorkflowSessionHost._retired` 是列表而不是单槽：租约未释放时连续换档会累积多个旧会话，最后一笔租约释放
    （或宿主 `DisposeAsync`）时逐个销毁。默认 ALC 不能卸载程序集字节；热插拔回收的是会话/树/helper/插件
    实例/服务 root，不是 DLL 本身。
30. **stateFile 只保留最近 20 份。** `WorkerStatePaths.RetainedStateFiles`；`NewStateFile` 写入前把
    `<workspace>/.veloxdev/worker`（或 `%TEMP%/veloxdev-worker`）里本工具命名的 `*.state.json` /
    `*.node-state.json` 按 `LastWriteTimeUtc` 清到 19 份，新增后正好 20；其它文件不碰，删除失败留给下一次。
    `GetHostDiagnostics` 的 `stateDirectory` 只报路径（不建目录），`stateRetention` 报上限，
    `pluginRootAttached` 区分插件自己的 root 与进程级 facade。
31. **插件信任是宿主的，不是归档的。** `--plugin-allowlist` 是宿主的 SHA-256 清单，`--plugin-signer` 是
    Windows Authenticode 签名者指纹；二者同时配置时都要通过。检查发生在 `PluginLoader` 的每一条装载路径：
    `Load`（含已驻留程序集的路径）、`LoadResolved`（传递依赖）与 `OnResolvingUnmanaged`（原生库），且验证的是
    实际要映射的副本。清单精确到构建，任何重建/传递依赖都要重新登记。`WinVerifyTrust` 校验签名与信任链，
    再比对签名者证书指纹；非 Windows 配置 signer 是启动错误。manifest 只能点名程序集，不能决定信任。
    策略与诊断见 `PluginTrustPolicy`、`AuthenticodeVerifier`、`ArchiveInfo.pluginTrust`、`doctor` 的
    `plugin-trust` 检查。
32. **项目配置默认不可信。** 启动配置按 用户 → 项目 → `--config` → 命令行 合并，标量以高优先级覆盖，列表
    低优先级在前并去重；配置里的路径相对该配置文件，命令行路径相对 cwd。自动发现的项目级启动配置可以改
    archive、workspace、日志/结果上限和工具策略，但在没有
    `--trust-project-config`（或 `VELOXDEV_TRUST_PROJECT_CONFIG=1`）时，`assemblies`、`restore`、
    `restoreSources`、`allowExecution`、`inProcessExecution`、`pluginAllowlist`、`pluginSigners` 会被剥掉；
    忽略项写 stderr、`doctor` 的 `config-trust` 和诊断的 `projectConfig.ignoredKeys`。显式 `--config` 与用户级
    配置视为已信任。worker 不接受配置：父进程传 `--no-config`，并把信任环境变量强制为 0。

## 四、工具面的取舍

暴露：`Query | Mutation | Graph | Layout | Analytics | State`，执行开启时再加 `Execution`，
`--allow-command` / manifest `allowedCommands` 非空时再加 `Command`。
排除（`WorkflowSession.Excluded`）：`LoadWorkflow`、`MarkDirty`、`ResetToolCallLimit`、`Locate*`、
交互 / Plan 工具（无 handler 也不注册）。

`ArchiveTools` 是唯一始终注册的手写 MCP 工具组：报告状态、写回文件、动态补依赖、报告插件/helper 诊断。
`RedirectTools` 只在执行开启时注册（没有 run 就没有可配置的 fallback）；`ExecutionTools` 与
`WorkerHandleTools` 只在**隔离**执行时注册，in-process 模式用工具包自己的 `Execution` 类别；
`WorkerHandleTools` 现在同时提供句柄控制与节点级执行；
`MetricsTools.GetMetrics` 只在 `MetricsEnabled`（`--metrics` 或 HTTP）时注册。以上注册点都经过 `ToolPolicy`；
`--read-only` 会移除 Mutation/Layout/Execution、重定向与归档写/加载/批处理工具。`GetCapabilities.tools` 由
`CreateMcpTools` 加上对上述工具类的反射清单组成，与实际注册共用同一策略。

## 五、执行与重定向

- `RunCompiledWorkflow` / `GetNodeResult` 等由工具包提供，CLI 不包装。
- 重定向是**节点契约**：`IRuntimeContext.Error` 或异常触发，节点实现 `IRedirectable` 时由
  `ResolveRedirectAsync` 返回上游节点；引擎映射到编译 Order、结束本趟、从目标重跑，并保留目标之前的产物；
  上限 50 次；非上游目标忽略并记一行日志。
- Agent 侧目前能做：看 `attempts` / `failures` / 日志；换一个上游节点重新 `RunCompiledWorkflow`；
  修复后用 `ContinueCompiledWorkflow` 从内存检查点续跑。**不能**在运行时指定重定向目标 —— 这是刻意的，
  见 `Src/Cli/VeloxDev.Cli/README.md` 的「Execution and redirects」。
- 隔离节点级执行：`WorkerControlClient.LoadNodeSessionAsync` 把活树写成 snapshot，worker 的 `load` 建一个
  独立 `nodeSession`；`ExecuteNode` 系列在它上面跑，`WithStateFile` 把 post-op 树写成 `stateFile`。
  `start`/`continue` 的 run 句柄与这个 nodeSession 互不影响；两者都随 worker 进程退出。
  `WorkerRunner` 的 post-run 树与 `WithStateFile` 都走 `WorkerStatePaths`：有 `--workspace` 时落在
  `<workspace>/.veloxdev/worker`，父进程 `LoadArchive` 因此不会拒绝自己产出的状态文件。该目录只留最近
  20 份状态文件；采纳完的旧文件由下一次创建时清掉。
- 若将来要宿主级重定向，正确缝是 `RuntimeContext` 上再加一个可选解析器（与 pause gate / observer /
  retry / error sink / compensator 并列），在 run 启动时配置，而不是给每次工具调用加参数。
