# VeloxDev.Extensions.Test — 扩展

> 面向两件事：往这个项目里加一条测试，以及加完后同步修改的落点。架构见 [architecture.md](architecture.md)。

---

## 一、新增一条测试放哪

按目录镜像 `Src/Extensions/VeloxDev.Extensions.Agent/`，**不要新建顶层目录**：

| 被测的东西在 | 测试写到 | 命名空间 |
|---|---|---|
| `Src/Extensions/VeloxDev.Extensions.Agent/Agent/Skills/` 下的 `Xxx` | `Agent/Skills/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.Skills` |
| `…/Agent/SubAgents/Xxx` | `Agent/SubAgents/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.SubAgents` |
| `…/Agent/MCP/Xxx` | `Agent/MCP/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.MCP` |
| `…/Agent/Workflow/Functions/Xxx` | `Agent/Workflow/Functions/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.Workflow.Functions` |
| `…/Agent/Pipelines/Xxx` | `Agent/Pipelines/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.Pipelines` |
| `…/Agent/Dashboard/Xxx` | `Agent/Dashboard/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.Dashboard` |
| 只有 demo 面板消费的契约（来自 `Lib`） | `Examples/` 下 `AgentTranscriptTests.cs` | `VeloxDev.Extensions.Test.Examples` |

**命名与 using：**

- 文件名与类名 `<被测类型>Tests`；`[TestClass]` + `[TestMethod]`；参数化用 `[DataRow]`。
- 必须自己写全 using：本项目没有 `GlobalUsings.cs`（姊妹模块有）。`Microsoft.VisualStudio.TestTools.UnitTesting` 由 csproj 的 `<Using Include="Microsoft.VisualStudio.TestTools.UnitTesting" />` 注入。
- 私有桩写成文件内 `private sealed class`，名字带语义（`ScriptedChatClient`、`SingleThreadContext`）。共享替身文件集中在 `Agent/Workflow/RecordingChatClient.cs`（`RecordingChatClient` + `OfflineAgent.RunOnce`）、`Agent/SubAgents/SubAgentFixture.cs`（`SubAgentFixture` + 探针组）、`Agent/SubAgents/SubAgentDoubles.cs`（`InstantChatClient`）；其余子代理替身各自一文件（`GateChatClient.cs`、`ToolCallingChatClient.cs`、`FaultingChatClient.cs`、`UsageChatClient.cs`、`CountingUIContext.cs`）。新增第二个消费者前留在文件内，出现第二处再上提为 `internal`。

**临时目录**：用 `TestPaths.Temp` 或 `TestPaths.CreateDirectory`（`Src/Test/TestPaths.cs`，根为 `AppContext.BaseDirectory/test-temp`），并在 `[TestCleanup]` 删除。现状例外：`Agent/Skills/SkillScopeTests.cs` 的 `NewTempRoot` 在 `TestPaths.Temp/veloxdev-skill-tests/<guid>` 建目录且无清理；新测试不要照抄这一点。

**不要为「共享 fixture」注册：**

| 你想做的事 | 做法 |
|---|---|
| 所有测试拿一个脚本化模型 | 不注册；私有 `ScriptedChatClient` 在 `AgentPipelineTests.cs`，需要共享时放文件内 `internal` |
| 所有测试跑在一个同步上下文 | 不注册；`SingleThreadContext` 是 `IDisposable`，`using` 包住；需要的测试各自建 `SerializingContext` |
| 临时目录集中管理 | 用 `TestPaths`，每个测试自己清理 |

---

## 二、官方做法 vs 看着能编译、但错的捷径

