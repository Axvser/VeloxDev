# VeloxDev.Cli — 扩展

> 代码：`Src/Cli/VeloxDev.Cli/`。这份回答「要加一个 X，动哪几处」。

## 一、加一个图工具

**不要**在 CLI 里写新的工具实现。图工具的唯一来源是 `WorkflowAgentToolkit`：

1. 在 `Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/Functions/WorkflowAgentToolkit.cs` 加方法并配
   `[Description]`；
2. 在 `CreateAllTools` 里用 `T(...)` 注册，选对类别（`Query` / `Mutation` / `Execution` / …）；
3. 如果它属于只读语义，把名字并入 `BuildQueryToolNames` 的集合（决定读预算；标脏已无条件，与这条无关）；
4. CLI 侧：`WorkflowSession.BaseCategories` 已覆盖六类，执行类由开关控制，`Command` 类由
   `--allow-command` / manifest `allowedCommands` 打开；只有新类别才需要改那里。
   如果这是 CLI 不该暴露的工具（需要 UI、需要换树、需要预算出口），把名字加进 `WorkflowSession.Excluded`。

CLI 的 MCP 工具面把 toolkit 的 `TrackedAIFunction`（Extension internal）再包一层 `SessionBoundAIFunction`（CLI internal，见 §五）交给 `McpServerTool.Create(AIFunction, options)`；测试/扩展里只能以公开基类 `AIFunction` 持有它，不能引用内部类型。

## 二、加一个归档级工具

在 `ArchiveTools` 加一个方法：

```csharp
[McpServerTool(Name = "Something", ReadOnly = true)]
[Description("...")]
public string Something([Description("...")] string arg) => ...;
```

`McpHost` 用 `.WithTools(new ArchiveTools(host))` 注册它，不需要改别处。返回值是字符串；JSON 用
`System.Text.Json` 自己拼，和工具的 `{"status":"ok"|"error"}` 约定保持一致。

## 三、加一个清单字段

1. `WorkflowArchive.ReadManifest` 读取并校验；路径类字段必须走 `ResolveInside`；
2. 把值带进 `WorkflowArchive` 的属性，`WorkflowSession.Create` 决定怎么用；
3. 测试放 `WorkflowArchiveTests`，至少覆盖「合法值」「越界路径」「类型错误」。
4. 清单是**归档自带的**输入：不要让它把一个字段变成任意路径/任意代码的入口。

现有字段：`assemblies`（相对路径、锁在清单目录内）、`allowExecution`、`rootType`（具体树类型）。
文档不总带根 `$type`，不给 `rootType` 就会退化成 `TreeDefaultViewModel`。
`WorkflowSession.ResolveRootType` 的查找顺序是注册表 → `Type.GetType` → 已加载程序集；`--root-type`
覆盖清单值。

## 四、加一个 CLI 选项

1. `CliOptions` 的属性 + `switch` 分支 + `Usage` 文本；
2. 谁消费它：会话（`WorkflowSession` / `WorkflowSessionHost`）、工具面（`ToolPolicy` / `ToolRegistrar`）、
   传输（`McpHost`）、预检（`DoctorCommand`）或一次性执行（`RunOnceAsync`）；
3. `CliOptionsTests` 加一条解析与一条拒绝用例；改变运行行为的再加一条行为探针（stdio 集成或单测）；
4. 默认值必须向后兼容。更严格的行为放进显式开关（参照 `--strict-security`），不要翻转现有默认值。

## 五、执行隔离与重定向

**默认隔离面**由 `ExecutionTools`（阻塞/后台运行）与 `WorkerHandleTools`（句柄、暂停、状态、节点级执行）组成，
后者代理到 `WorkerControlClient` 的长驻 worker。`--in-process-execution` 才让
`WorkflowSession.CreateMcpTools(host)` 把工具包的 `Execution` 类别加回工具面
（句柄、暂停/续跑、`ExecuteNode`）。**不要在隔离模式下也注册工具包的 Execution 类别** —— 两边同名同 schema，
MCP 客户端会看到重复工具；`WorkflowSession` 的 `InProcessExecution` 就是这条分叉。

**换档（LoadArchive）与会话代理**：

- 原生工具一律是 `SessionBoundAIFunction`：schema 来自启动会话，调用经 `WorkflowSessionHost.InvokeToolAsync`
  落到当前会话。**不要让任何工具方法捕获 `WorkflowSession` 字段**；归档/重定向/执行工具都拿
  `WorkflowSessionHost`，每次调用 `Acquire()` 后从 lease 取会话。
