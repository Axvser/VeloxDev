# VeloxDev.Extensions.Test — 架构

> 代码：`Src/Test/Unit/Extensions/VeloxDev.Extensions.Test/`（不含 `bin/`、`obj/`、`TestResults/`）。
> 被测：`Src/Extensions/VeloxDev.Extensions.Agent/`（AI 工具面）、`VeloxDev.Extensions.Execution`、`VeloxDev.Extensions.DependencyInjection`、`VeloxDev.Core` 与 `Examples/Workflow/Common/Lib/`。项目不引用任何 GUI 适配器。
> 姊妹模块：`memory/modules/VeloxDev.Core.Test/`。两者都引生成器、都用 MSTest 方法级并行；差异见 §六。

---

## 一、这是什么、不解决什么

**是什么。** 扩展层与 demo 共享层的纯逻辑测试宿主：Agent / MCP / Skills / 子代理 / 管线 / 工作流工具函数 / 序列化 / demo 无头会话。不连真模型、不连真 MCP 服务器（网络只用于构造选项对象，URL 用 `example.com` / `.invalid` / `localhost`）。测试项目的 `Examples/` 目录下 `AgentTranscriptTests.cs` 在这里（本项目引 `Examples/Workflow/Common/Lib/Lib.csproj`；`VeloxDev.Cli.Test` 也引用 `Lib`，但这里守的是 `TreeViewModel` 的面板契约）。

**它守的契约**：结构化模型（`AgentMessageViewModel` / `AgentMessageRole`）与 `TreeViewModel.AgentLog` / `ConversationMarkdown` 的映射。当前面板绑定的是 `TreeViewModel.AgentLog`（`ObservableCollection<string>`，来自 `AgentTranscript.ToPlainTextLines()`），Avalonia 绑 `ConversationMarkdown`（来自 `ToMarkdown()`）；没有面板绑定 `AgentMessageViewModel`，也没有地方按 `AgentMessageRole` 分支。`AgentMessages` 是保留给逐角色宿主的第三条形状，`AgentMessageRole` 加成员不会改变任何现有界面。

**不是**：平台面板渲染、Workflow 的 GUI 缩放、MCP 真握手、模型行为稳定性；这些归 demo / 适配器无头套件 / 端点。

**它守的其余行为**：
- 工作流模型与序列化：生成类型往返、世界坐标 Anchor/Size、LinksMap 嵌套容器、编译图/检查点、归档特性与诊断、目录/全局名解析；`Serialization/Golden/` 有 `tree.json` / `slot-enumerator.json` / `canvas-layout.json` / `compiled-graph.json`，其中 `tree.json` 没有连接，`LinksMap` 读法由 `DemoTreeRoundTripTests` 与 `WorkflowSerializationTests.TreeWithAConnection_RoundTripsItsLinksMap` 守。
- Agent 工具面：`ArrangeLayout` 走 `Tree.Arrange` 与注册的 `IWorkflowLayoutSolver`（`LayoutToolTests`）；工具经公共 `scope.ProvideTools()` → `AIFunction.InvokeAsync` 调用（`WorkflowToolInvoker`；`WorkflowLifecycleFidelityTests` 注释点明不走私有反射）。
- 子代理：派发、预算、能力授予、名册隔离、树面板、离线与门控实时用例。
- MCP：参数切换、host-managed 拒绝、并发、生命周期（`McpParameterSwitchTests`、`McpSelfServiceTests`、`McpScopeConcurrencyTests` 等）。

---

## 二、生成器引用与生成类型

`VeloxDev.Extensions.Test.csproj` 把分析器按配置分轨：Debug 走 `ProjectReference`（`OutputItemType="Analyzer"`、`ReferenceOutputAssembly="false"`），非 Debug 走 `PackageReference VeloxDev.Core.Generator`。项目引用 `VeloxDev.Extensions.Execution`、`VeloxDev.Extensions.Agent`、`VeloxDev.Extensions.DependencyInjection`、`VeloxDev.Core`、`Lib`。

| | Debug | Release |
|---|---|---|
| 生成器来源 | 本地 `VeloxDev.Core.Generator.csproj` | NuGet 包（版本以 csproj 为准） |
| 本模块可用生成器 | ✅ | ✅，用已发布版 |