| 错的捷径 | 为什么错 | 官方做法 |
|---|---|---|
| 起 `HttpClient` / 真连 MCP 端点 | 本模块除门控实时模型外不发真实网络请求；URL 只用 `example.com` / `.invalid` / `localhost` 构造选项（`.invalid` 是 RFC 保留不解析域） | 断言选项被正确构造，或手写替身（`FakeConnector` 等） |
| 真接模型判断管线对 | 把「管线对不对」与「模型的脾气」耦死，测试变非确定 | `ScriptedChatClient`（`AgentPipelineTests.cs`）重放固定流，或 `RecordingChatClient` 录输入。例外是 `SubAgentLiveTests.cs` 与 `AgentWorkflowLiveTests.cs` 的门控实测：经 `LiveModelGate.ClientOrNull()`，开关 `VELOXDEV_LIVE` 未开时 `Assert.Inconclusive` |
| 反射进私有方法调工具 | 测私有形状，重构即红，与 AI 宿主真实路径无关 | 走公共路径 `scope.ProvideTools()` → `AIFunction.InvokeAsync`（`WorkflowLifecycleFidelityTests.cs` 的辅助方法注释；`WorkflowToolInvoker.Invoke`） |
| `Task.Delay(500)` 等后台完成 | 慢且负载下不稳 | `WorkflowLifecycleFidelityTests.WaitUntilAsync`（`Stopwatch` + `Task.Delay(5)` 轮询，`timeoutMs = 3000`）；子代理批用 `GateChatClient.WaitForCalls` / `SubAgentFixture.WaitFor`（`Environment.TickCount64` + `Thread.Sleep(5)`，默认 5000 ms）；`CompiledRunControlTests.WaitForEndAsync` 每 25 ms 查 `isRunning == false`，默认 30 s |
| 直接在测试里声明生成类型 | 编译不过（analyzer 不随 `ProjectReference` 传递） | 确认 csproj 生成器引用在；抄 `WorkflowSerializationTests.cs` 的 `TestEnumNode` 形状：`[WorkflowBuilder.Node<NodeHelper<...>>]` + 构造函数 `InitializeWorkflow()` + `[VeloxProperty]`，Release 走包里的生成器 |
| 依赖真实时钟 / 进程级静态状态却不标并行隔离 | 方法级并行下会偶发红或污染别的用例 | 改成同步断言；确需保留就加 `[DoNotParallelize]` 并在类注释写明；当前先例 `AgentTelemetryExtensionsTests.cs`、`InspectionPagingTests.cs`、`FullDemoDependencyInjectionTests.cs`、`CompiledGraphModeSerializationTests.cs` |
| 子代理后台运行时从测试线程直接调工具 | `AgentTranscript` 非线程安全；并发写同一份 transcript 会让 `TextPipeline` / `ToolPipeline` 抛 `NullReferenceException`，被 `AgentPipeline` 吞掉后跳过 `AccountingStage`，预算少记 | `SubAgentFixture` 传 `ui: new SerializingContext()`（定义在 `SubAgentBudgetTests.cs` / `SubAgentScopedToolTests.cs` / `AgentAsyncTaskQueueTests.cs` 各自的私有类）；并发 MCP 用 `McpScope.SetSynchronizationContext(new SerializingContext())`（`Agent/MCP/McpScopeConcurrencyTests.cs`） |
| 批量执行工具的 partial 用例把超时压到 100 ms | 慢 runner 上立即返回的节点也可能超时，结果从 `partial` 变 `error` | 留足：`Agent/Workflow/Functions/NodeExecutionInputTests.cs` 的 `ExecuteNodes_ReportsPartialOutcome` 用 2000 ms |
| 用 Release 验本地生成器改动 | Release 走 csproj 的 `PackageReference VeloxDev.Core.Generator`，不是本地源码 | 改生成器用 `-c Debug`；Release 只复现已发布版本的行为 |

---

## 三、什么样的测试在这个仓库里写不出来

**判据：一条测试需要「真实的 X」，而 X 住在 `Src/Adapters/` 或某个平台程序集里 —— 它不属于本模块，也不属于任何测试项目。**

本项目不引用 GUI 适配器（csproj 只引 Core / Extensions / Lib）：

| 验不了的东西 | 只能靠什么 |
|---|---|
| 真实 UI 线程的 `SynchronizationContext` 语义 | 手写替身（`SingleThreadContext` / `CountingUIContext`）验逻辑；平台语义靠 demo / 适配器无头套件 |
| 七家 Agent 面板的实际渲染 | `Examples/` 下各平台 demo 的 Agent 面板手工跑 |
| `AgentMessageViewModel` 在真面板里长什么样 | 当前没有面板渲染它（全仓核对 `.axaml`/`.xaml`/`.razor`/`.cs`）；面板绑 `TreeViewModel.AgentLog`，Avalonia 绑 `ConversationMarkdown`。本模块守结构化模型自身形状（`Examples/` 目录下 `AgentTranscriptTests.cs`） |
| MCP 服务器真实握手 / `stdio` / HTTP | 手写替身（`FakeConnector` 等）+ `McpScope.ConnectOverride`；真连接靠集成环境 |
| 模型真实行为（是否会派发/窄化/标题/token） | 门控实时用例（`SubAgentLiveTests`、`AgentWorkflowLiveTests`）；离线断言只测本地机制 |
| Workflow GUI 缩放 / 拖拽 | 姊妹模块 `VeloxDev.Core.Test/WorkflowSystem/` 的纯数据模拟，或 `Examples/Workflow/` 下 `<GUI>/Demo` |

---

## 四、联动清单：改 X 时要同步动哪里