- `LoadArchive` 走 `WorkflowSessionHost.ReloadAsync`：先建新会话（失败则旧会话原样保留），再在锁内换引用；
  旧会话等最后一个 lease 释放后销毁。in-process 模式直接拒绝。
- 工具列表在启动时定死：执行/重定向工具是否注册、工具的 schema 都来自启动会话。换档不会改变这些全局开关；
  新归档的 `allowExecution` 不会额外打开执行。要改全局模式就重启。
- `GetCompiledRunStatus` 的 `maxDataChars` / `dataOffset` 由 `WorkerHandleTools` → `WorkerControlClient`
  → `WorkerControlServer` 原样传给 worker 的 Agent 工具；worker 只返回当前块和 `nextOffset`，父进程不做二次截断。
- 插件的 `LoadArchive` 共用同一个 `PluginLoader` 和日志 writer；不要为每个会话新建（否则日志会被旧 writer
  锁住、依赖重复加载）。

**加一个隔离执行操作**：

1. `WorkerRunner` 加方法（构造命令行、快照、插件路径、重定向、检查点都在 `BuildStartInfo`）；
2. `ExecutionTools` 加 `[McpServerTool]`，参数与工具包里同名工具保持一致；
3. `Program` 的 `run` 子命令必须支持对应的选择参数（例如 `--node-result`）—— worker 就是同一个可执行文件，
   父进程能做的必须先能被 `run` 做；
4. 测试走 `McpProtocolTests` 的 stdio 路径，而不是直接调 `WorkerRunner`。

**worker 的硬约束**：

- 快照必须来自 `Scope.Tree.Serialize()`（**当前内存图**，不是磁盘归档；编辑可能还没保存）。它按接口静态类型
  序列化，会写根 `$type`，所以子进程不需要 `--root-type`；自定义类型仍要靠 `--assembly` 载入。
- 依赖从 `Plugins.LoadedPaths` 全量传给子进程；漏一个，子进程会在反序列化前报缺 reader。
- 命令行用 `ProcessStartInfo.ArgumentList`，不要拼字符串；路径里的空格、引号、种子载荷都不该被 shell 解析。
- 子进程的 `WorkingDirectory` 是 CLI 自己的输出目录（`typeof(WorkerRunner).Assembly.Location` 所在处），
  否则它的 `deps.json` / 运行时依赖可能解析到别处。
- 超时用 `timeoutMs + session.WorkerKillGraceMs`（默认 5000，`--worker-kill-grace-ms` 可调）的父级上限兜底，
  到点 `Kill(entireProcessTree: true)`；MCP 的取消 token 同样 kill。**杀掉不是错误**：返回
  `status:ok, runStatus:Stopped, outcome:Cancelled`（带 `cancelled`/`timedOut`），与引擎自己的取消结果同形。
- 堆上限由 `WorkerEnvironment.Apply` 写 `DOTNET_GCHeapHardLimit`（十六进制字节）；`WorkerRunner` 与
  `WorkerControlClient` 两个起进程的地方都要调用，漏一处就有一条 worker 路径不受限。
- `--max-concurrent-runs` 由宿主的 `SemaphoreSlim` 实现；阻塞工具在起 worker 前等槽，`finally` 释放。
  后台任务由 `WorkerJobRegistry` 管：**Start 时拿 lease**（快照语义），任务里等槽，结束后释放槽/lease。
  不要把信号量放到静态字段，否则测试/多宿主会互相压制。
- 后台任务的状态用 per-job 锁；`Cancel` 只触发 CTS，由任务自己落到 `Cancelled`。`ClearFinished` 只清终态；
  服务 Dispose 会取消并等待所有任务。
- 子进程的 stdin 必须重定向并关闭，否则它会继承 MCP 的协议流；stdout/stderr 也重定向。
- 临时快照放 `%TEMP%/veloxdev-worker`，执行完删除；**post-run 树**（`--output-tree`）保留，结果里叫
  `stateFile`，由客户端用 `LoadArchive` 显式采纳。不要自动采纳 —— 会覆盖运行期间的编辑。
- **`--output-tree` 写失败是命令失败**：结果保留 run 字段并加 `stateFileError`，stderr 说明原因，
  进程 exit 1。不要退回「只警告、exit 0」—— CI 无法只凭退出码发现 artifact 缺失。
