# VeloxDev.Extensions.Test — 扩展

面向两件事：**往这个项目里加一条测试**，和**加完之后别忘了动哪里**。

---

## 一、新增一条测试放哪

按目录镜像 `Src/Extensions/VeloxDev.Extensions.Agent/`，**不要新建顶层目录**：

| 被测的东西在 | 测试写到 | 命名空间 |
|---|---|---|
| `…Core.Extension/Agent/Skills/Xxx` | `Agent/Skills/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.Skills` |
| `…Core.Extension/Agent/SubAgents/Xxx` | `Agent/SubAgents/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.SubAgents` |
| `…Core.Extension/Agent/MCP/Xxx` | `Agent/MCP/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.MCP` |
| `…Core.Extension/Agent/Workflow/Functions/Xxx` | `Agent/Workflow/Functions/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.Workflow.Functions` |
| `…Core.Extension/Agent/Pipelines/Xxx` | `Agent/Pipelines/XxxTests.cs` | `VeloxDev.Extensions.Test.Agent.Pipelines` |
| 只有 demo 面板消费的契约（来自 `Lib`） | `Examples/AgentTranscriptTests.cs` | `VeloxDev.Extensions.Test.Examples` |

**命名惯例：**

- 文件名与类名 = `<被测类型>Tests`；`[TestClass]` + `[TestMethod]`；参数化用 `[DataRow]`。
- **必须自己写全 using** —— 本项目**没有** `GlobalUsings.cs`（姊妹模块有）。`Microsoft.VisualStudio.TestTools.UnitTesting` 是 csproj 的 `<Using Include="Microsoft.VisualStudio.TestTools.UnitTesting" />` 全局注入的，那一条不用写。
- 私有桩写成**文件内 `private sealed class`**，名字带语义（`ScriptedChatClient`、`SingleThreadContext`）。本项目**只有少数几个共享替身文件**：`Agent/Workflow/RecordingChatClient.cs`（含同文件的 `OfflineAgent.RunOnce`，消费者是 `AgentCapabilityProvidersTests` 与 `CapabilityEnvelopeTests`）与 `Agent/SubAgents/SubAgentDoubles.cs`（一组互相咬着的类型，见 `memory/modules/VeloxDev.Extensions.Test/architecture.md` §三）。其余仍是每类各持私有辅助 —— 第一个消费者出现时不要急着上提。

**要不要注册到某个公共 fixture —— 不要。**

| 你想做的事 | 本模块的做法 |
|---|---|
| 「让所有测试能拿到一个脚本化的模型」 | **不注册**。`ScriptedChatClient` 留在 `AgentPipelineTests.cs` 私有；第二个消费者出现时再上提成本文件的 `internal`，**仍然不进共享文件** |
| 「让所有测试跑在一个同步上下文里」 | **不注册**。`SingleThreadContext`（`ToolThreadAffinityTests.cs`）是 `IDisposable`，必须 `using` 包住 —— 全局注册一个只会泄漏线程 |
| 「把测试产生的临时目录收在一处」 | **目前没有**。`SkillScopeTests` 自建 `%TEMP%\veloxdev-skill-tests\<guid>`，且**没有 `[TestCleanup]`、没有 `Directory.Delete`** —— 每跑一次就漏一个目录。这是现状而不是做法：**新写的临时目录测试请配 `[TestCleanup]` 删掉** |

---

## 二、官方做法 vs 看着能编译、但错的捷径