`VeloxDev.Core.Test` 也引生成器（始终引本地源码并保留程序集引用，供直接驱动生成器诊断；两个测试项目都能声明生成类型。本模块的典型生成类型是 `Agent/Workflow/Functions/WorkflowSerializationTests.cs` 的 `TestEnumNode`（`[WorkflowBuilder.Node<NodeHelper<TestEnumNode>>]`、`[VeloxProperty]`、`OutputSlots.SetSelector(typeof(TestRouteKind))`）；`Agent/Workflow/Functions/` 下还有 `ComponentContextDiscoveryTests`、`MemberShapeProbeNode`、`PayloadHolderNode`、`ReachableEnumHolderNode`、`UnannotatedNode`、`ValidateWorkflowTests`、`SetEnumSlotCollectionTests` 等夹具，`Serialization/ArchiveAttributeTests.cs` 等也声明 `[VeloxProperty]` 字段。

`WorkflowSerializationTests` 覆盖：枚举选择器类型往返（`TreeWithEnumNode_RoundTripsSelectorType`）、视口偏移不被 `Layout.UpdateCommand` 清掉（`TreeWithAViewport_RoundTripsItsViewportOffset`）、`LinksMap` 嵌套容器（`TreeWithAConnection_RoundTripsItsLinksMap`）、缩放后保存的世界坐标 Anchor/Size（`TreeZoomedBeforeSave_NodesVisibleAfterRoundTrip` 与 `TreeZoomedBeforeSave_NodeDefaultViewModel_KeepsAnchorAndSize`）、以及 `SerializeWorkflow` → `LoadWorkflow` 的 Agent 工具往返（`AgentTools_RoundTripTheWholeTree`）。

---

## 三、测试替身与辅助

| 替身 / 辅助 | 在哪 | 顶替 / 作用 |
|---|---|---|
| `ScriptedChatClient` | `Agent/Pipelines/AgentPipelineTests.cs` 的私有类 | 手写 `IChatClient`，重放固定流；断言管线如何处理模型输出 |
| `RecordingChatClient` / `OfflineAgent.RunOnce` | `Agent/Workflow/RecordingChatClient.cs` | 记录型 `IChatClient`：跑一轮真 agent，录下 `ChatOptions.Tools` 与所有系统文本；`RunOnce` 返回它 |
| `SingleThreadContext` | `Agent/Workflow/Functions/ToolThreadAffinityTests.cs`；另有 `Agent/Dashboard/`、`Agent/MCP/`、`Agent/Skills/` 各自一份 | 专用线程 + 真队列，断言线程 id 跨 await 不变 |
| `InstantChatClient` | `Agent/SubAgents/SubAgentDoubles.cs` | 立即答完的 `IChatClient` |
| `GateChatClient` / `ToolCallingChatClient` / `FaultingChatClient` / `UsageChatClient` | `Agent/SubAgents/` 下各自 `.cs` | 阻塞到测试放行（并发/超时/取消） / 第一轮调工具 / 每轮失败 / 汇报 token 用量 |
| `CountingUIContext` | `Agent/SubAgents/CountingUIContext.cs` | 带泵线程的 `SynchronizationContext`，记录回调在哪个线程跑 |
| `SubAgentFixture` | `Agent/SubAgents/SubAgentFixture.cs` | 组装 `WorkflowAgentScope` + `SubAgentScope`；按 `SetSkills` → `SetMcps` → `SetTools` 的顺序装父配置，再挂子代理；`WaitFor` 以 `Thread.Sleep(5)` 轮询（默认 5000 ms） |
| 探针组 | `Agent/SubAgents/SubAgentFixture.cs` 的静态方法 `SurfaceOf` / `FullSurfaceOf` / `SubAgentSurfaceOf` / `SkillSurfaceOf` / `McpSurfaceOf` / `CustomSurfaceOf` / `PromptOf` / `ProviderToolOf` / `SubAgentToolOf`，以及 `Invoke` / `InvokeOn` / `InvokeTool` / `Spawn` / `DescendantSubAgents` | 问「scope 实际提供哪些工具名 / 提示词 / provider 工具」，按具体 provider 类型分叉（`BuildContext()` 是各 provider 的 `internal`，基类没有） |
| `SerializingContext` | `Agent/SubAgents/SubAgentBudgetTests.cs`、`Agent/SubAgents/SubAgentScopedToolTests.cs` 等私有类 | 给子代理后台运行提供串行 `SynchronizationContext` |
| `TestSkillSource` | `Agent/TestSkillSource.cs` | 内嵌技能源，供 `SkillScopeTests` / `SubAgentLiveTests` 等使用 |