- **两种 timeout 语义不要混。** `run --timeout-ms` 走 toolkit 的 `RunCompiledRoleAsync`，它把自身超时返回
  `status:error`（不是 `ok + Cancelled`，见该方法的注释）；只有 MCP 隔离层在**杀掉不响应取消的 worker** 时才
  合成 `status:ok, outcome:Cancelled, timedOut:true`。`AHangingWorker_IsKilled...` 测后者，
  `ARunWithATimeout_ReportsTheToolkitsTimeoutError` 测前者。
- 节点代码写 stdout 会污染 worker 的 JSON 结果；in-process 模式则污染协议流。

**重定向**：`RedirectPolicy` 是会话级对象，`WorkflowSession.Create` 把它装进
`WithSessionConfiguration(ctx => ctx.HostRedirect = redirect.Resolve)`。引擎只在节点**没有** `IRedirectable`
时问它；节点契约优先。`Set` 时按当前树校验索引，引擎再按每次失败校验上游关系。不要让 `RunCompiledWorkflow`
多一个 `redirectTo` 参数 —— 那会把一个会话配置变成每次调用的魔法值，也不会传给 worker（worker 通过
`--redirect-on-error` 拿同一个会话设置）。

## 六、上下文资源、工作区与打包

- **resources / prompts**：`SessionResources`（`[McpServerResourceType]` + `[McpServerResource(UriTemplate=..., Name=..., MimeType=...)]`）
  与 `SessionPrompts`（`[McpServerPromptType]` + `[McpServerPrompt(Name=...)]`）由 `McpHost` 用
  `.WithResources(instance)` / `.WithPrompts(instance)` 注册。方法体必须 `host.Acquire()` 取当前会话，**不能**
  捕获 `WorkflowSession` 字段；换档后读到旧归档。prompt 返回 `string` 即可，SDK 会包成 prompt message。
- **工作区**：`WorkspaceRule.Normalize` 要求目录已存在并去掉尾分隔符；`Ensure` 把工作区与目标路径逐分量解析
  symlink/junction（`ResolveLinkTarget(returnFinalTarget:true)`），再用平台相关大小写比较 `工作区 + 分隔符` 前缀；
  尚不存在的分量按字符串拼接。在创建目录/日志 writer **之前**校验，避免先在沙箱外留下文件再抛。
  `WorkflowSession` 的启动/换档/保存/加载程序集/检查点/日志/审计文件/`--output-tree` 都有检查。
  `WorkerControlClient` 会把 `--workspace` 传给长驻 worker；`CliOptions.CreateWorker` 置 `HostTransientArchive`，
  worker 的 `%TEMP%` 快照因此跳过 archive 检查。可采纳的 `stateFile` 由 `WorkerStatePaths` 写到
  `<workspace>/.veloxdev/worker`，`LoadArchive(stateFile)` 仍受工作区约束且能通过。
- **打包**：`PackAsTool` + `ToolCommandName=veloxdev`；`dotnet pack -c Release -p:VeloxDevLocalCore=true` 会把
  ProjectReference 的 Core/Extension/MCP 依赖一起放进 `tools/net8.0/any/`。不要把它改成
  PackageReference：Release 会拉 NuGet 上尚未包含新 API 的 Core。CLI 还引用
  `VeloxDev.Cli.Protocol`（契约）与 `VeloxDev.Extensions.DependencyInjection`（root 构建）；`VeloxDevLocalCore`
  为 false 时 DI 走 14.0.0 包，Protocol 走本地项目引用。发布顺序要把 Protocol 放在 CLI 之前。包图标由
  csproj 的 `PackageIcon=veloxdev-logo.png` 与 `None Include="..\..\..\Assets\veloxdev-logo.png"` 两条共同提供，
  缺任一条 `dotnet pack` 都不会报错，但 nuspec 里没有图标。

## 七、坑（带依据）

- **模块初始化器不会自动跑。** `VeloxJsonRegistry` 只查注册表，`TypeOf` 没有反射兜底
  （`Serialization/VeloxJsonRegistry.cs` 的 `TypeOf`）。`PluginLoader.Load` 必须调
  `RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle)`，否则自定义类型会在反序列化时
  报「no registered JSON reader」。
- **加载 dll 就是执行代码。** 模块初始化器在 `Load` 里就跑完了；「执行开关」只控制 agent 能不能调
  `RunCompiledWorkflow`，不是加载边界。文档与清单必须这样写。
- **不要从另一个项目的输出目录启动 net8 的 CLI。** 测试工程是 net10，输出目录会把共享依赖压平成 net10
  变体；在那里 `dotnet VeloxDev.Cli.dll` 会报 `System.Runtime, Version=10.0.0.0` 加载失败。集成测试从
  CLI 自己的 `bin/<Config>/net8.0` 启动（`McpProtocolTests` 的路径计算）。