| 错的捷径 | 为什么错 | 官方做法 |
|---|---|---|
| 起一个 `HttpClient` / 真连 MCP 端点 | 本模块**只有一处例外**（下面那条），其余从不发真实网络请求；URL 只用 `example.com` / `.invalid` / `localhost` **构造选项**（`.invalid` 是 RFC 保留不解析域，刻意选的） | 断言「选项被正确构造」，或手写替身 |
| 真接一个模型来判断管线对 | 会把「管线对不对」和「模型的脾气」耦死，且测试变成非确定性 | `ScriptedChatClient`（`AgentPipelineTests.cs`）重放固定流。**唯一的例外**是 `Agent/SubAgents/SubAgentLiveTests.cs` 的那几条门控实测 —— 它们问的正是「离线替身答不了的问题」（模型会不会真的调用 `SpawnSubAgent`），因此读 `API_KEY_DEEPSEEK`，缺失时 `Assert.Inconclusive` 报成**已跳过**（MSTest 4.0.2 实测确认），有 key 时整轮明显变慢 |
| 反射进私有方法去调工具 | 测的是私有形状，重构就红，而与 AI 宿主真实走的路径无关 | 走公共路径 `scope.ProvideTools()` → `AIFunction.InvokeAsync`，见 `WorkflowLifecycleFidelityTests.cs` 的辅助方法注释 |
| 用 `Task.Delay(500)` 等后台线程做完 | 慢（离线部分本可以很快跑完），且在负载下不稳 | `WaitUntilAsync(cond, msg, timeoutMs: 3000)`（`WorkflowLifecycleFidelityTests.cs`）：`Stopwatch` + `Task.Delay(5)` 轮询到条件成立。子代理那批用的是同款但更糙的 `Thread.Sleep(5)` + `Environment.TickCount64`（`SubAgentDoubles` 的 `WaitForCalls` / `WaitFor`），因为等的是**另一个线程上的孩子**而不是本线程的 await |
| 直接在测试里声明一个生成类型 | 编译不过 —— analyzer 不随 ProjectReference 传递 | 先确认 `VeloxDev.Extensions.Test.csproj` 那组生成器引用在，再抄 `WorkflowSerializationTests.cs` 的形状（`[WorkflowBuilder.Node<...>]` + `[VeloxProperty] partial`，且构造函数里要 `InitializeWorkflow()`） |
| 加一条依赖真实时钟的断言，不加 `[DoNotParallelize]` | 方法级并行下会偶发红 | 要么改成同步断言，要么加 `[DoNotParallelize]` **并在类注释里写明理由** |
| 在后台子代理运行期间从测试线程直接调子代理工具 | `AgentTranscript` 的类注释写明非线程安全；测试线程与孩子后台运行并发写同一份 transcript 会让 `TextPipeline` / `ToolPipeline` 抛 `NullReferenceException`，被 `AgentPipeline` 吞掉后跳过 `AccountingStage`，预算计数少记 | `SubAgentFixture` 传 `ui: new SerializingContext()`（`Agent/SubAgents/SubAgentBudgetTests.cs` 的私有 context）；并发 MCP `AddAsync` 同理给 `McpScope.SetSynchronizationContext` 装串行 context（`Agent/MCP/McpScopeConcurrencyTests.cs`） |
| 批量执行工具的 partial 用例用 100ms 超时 | 慢 runner 上立即返回的节点也可能超时，结果从 `partial` 变 `error` | 超时留足：`Agent/Workflow/Functions/NodeExecutionInputTests.cs` 的 `ExecuteNodes_ReportsPartialOutcome` 用 2000ms |
| 指望 Release 跑本地生成器 | Release 走的是 csproj 里 `PackageReference` 的 NuGet 包，不是本地版本 | 验生成器改动用 `-c Debug`；Release 只用来复现「已发布版本下的行为」 |

---

## 三、什么样的测试在这个仓库里写不出来

**判据：如果一条测试需要一个「真实的 X」，而 X 住在 `Src/Adapters/` 或某个平台程序集里 —— 它不属于本模块，也不属于任何测试项目。**

本模块**不引用任何 GUI 适配器**（没有 `VeloxDev.WPF`/`Avalonia`/`MAUI`/`WinUI`/`WinForms`/`Razor`/`Jalium` 引用）。所以：