`SubAgentFixture` 的构造参数：`client` / `factory` / `ui` / `maxToolCalls` / `maxDepth` / `spawnBudget` / `skills` / `mcp` / `customTools` / `language`。父配置必须早于子代理挂接；窄化在 spawn 时读父当时的配置。

---

## 四、跑起来

| 项 | 值 |
|---|---|
| 命令 | `dotnet test Src/Test/Unit/Extensions/VeloxDev.Extensions.Test/VeloxDev.Extensions.Test.csproj -c Debug` |
| 门控用例 | `Agent/Workflow/AgentWorkflowLiveTests.cs` 与 `Agent/SubAgents/SubAgentLiveTests.cs`；`Agent/LiveModelGate.cs` 决定 |
| 真模型开关 | `VELOXDEV_LIVE` 非空且非 `0` 才启用；凭据仍取 `API_KEY_DEEPSEEK`；不设开关时用例 `Assert.Inconclusive(LiveModelGate.Skipped)` |
| 跑真模型用例 | `VELOXDEV_LIVE=1 dotnet test … --filter "FullyQualifiedName~LiveTests"` |
| 默认套件 | 离线、确定、免费；`Src/Test/README.md` 记录这类不在默认套件里的验证 |
| 覆盖率 | `DevTools/core_coverage.ps1` 的 `Get-LineHits` 跳过 `obj/` 与 `*.g.cs`；脚本把 `VeloxDev.Extensions.Agent` 与 `VeloxDev.Extensions.Execution` 的命中合并进 Extensions 读数 |

**实时用例内容**：`AgentWorkflowLiveTests.ARealModel_ExtendsTheMergeNodesPorts` 验证模型从请求走到 `SetEnumSlotCollection` 并重塑端口；`SubAgentLiveTests` 覆盖模型是否会派发子代理、子代理执行并回传、能力窄化参数、任务标题与 token 计量。实时用例只在 `LiveModelGate.ClientOrNull()` 非 null 时运行。

**无 key 的机器**：`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs` 的 `Install` 在 `API_KEY_DEEPSEEK` 缺失时直接返回，`Agent` / `Session` 保持 `null`；构造 `TreeViewModel` + `AgentHelper` 的测试照常跑。`SubAgentLiveTests` 等仍由 `VELOXDEV_LIVE` 门控。

**并行**：`MSTestSettings.cs` 是 `[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]`。标记 `[DoNotParallelize]` 的当前有 `Agent/AgentTelemetryExtensionsTests.cs`、`Agent/Workflow/Functions/InspectionPagingTests.cs`、测试项目的 `Examples/` 目录下 `FullDemoDependencyInjectionTests.cs`、`Serialization/CompiledGraphModeSerializationTests.cs`。`AgentTelemetryExtensionsTests` 的类是进程级静态事件槽；`FullDemoDependencyInjectionTests` 影响 `WorkflowScopeDiagnostics`；`CompiledGraphModeSerializationTests` 与 `InspectionPagingTests` 也各自声明为不可并行。

---

## 五、当前实现里的并发与边界

### 子代理树：`SubAgentTreeViewModel`

`SubAgentTreeViewModel.Rebuild`、`QueueRebuild`、`Drain`、`Dispose` 共用 `_rebuildGate`；`QueueRebuild` 在同一把锁下检查并置位 `_rebuildQueued`；`_ui` 为 null 或就是当前 `SynchronizationContext` 时直接 `Drain`，其余情况 `Post` 到 UI；`Fill` 产出新的 `ObservableCollection` 交给调用方，不原地修改已交给模板的集合。没有 UI 上下文时，父同时派发多个孩子仍串行化。回归用例 `SubAgentTreeViewModelTests.AStoppedChild_IsNotCountedAsAFailedOne`。

### `AIContextTreeRegistry.PathFor`