- **`PluginLoader` 的路径去重要按文件系统语义。** `_loaded` / `_directories` 走 `PathComparer`（Windows 忽略大小写、
  Unix 区分）；用 `OrdinalIgnoreCase` 在 Linux 上会把仅大小写不同的两个目录当成同一个，漏掉第二个目录里的依赖。
  程序集简单名的比较仍可保持忽略大小写，那是 CLR 自己的规则。
- **CLI 测试不需要模型 key。** demo `TreeViewModel` 构造时安装的 `AgentHelper` 在缺 `API_KEY_DEEPSEEK`
  时跳过 agent 初始化，测试宿主保持存活。
- **工具包会无条件附带 `ResetToolCallLimit` 与自定义工具。** `CreateTools(category)` 不是纯类别过滤；
  CLI 必须按名字排除预算出口，否则会给出一个永远用不上的工具。
- **Hosting 的 console logger 默认写 stdout。** stdio MCP 下必须
  `ClearProviders()` 并 `LogToStandardErrorThreshold = Trace`；否则日志会污染协议流。
- **换树会让状态跟踪器指向旧图。** `WorkflowStateTracker` 在构造时捕获树；所以 `LoadWorkflow` 不在
  MCP 面里，一个进程只服务一个归档。
- **`run` 与 `mcp` 共用 `RunCompiledWorkflow`。** 新增执行入口时不要绕过工具包——否则预算、权限、
  `AgentToolCallCompleted` 事件与重定向语义会在两条路径上分叉。
- **`--read-only` 不能区分 Layout 里的预览与套用。** 工具包把 `ArrangeLayout` 与 `GetLayoutInfo` /
  `PreviewLayout` 同放 `Layout` 类别，而 `TrackedAIFunction` 的 `AgentActionCategory` 是 Extension internal；
  CLI 只能整类排除。要放行预览，需要 Extension 暴露类别或拆分类别。
- **`/health` 与 `/ready` 不鉴权是刻意的。** 它们只回答存活/就绪；绑定非 loopback 时由 TLS/代理保护，
  `--strict-security` 拒绝这种组合。不要把 token 校验套到这两个探针上；容器编排需要它们探活。
- **保存锁只能由持锁者删除。** 超时等待者若在 finally 里删 `<archive>.lock`，会删掉另一个进程正持有的锁；
  `ArchiveTools.SaveArchive` 的 finally 以 `archiveLock is not null` 为条件。
- **`RecordedMcpServerTool` 只包不自记的工具。** 原生工具经 `InvokeToolAsync`、归档工具在方法体里已记录；
  再包一层会双计。新增不自记的工具类时才需要 `Record()`。
- **`CliLog` 不接收 token。** 命令行 token 的警告只描述来源；`HttpTokenSource` 是唯一允许上报的字段。

## 八、节点库插件

`VeloxDev.Cli.Protocol` 是独立契约包，不引用 Core 或 CLI。节点库实现 `ICliPlugin`，CLI 侧
`CliPluginHost` 在显式加载的程序集里扫描具体实现。

**官方做法：**

1. 节点库引用 `VeloxDev.Cli.Protocol`（连同它本来就需要的 `VeloxDev.Core`）；
2. 写一个公共无参构造的 `ICliPlugin` 实现；`Configure` 用 `ICliServiceRegistry.Add(scope, type, instance)` 注册
   `IHelperLocator` 或运行/编译服务；
3. 把该程序集放进 manifest `assemblies` 或 `--assembly`；
4. `WorkflowSession.Create` 在反序列化前建 root、attach、`Initialize`；`WorkflowSession.DisposeAsync` 释放插件并
   在自己仍是当前 root 时 detach。

**错的捷径：**

| 看起来可以 | 为什么错 |
| --- | --- |
| 在节点库构造函数或模块初始化器里 `WorkflowServices.Attach` | 覆盖其他插件的 root；CLI 无法管理生命周期 |
| 把 `IHelperLocator` 用工厂注册 | CLI 需要在配置期拿到实例来做合成；只接受实例 |
| 两个插件注册同一个非 locator 服务 | `CliServiceRegistry.Claim` 直接报错；静默覆盖会让行为随机 |
| 让 `LoadAssemblies` 动态补服务 | root 已建好；`ReportLateAssemblies` 只报「重启」 |
| 期望节点级 worker 操作改活树 | `WorkerControlServer` 用独立 `nodeSession`，结果只有 `stateFile` |