| 验不了的东西 | 只能靠什么 |
|---|---|
| 真实 UI 线程的 `SynchronizationContext` 语义 | 手写替身（`SingleThreadContext`）能验「逻辑对不对」，**验不了「平台是不是这样」** |
| 七家 Agent 面板的实际渲染 | `Examples/*/Agent/*` 的 demo 手工跑 |
| `AgentMessageViewModel` 在真面板里长什么样 | **没有任何面板渲染它** —— 全仓核对过（`.axaml`/`.xaml`/`.razor`/`.cs`）：7 个面板绑的是 `TreeViewModel.AgentLog`（来自 `ToPlainTextLines()`），Avalonia 绑 `ConversationMarkdown`（来自 `ToMarkdown()`）。本模块能守的只有这个**结构化模型自身的形状契约**（`Examples/AgentTranscriptTests.cs` 就是这个定位），**不是**「面板渲染成什么样」 |
| MCP 服务器的真实握手 / `stdio` / HTTP 传输 | 手写替身 + demo 手验；真连接只能靠集成环境 |
| 模型真实行为的任何断言（有无推理、工具选择偏好） | **连 demo 都验不了稳定性**。这类断言属于端点/提示词工程，不属于本仓库的测试 |
| Workflow 的 GUI 缩放 / 拖拽 | 姊妹模块 `VeloxDev.Core.Test/WorkflowSystem/` 的**纯数据**模拟，或 `Examples/Workflow/<GUI>/Demo` |

本模块能做的上限是「用手写替身把逻辑时序钉死」；「平台是不是真的这么调度」只能靠 demo 手验，引 GUI 程序集会让本模块失去「快」与「零平台依赖」。

---

## 四、联动清单：改 X 时要同步动哪里

漏一处这里的后果通常是**静默少一条覆盖或编译期换了个生成器版本**，不报错。