`PathFor` 先在 `_lock` 内取 `_fragments` 快照与 `_fragmentVersion`，在**锁外**调 `BuildTypeIndex`（读分片的 `TypeNames` 会触发目标程序集模块初始化器，初始化器里的 `RegisterFragment` / `RegisterAccessor` 要拿同一把 `_lock`；持锁构建会形成 ABBA），随后在 `_lock` 内按 `_fragmentVersion` 校验并发布；版本变化就重来。`AIContextTreePathForTests` / `AIContextTreeLockingTests` 以 `[DoNotParallelize]` 独占这次索引重建。

### 编译运行控制：`RuntimeContext` 与 `WorkflowAgentToolkit`

- `RuntimeContext` 的日志由 `_logsGate` 保护：`AppendLog` 追加并裁剪 `MaxRetainedLogs`，`SnapshotLogs()` 返回副本，`WorkflowAgentToolkit` 的 `LogTail` 读副本；`CompiledRunControlTests.WaitForEndAsync` 只在 `status == "ok"` 且 `isRunning == false` 时返回；非 ok 继续轮询，超时带上最后一份 ok 快照。`RuntimeContextLogConcurrencyTests` 在 Core.Test 守日志并发。
- `WorkflowAgentToolkit.NewSession` 如果宿主配了 `ManualExecutionGate`，把它接到 `run.Gate` 上；宿主配了别的（如 `DelegateExecutionGate`）时 `RunsOnOurGate`（`ReferenceEquals(run.Context?.ExecutionGate, run.Gate)`）为假，`PauseCompiledRun` / `ResumeCompiledRun` 返回 `GateNotOurs` 错误，不静默报告已暂停。

---

## 六、组织与覆盖

命名空间 = `VeloxDev.Extensions.Test.<目录路径>`（`Agent/Workflow/Functions/` → `VeloxDev.Extensions.Test.Agent.Workflow.Functions`）；类名 `<被测类型>Tests`。

| 目录 | 内容 |
|---|---|
| `Agent/` | `Workflow/`（测试与 `Functions/`）、`SubAgents/`、`MCP/`、`Skills/`、`Safety/`、`Tools/`、`Media/`、`Pipelines/`、`Dashboard/` 与直接放在 `Agent/` 下的配置/探针/服务注入测试 |
| `Examples/` | `AgentTranscriptTests.cs`（面板契约）、`DemoGraphTests.cs`、`DemoAgentToolTests.cs`、`DemoScriptTests.cs`、`DsmlToolCallRepairTests.cs`、`FullDemoDependencyInjectionTests.cs`、`PythonHelperUiDispatchTests.cs`、`WorkflowForkDemoTests.cs`、`CoalescedRefreshTests.cs`、`CompiledStructurePanelTests.cs`、`StubPythonHelper.cs` |
| `Serialization/` | 归档序列化全族：`ComponentModelEx`、往返/闭包/枚举名/泛型名/数字与文本拼写、`[Archive]` 诊断、`JsonIgnore` 兼容、注册表并发、`CompiledGraph`/`ExecutionCheckpoint`/demo 树往返；`Golden/` 下四份冻结文档 |
| 根 | `MSTestSettings.cs`、`HeadlessDemo.cs` |

**与 `VeloxDev.Core.Test` 的结构性差异：**

| | `VeloxDev.Core.Test` | `VeloxDev.Extensions.Test` |
|---|---|---|
| `GlobalUsings.cs` | 有（`VeloxDev.Threading` / `VeloxDev.TimeLine`） | 无；每个文件自己写全 using（csproj 只 `<Using Include="Microsoft.VisualStudio.TestTools.UnitTesting" />`） |
| 共享替身 | `TestHosts.cs` 等 | `Agent/Workflow/RecordingChatClient.cs`、`Agent/SubAgents/SubAgentFixture.cs`、`Agent/SubAgents/SubAgentDoubles.cs`；其余多为每类私有辅助 |
| 生成器引用 | 始终引本地生成器源码（保留程序集引用，供生成器诊断测试直接驱动） | Debug 本地 `ProjectReference` / Release `PackageReference` 双轨 |
| `[DoNotParallelize]` | 多处（Timing、MVVM、TimeLine、AI 锁、Serialization 等） | 4 处（§四） |