| 你改了 | 必须同步 |
|---|---|
| `Examples/Workflow/Common/Lib/` 的 `AgentMessageViewModel` / `AgentMessageRole` | `Examples/` 目录下 `AgentTranscriptTests.cs`。它守的不是面板渲染：面板绑 `TreeViewModel.AgentLog`、Avalonia 绑 `ConversationMarkdown`；没有地方绑 `AgentMessageViewModel` 或按 `AgentMessageRole` 分支 |
| `AgentTranscript.ToMarkdown` 渲染形状（含 `AgentMarkdownOptions`） | 两处：`Agent/Pipelines/AgentTranscriptTests.cs`（库侧形状）与 `Examples/` 目录下 `AgentTranscriptTests.cs` 的 `ConversationMarkdown_WrapsReasoningInAChatPanel`（经 `TreeViewModel` 转发到 Avalonia 绑定的字符串） |
| 生成器版本（多处 `PackageReference` 硬编码） | `VeloxDev.Extensions.Test.csproj` 的生成器 `PackageReference` 版本；Debug 走本地源码，Release 走包，改不全会让 Release 静默继续用旧生成器（同版本号落点见 `memory/modules/VeloxDev.Core.Generator/extension.md` §四） |
| 工作流模型 / 序列化形状 | `Agent/Workflow/Functions/WorkflowSerializationTests.cs`（枚举选择器、视口、LinksMap、缩放后 Anchor/Size、工具往返）；demo 树另有 `Serialization/DemoTreeRoundTripTests.cs`；`Golden/` 冻结文档由 `Serialization/SerializationGoldenTests.cs` 校验（`tree.json` 没有连接，注意补 `DemoTreeRoundTripTests` 那条） |
| `Agent/Dashboard` 成员行 | `Agent/Dashboard/AgentDashboardViewModelTests.cs` 经面板集合覆盖技能/工具/MCP 行；`Agent/Dashboard/DispatchFailureTests.cs` 直接构造 `McpServerMemberViewModel` |
| `AIFunction` / `ProvideTools()` 公共路径 | 大量 `[TestClass]` 经 `ProvideTools` / `ProvideToolkit` / `CreateTools` / `RunOnce` / `InvokeAsync` 调工具（`WorkflowToolInvoker.cs`、`SubAgentFixture.cs` 也走）；改签名会同时红一批，这些是「按公共路径调用」的守卫 |
| 工具线程归属 / 亲和性 | `Agent/Workflow/Functions/ToolThreadAffinityTests.cs`（`SingleThreadContext`）；子代理并发用 `CountingUIContext` |
| 子代理能力面 / 预算 / 名册 / 树面板 | `Agent/SubAgents/`：`SubAgentNarrowingTests`、`SubAgentBudgetTests`、`SubAgentCapabilityGrantTests`、`SubAgentHierarchyTests`、`SubAgentDispatchTests`、`SubAgentToolSchemaTests`、`SubAgentMetricsTests`、`SubAgentModelSelectionTests`、`SubAgentResultCapTests`、`SubAgentScopedToolTests`、`SubAgentTreeViewModelTests`、`SubAgentTreeDispatchFailureTests`、`AgentAsyncTaskQueueTests`、`SubAgentLiveTests`。改前读 `memory/modules/VeloxDev.Extensions.Agent/sub-agents.md`；`ToolCallLedger` 从 `SubAgentScope` 侧断言，不直接读账本 |
| `Examples/Workflow/Common/Lib/` 的 `AgentHelper.Install` | 缺 `API_KEY_DEEPSEEK` 时直接返回，`Agent`/`Session` 为 `null`；构造 `TreeViewModel` + `AgentHelper` 的测试不需要 key（`Examples/` 目录下 `AgentTranscriptTests.cs` 等）。真模型仍由 `VELOXDEV_LIVE` 门控 |
| 给测试引入进程级静态写入或真实时钟 | 加 `[DoNotParallelize]` 并在类注释写明理由；现有四个先例见 §二 |
| 新增 demo 的 `Lib` 契约测试 | 放 `Examples/`；本项目与 `VeloxDev.Cli.Test` 都引用 `Lib`，跨项目改动同步检查两边 |

---

## 五、复核依据

- 依据只能是 `Src/` 与 `Examples/` 里的 `.cs` / `.csproj` 路径 + 符号或原文；`TestResults/` 下产物是 gitignored 本地产物。
- 默认套件不跑真模型：`LiveModelGate` 看 `VELOXDEV_LIVE`，`AgentHelper.Install` 看 `API_KEY_DEEPSEEK`；`SubAgentLiveTests` / `AgentWorkflowLiveTests` 不设开关时 `Inconclusive`。
- 临时目录的根是 `TestPaths.Temp`（`Src/Test/TestPaths.cs`），不是 `%TEMP%`。