| 你改了 | 必须同步 |
|---|---|
| `Examples/Workflow/Common/Lib/` 的 `AgentMessageViewModel`（或 `AgentMessageRole`） | `Examples/AgentTranscriptTests.cs`，**并且**注意它守的不是面板渲染：7 个面板绑 `TreeViewModel.AgentLog`、Avalonia 绑 `ConversationMarkdown`，**没有任何地方绑 `AgentMessageViewModel` 或按 `AgentMessageRole` 分支**。本项目是唯一引 `Lib` 的测试项目，所以这条契约只有这里能守 |
| `VeloxDev.Extensions.Agent` 里 `AgentTranscript.ToMarkdown` 的渲染形状（含 `AgentMarkdownOptions`） | 两处：库侧 `Agent/Pipelines/AgentTranscriptTests.cs`（形状本身，含围栏长度、info string 消毒与 `chat` 面板）、`Examples/AgentTranscriptTests.cs` 的 `ConversationMarkdown_WrapsReasoningInAChatPanel`（形状经 `TreeViewModel` 转发到 Avalonia 绑定的那个字符串）。**Avalonia 面板一行 markup 都不按角色分支**，所以面板侧没有编译期信号 |
| 生成器的版本（多处 `PackageReference` 硬编码） | `VeloxDev.Extensions.Test.csproj` 生成器 `PackageReference` 的 `Version`。这是 `Src/Generators/VeloxDev.Core.Generator/` 那条版本轴的落点之一：Debug 走本地源码、Release 走这个包，改不全会让 Release **静默继续用旧生成器**（同一版本号散落在多处 `PackageReference`，升版本必须全改 —— 清单见 `memory/modules/VeloxDev.Core.Generator/extension.md` §四） |
| 工作流模型 / 序列化的形状 | `Agent/Workflow/Functions/WorkflowSerializationTests.cs` 的三条：缩放后保存再加载（唯一用生成类型跑的）、枚举选择器、以及 `TreeWithAConnection_RoundTripsItsLinksMap`（守容器里套容器的读法，golden 的 `tree.json` 没有连接守不住它）。demo 自己那棵树另有 `Serialization/DemoTreeRoundTripTests.cs` |
| `VeloxDev.Extensions.Agent` 新增一个 `Agent/Dashboard/*MemberViewModel` | 本模块对那四个的引用是 **0**；要覆盖得新写，别以为 `AgentDashboardViewModelTests.cs` 管到了 |
| `AIFunction` / `ProvideTools()` 的注册路径 | **有一部分 `[TestClass]`** 直接调 `scope.ProvideTools()`（`AgentDashboardViewModelTests.cs`、`AgentPermissionPolicyTests.cs`、`BudgetResetTests.cs`、`CapabilityEnvelopeTests.cs`、`ToolApprovalTests.cs`、`ToolThreadAffinityTests.cs`、`WorkflowLifecycleFidelityTests.cs`、`ToolSwitchTests.cs`；另有两个替身/助手文件 `SubAgentDoubles.cs`、`WorkflowToolInvoker.cs` 也调它）；把「经工具路径」放宽到 `ProvideTools` / `ProvideToolkit` / `CreateTools` / `RunOnce` / `InvokeAsync` 还会命中更多文件，其中绝大多数是 `[TestClass]`（另几个是共享替身/助手文件 `RecordingChatClient.cs`、`SubAgentDoubles.cs`、`WorkflowToolInvoker.cs`）。一起会红 —— 这是**刻意的**，那几处正是「按公共路径调用」的守卫 |
| 工具线程归属 / 亲和性 | `Agent/Workflow/Functions/ToolThreadAffinityTests.cs`（`SingleThreadContext` 是唯一范本） |
| 子代理的能力面（`Agent/SubAgents/`、`ToolCallLedger`、`WorkflowAgentScope.SetSubAgents`） | `Agent/SubAgents/` 的那组 `[TestClass]`，按职责分：窄化与两份名单 → `SubAgentNarrowingTests.cs`、一口锅与夹紧算术 → `SubAgentBudgetTests.cs`、能力授予（技能/MCP/自定义工具三轴）→ `SubAgentCapabilityGrantTests.cs`、名册隔离 / 深度 / 任意深度 → `SubAgentHierarchyTests.cs`、派发 / 等待 / 取消 / 超时 → `SubAgentDispatchTests.cs`、工具的 JSON schema 与可选参数 → `SubAgentToolSchemaTests.cs`、度量（token/时长）→ `SubAgentMetricsTests.cs`、树面板 → `SubAgentTreeViewModelTests.cs`、实时门控 → `SubAgentLiveTests.cs`。改之前先读 `memory/modules/VeloxDev.Extensions.Agent/sub-agents.md`，那里面写着哪几处是**故意**的（`ResetChain` 只向上、拒绝文案分叉、`[]` ≠ `null`） |
| `Examples/Workflow/Common/Lib/` 里 `AgentHelper.Install` 的构造期行为 | `Install` 在缺 `API_KEY_DEEPSEEK` 时直接返回，`Agent`/`Session` 为 `null`；构造 `TreeViewModel` + `AgentHelper` 的测试不需要 key（`Examples/AgentTranscriptTests.cs`）。真模型用例仍由 `VELOXDEV_LIVE` 门控。 |
| 给某条测试引入进程级静态写入或真实时钟 | 自己加 `[DoNotParallelize]`，并照姊妹模块的风格在类注释里写明理由 —— 本项目**仅有 `Agent/AgentTelemetryExtensionsTests.cs` 这一处先例** |

---

## 五、给这个模块写记忆 / 复核时的注意

- 依据只能是 `.cs` / `.csproj` 里的**路径 + 能唯一定位的符号或原文引文**（行号可选、不是依据）。`TestResults/*.trx` 是 gitignored 本地产物，**不能当依据**。
- 离线部分的稳定来自两条代码事实：没有真实时钟、只有极少数 `[DoNotParallelize]`（`Agent/AgentTelemetryExtensionsTests.cs` 是唯一先例）。无 key 的机器上全量可跑：`AgentHelper.Install` 在缺 key 时跳过 agent 初始化。
- 有 `API_KEY_DEEPSEEK` 时整轮明显变慢，主要是门控用例在真调模型。