`Src/Test/TestPaths.cs` 的 `TestPaths.Temp` 是 `AppContext.BaseDirectory/test-temp`；多点测试通过 `TestPaths.Temp` / `CreateDirectory` 取临时目录。`Agent/Skills/SkillScopeTests.cs` 的 `NewTempRoot` 在 `TestPaths.Temp/veloxdev-skill-tests/<guid>` 建目录且没有 `[TestCleanup]` 删除。

**未直接覆盖的产物**：`Agent/Dashboard/` 的 `AgentMemberViewModel` 是抽象基类，`SkillMemberViewModel` / `ToolMemberViewModel` / `McpToolMemberViewModel` / `McpServerMemberViewModel` 由 `AgentDashboardViewModelTests` 经面板集合覆盖，`McpServerMemberViewModel` 还由 `Agent/Dashboard/DispatchFailureTests.cs` 直接构造。`Agent/Pipelines/Events/AgentEvent.cs` 在 `Agent/Media/AgentMessageTests.cs` 与 `Agent/ProbeStage.cs` 被使用。`ToolCallLedger` 没有独立测试类，其行为由 `SubAgentBudgetTests` 从 `SubAgentScope` 侧断言。`PipelineDispatch`、`AgentEx`、`SkillFrontmatter`、`ChildBriefing`、`SubAgentEntry` 当前在测试代码中按类型名零引用。

---

## 七、入口

| 我想改 | 打开 |
|---|---|
| 并行度 | `MSTestSettings.cs` 的 `Parallelize` |
| 模型替身（分段流） | `Agent/Pipelines/AgentPipelineTests.cs` 的 `ScriptedChatClient` |
| 模型替身（录工具与提示词） | `Agent/Workflow/RecordingChatClient.cs` 的 `RecordingChatClient` / `OfflineAgent.RunOnce` |
| 子代理离线替身 | `Agent/SubAgents/SubAgentDoubles.cs`、`GateChatClient.cs`、`ToolCallingChatClient.cs`、`FaultingChatClient.cs`、`UsageChatClient.cs`、`CountingUIContext.cs` |
| 父子 scope 现场 | `Agent/SubAgents/SubAgentFixture.cs` 的 `SubAgentFixture`（含 `DescendantSubAgents`、`RowOf`、`Spawn`、`Invoke`） |
| 能力面 / 提示词探针 | `Agent/SubAgents/SubAgentFixture.cs` 的 `SurfaceOf` / `FullSurfaceOf` / `SkillSurfaceOf` / `McpSurfaceOf` / `CustomSurfaceOf` / `PromptOf` / `ProviderToolOf` / `SubAgentToolOf` |
| 同步上下文替身 | `Agent/Workflow/Functions/ToolThreadAffinityTests.cs` 的 `SingleThreadContext`；`Agent/SubAgents/CountingUIContext.cs`；各测试文件内的私有 `SerializingContext` |
| 生成器类型声明 | 先看 `VeloxDev.Extensions.Test.csproj` 的生成器引用，再抄 `Agent/Workflow/Functions/WorkflowSerializationTests.cs` 的 `TestEnumNode` / `TestRouteKind` |
| 等后台线程 / 子代理 | `WorkflowLifecycleFidelityTests.cs` 的 `WaitUntilAsync`（`timeoutMs = 3000`）；`SubAgentFixture.WaitFor`（默认 5000 ms）；`GateChatClient.WaitForCalls`（默认 5000 ms） |
| `AgentTranscript` 渲染形状 | `Agent/Pipelines/AgentTranscriptTests.cs`（库形状）与 测试项目的 `Examples/` 目录下 `AgentTranscriptTests.cs`（经 `TreeViewModel` 转发到面板字符串） |
| 发现/上下文工具的测试夹具 | `Agent/Workflow/Functions/DiscoveryCoverageTests.cs`、`ComponentContextDiscoveryTests.cs` |
| demo 面板与无头会话 | `HeadlessDemo.cs`、测试项目的 `Examples/` 目录下 `AgentTranscriptTests.cs`、测试项目的 `Examples/` 目录下 `DemoGraphTests.cs`、测试项目的 `Examples/` 目录下 `FullDemoDependencyInjectionTests.cs` |

**同名类 `AgentTranscriptTests` 出现两次**（`Agent/Pipelines/` 与 `Examples/`，命名空间不同）；前者守库输出形状，后者守经 `TreeViewModel` 转发的面板字符串。