`GetHostDiagnostics` 的 `nodes[].helper` 是判断插件是否生效的观测面：仍是 `ContainerNodeHelper` 就说明
locator 没找到。

## 九、热重载与 state 文件

- **换档关旧树。** `WorkflowSession.DisposeAsync` 在 scope 之后关 `Scope.Tree`；不关树，helper 的 root 订阅与
  tick 注册会留在进程里。`WorkflowSessionHost._retired` 是列表：租约未释放时连续换档会累积多个旧会话，
  最后一笔租约释放时逐个销毁。默认 ALC 不卸载程序集字节；测试覆盖的是会话/树/helper/插件实例/provider/root。
- **stateFile 保留 20 份。** `WorkerStatePaths.NewStateFile` 写入前把本目录中 `*.state.json` /
  `*.node-state.json` 清到 19 份；其它文件不碰，删除失败留给下一次。`GetHostDiagnostics` 的 `stateDirectory`
  只报路径、不建目录。
- **换档与 worker。** `LoadArchive` 仍先退役 worker 再换会话；节点级执行使用独立 `nodeSession`；stateFile 在
  `<workspace>/.veloxdev/worker` 下，`LoadArchive(stateFile)` 不会被沙箱拒绝。

## 十、插件信任

- **策略是宿主输入。** `--plugin-allowlist` 是 SHA-256 文本清单（`sha256sum` / `Get-FileHash` 输出可直接用，
  `#` 注释），`--plugin-signer` 是 Windows Authenticode 签名者指纹；同时配置则 AND。都不要从 manifest 读取。
- **检查覆盖全部装载路径。** `PluginLoader` 在 `Load`（含已驻留路径）、`LoadResolved`（传递依赖）与
  `OnResolvingUnmanaged`（原生库）上调用 `PluginTrustPolicy.Enforce`；验证的是实际映射的副本。allowlist 精确到
  构建，任何重建或新增传递依赖都要重新登记。
- **签名校验是 Windows 的信任链**：`WinVerifyTrust` + 签名者证书指纹；非 Windows 配置 signer 直接启动失败，
  应改用 allowlist。清单文件路径受 `--workspace` 约束；`doctor` 的 `plugin-trust` 检查只解析清单、不执行插件。
- **worker 传播**：`WorkerRunner` 与 `WorkerControlClient` 把 allowlist/signers 传给子进程，`WorkerControlServer`
  在 `CliOptions.CreateWorker` 建出的会话里复用同一策略；漏传会把隔离执行变成绕过信任。
- **诊断**：`ArchiveInfo.pluginTrust` / `GetCapabilities.pluginTrust` / `GetHostDiagnostics.pluginTrust` 报
  `mode`、`allowlist`、`signerCount`、`enforced`。

## 十一、启动配置

- **发现顺序**：用户级启动配置 → 从 cwd 向上最近的项目级启动配置（同目录的裸文件优先于 `.veloxdev`
  子目录）→ `--config <path>` → 命令行。`--no-config` 全部关闭；worker 由父进程带 `--no-config`，且
  `VELOXDEV_WORKER=1` 时加载器直接返回空配置。
- **路径**：配置里的 archive/manifest/assembly/workspace/pluginAllowlist/日志/检查点等相对该配置文件目录；
  命令行路径相对 cwd。列表低优先级在前、去重；标量高优先级覆盖；只有命令行显式出现的键才阻止配置覆盖。
- **项目信任门**：自动发现的项目配置默认只应用非代码键。没有 `--trust-project-config` 或
  `VELOXDEV_TRUST_PROJECT_CONFIG=1` 时，剥掉 `assemblies`、`restore`、`restoreSources`、`allowExecution`、
  `inProcessExecution`、`pluginAllowlist`、`pluginSigners`；忽略项写 stderr、`doctor` 的 `config-trust` 和
  `ArchiveInfo`/`GetCapabilities`/`GetHostDiagnostics` 的 `projectConfig.ignoredKeys`。显式 `--config` 与
  用户级配置视为已信任。
- **JSON 语法**：允许 `//`、`/* */` 注释和尾逗号，忽略 `$schema`，未知键按文件名 + 键名报错。配置只读一次，
  改动要重启；模式不支持的键从配置忽略、从命令行仍严格拒绝。
- **秘密**：`httpToken` / `httpCertPassword` 可以写进配置，但优先用 `httpTokenFile` 和文件权限；README 已写明。
