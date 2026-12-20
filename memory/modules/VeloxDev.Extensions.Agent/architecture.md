# VeloxDev.Extensions.Agent — 架构

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/`（`Agent/` 下按子目录分组：`MCP/`、`Safety/`、`Skills/`、`SubAgents/`、`Pipelines/`、`Dashboard/`、`Workflow/` 与 `Workflow/Functions/`，外加根目录 `AgentEx.cs`、`CheckpointEx.cs`、`CompiledGraphEx.cs` 与 `Compat/`）。
> **依赖**：`Src/Core/VeloxDev.Core/AI/`（命名空间 `VeloxDev.AI`）。本模块**是它的调用方**，Core 对本科目零引用。
> **外部包**：MAF 固定在 `Microsoft.Agents.AI` **1.22.0**（`Microsoft.Extensions.AI` 必须 ≥ 10.10.0，`ModelContextProtocol` 2.2.0）。MAF 有一批类型标着 `[Experimental]`（MAAI001），**整个 `Microsoft.Agents.AI.Compaction` 命名空间在内** —— 见 `native-capabilities.md`。
> 嵌入资源：`Resources/Workflow/en/{References,Safety,Skills}/`，英文单语料。
> 宿主样例：`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs`。
> 测试：`Src/Test/Unit/Extensions/VeloxDev.Extensions.Test/`（条数与耗时以 `dotnet test` 现跑为准）。

---

## 一、这个模块是什么，不解决什么

**是什么。** 把一棵工作流树（`ITreeComponent`）包成一个 **MAF agent 可读可写、且被宿主节制的工具面**。三件事：

1. **统一的工具注册表与追踪包装** —— 内置、`WithTools` 注册、技能、MCP 与子代理工具都由 `WorkflowAgentScope.BuildToolRegistry` 汇入同一个 `AgentToolRegistry`（`Agent/Tools/AgentToolRegistry.cs`）；每条 `AgentToolRegistration` 携带 `AgentToolDescriptor`（权限分类、预算桶、来源、是否取树门、开关/类别豁免）。`AgentToolRegistry.SelectTools` 把选中的工具包成 `Agent/TrackedAIFunction.cs` 的 `TrackedAIFunction`，于是「编组到宿主线程 / 计预算 / 触发回调 / 标脏」只有一处实现。
2. **上下文渲染** —— 每轮把「框架有哪些类型 / 图现在长什么样 / 有哪些技能与 MCP 服务器 / 名册上有哪些子代理」渲染成提示，按 `Version` 缓存。
3. **四块可独立使用的子系统** —— Skills、MCP、SubAgents（让模型派出能力被夹紧的背景子代理）、Dashboard（宿主 UI 的只读镜像）。

**不解决什么：**

| 不在本模块内 | 实际归谁 |
|---|---|
| 命令发现、参数绑定、属性读写、按名解析类型 | 全在 `Src/Core/VeloxDev.Core/AI/`（`AgentCommandDiscoverer` / `AgentCommandExecutor` / `AgentPropertyPatcher` / `AgentJsonConverter` / `AgentTypeResolver`）。本模块的 `AgentObjectToolkit` 与 `WorkflowAgentToolkit` 都调用这两条 Core 引擎；工作流特有的是 `WorkflowPropertyPatchPolicy` |
| undo/redo 栈 | Core。这是**没有复合工具**的理由 —— 每个操作都是单个组件命令步骤，不绕过也不重复提交 Core 的 undo/redo 栈（`WorkflowAgentToolkit.Main.cs` 的 `BuildToolRegistrations` 注释） |
| 对话历史 / 会话状态 | `Microsoft.Agents.AI` 的 `AgentSession`。`AgentTranscript` 不是它，见 `pipelines.md` |
| 模型调用与 tool-calling 循环 | `Microsoft.Agents.AI` |
| 面板控件 | 模块只发出可绑定的 `[VeloxProperty] partial` 对象，控件在宿主（`Examples/Workflow/Jalium/Demo/MainWindow.cs` 的 `RenderMcpStatus`、`Examples/Workflow/Blazor/Demo/Demo/Components/Pages/Workflow.razor.cs` 的 `McpStatus` 属性、`Examples/Workflow/Avalonia/Demo/Views/Workflow/WorkflowView.axaml` 的 `McpStatusPanel`） |

**本模块自己加的，不是 AI 层给的**：工具预算（三档 + 逃生舱，账本是树共享的一口锅 —— 见 `sub-agents.md` §二）、把整段调用编组到 `SynchronizationContext`、事件管线、技能 / MCP / 子代理三个子系统、被禁用工具的闸门。

---

## 二、分层与依赖方向

```
宿主 / demo
  │  ① tree.AsAgentScope()            AgentEx.cs
  ▼
WorkflowAgentScope                      Agent/Workflow/Scope/WorkflowAgentScope.Main.cs
  │  配置 facade：Version / 语言 / 预算 / 开关 / 子系统 / 工具注册
  │
  ├─ ToolRegistry ──► AgentToolRegistry                 (单一工具目录，所有来源)
  │                      ├─ WorkflowAgentToolkit.BuildToolRegistrations() 内置 + 自定义
  │                      ├─ SkillAgentToolkit.BuildRegistrations() 技能工具
  │                      ├─ SubAgentAgentToolkit.BuildRegistrations() 子代理工具
  │                      ├─ McpAgentToolkit.BuildAllRegistrations() 管理 + 服务器工具（canonical 名）
  │                      └─ SelectTools(...) 按类别/开关过滤并包成 TrackedAIFunction
  │
  ├─ CreateToolkit()  ──► WorkflowAgentToolkit          (每个 scope 一个实例)
  │                          ├─ CreateTools()    从 ToolRegistry 选，给模型看
  │                          └─ CreateAllTools() 不过滤开关，给宿主 UI 列全
  │                          └─ Tools(ToolPipeline)  每 scope 一个，策略/预算/会计都在这里
  │                          └─ Ledger(ToolCallLedger) 子 scope 的接父账本（见 sub-agents.md §二）
  │
  ├─ Pipeline ──► TextPipeline ► SharedTools ► CreateAccountingStage()   （ToolPipeline.cs / AgentPipeline.cs）
  │
  └─ CreateContextProviders() ──► [Compaction?, self, Skills, MCP, SubAgents, Todo?, AgentMode?, …WithContextProvider 工厂]
                                   │   （固定顺序，与宿主挂载的先后无关）
                                   │   Compaction 排最前：它重写消息历史，后面的切片要看到裁剪过的版本
                                   │   SubAgents 排在 MCP 之后、Todo 之前：它是上下文（现在有谁在跑），不是行为指令
                                   │   Todo / AgentMode 是框架自带的，排在上下文来源之后 —— 见 native-capabilities.md
                                   ▼ 每轮渲染一次（未变时直接返回同一实例，零分配）
                             AIContext{Instructions = 能力包络, Tools}
                                   │
                                   ▼
                            MAF agent ──► 模型 ──► 工具调用
                                   │
                                   ▼
              TrackedAIFunction ──► ToolPipeline.Refuse(CheckInvocation)
                                 └─► 编组到 SynchronizationContext 上跑工具体
                                       └─► AgentToolCallCompleted ──► AccountingStage ──► AccountAsync
                                                                   └─► TextPipeline / ToolPipeline ──► AgentTranscript
```

**方向不可逆（代码里写明的）：**

- `WorkflowAgentContextProvider` 的类注释（「This provider is the sole source of tools」）：**组合进工作流时，工作流 provider 从 `ToolRegistry` 贡献全部工具**（内置、自定义、技能、子代理、MCP），各子系统 provider 的 `contributeTools` 为 false，只贡献 prompt 与状态。Agent Framework 会把 provider 工具与 `ChatOptions.Tools` **并集**且不按名去重，所以 `Agent/AgentClientExtensions.cs` 的 `AsAIAgent(providers, instructions)` 刻意没有 tools 参数。独立使用的 `SkillScope` / `McpScope` provider 仍贡献自己的工具。
- `WorkflowAgentToolkit` 的 `Tools` 属性：每 scope 一个 `ToolPipeline`，由 `WorkflowAgentScope.SharedTools` 共享给所有 `TrackedAIFunction`；权限、预算、拦截与会计钩子读 scope 的**实时**值。
- `WorkflowAgentContextProvider.BuildContext` 的缓存键是 **`_scope.ContextKey` 与 `_scope.ToolCatalogVersion`**：`ContextKey` = `Version` + 预算用量档 + 选中集 revision；`ToolCatalogVersion` = `Version` 与 `McpScope.Version` 的混合，决定工具清单何时重建。技能开关只改变 prompt 内容，不改变工具清单（技能工具本身常驻），所以不把 `Skills.Version` 放进工具版本键。

---

## 三、一次工具调用的完整流向

1. 模型调用工具。所有工具先由 `WorkflowAgentScope.BuildToolRegistry` 收进 `AgentToolRegistry`，再由 `AgentToolRegistry.SelectTools` 包成 `Agent/TrackedAIFunction.cs` 的 `TrackedAIFunction`；每条注册的 `Function.Name` 必须等于 `Descriptor.Name`，非 `AIFunction` 的自定义/服务器工具在注册阶段以 `AgentToolRegistrationException` 失败。MCP 服务器工具以 `mcp__<encoded-server>__<encoded-tool>` 的 canonical 名注册，`RawName` 保留服务器原名；非 MCP 工具不得占用 `mcp__` 前缀，重名/非法名一律 fail-closed。`ToolInvocation` 持有 `Descriptor` 与 `Arguments`，`Name` / `Category` / `Source` 只是描述符投影。
2. `TrackedAIFunction` 先把**整段调用**编组到宿主的 `SynchronizationContext`（`TrackedAIFunction.InvokeCoreAsync` → `RunOnContextAsync`）。**工具体里刻意没有 `ConfigureAwait(false)`** —— 加了会把 await 之后的工作挪到线程池，而那正是「连接校验 / `ExecuteNodes` 的第二个节点 / 执行引擎驱动编译链」发生的地方。`AgentToolCallStarted` 在取得树门之后发布，取消等门不会留下没有配对的事件；posted body 开头复查 `ct.IsCancellationRequested`，调用方已看到取消时不进入工具体。
3. 在编组块内、工具体之前，先跑 `ToolPipeline.CheckRefusal`（`TrackedAIFunction.InvokeCoreInnerAsync`）。拒绝 ⇒ 不跑工具体，直接发 `AgentToolCallCompleted{Refused, Executed=false}` 并返回标准错误信封 `{"status":"error","code":…,"message":…,"details":…}`（`TrackedAIFunction.Envelope`），不计预算、不触 `ToolCalled`。
4. 若工具没被预算拒绝，再跑 `ToolPipeline.CheckConfirmationAsync`（`TrackedAIFunction.InvokeCoreInnerAsync`）—— 由权限策略判为 `Ask` 的调用才问人（只读 / `Allow` 不问）；拒绝同样按 `Refused` 上报。**这是 `CheckInvocation` 之后的第二道闸**（见 `maf-conformance.md` §三）。
5. `WorkflowAgentToolkit.CheckInvocation` 按 `ToolInvocation.Descriptor` 判：**`BudgetBucket.None` 的工具放行** → **`IgnoreToolSwitch` 之外且被宿主关掉的工具** → **`IgnoreCategoryFilter`/类别过滤**（由 `SelectTools` 承担） → **权限模式拒绝** → **`Bypass` 下跳过三道调用数上限** → **根账本上限（子 scope 才有：总数与对应读/写档）** → `MaxToolCalls` → 写/读分档上限 → `MaxTokens`（最后；次数上限更可操作，沿 `TokenBudgetParent` 检查各层上限）。预算判定读 `AgentToolDescriptor.BudgetBucket`（`Read` / `Write` / `None`），不再按名字查只读集合。命中就返回 `AgentToolError(BudgetExhausted, …)`。`ResetToolCallLimit` 的豁免来自描述符自身（`BudgetBucket.None`、`IgnoreToolSwitch`、`IgnoreCategoryFilter`）。**`Bypass` 连计数一起跳过**：`AccountAsync` 在该模式下不调 `ToolCallLedger.Spend`，计数器停在原地。`MaxTokens` 不在跳过范围内（它管花费，不管次数）。子代理授权规则见 `sub-agents.md`。
6. 工具体跑完或抛错 ⇒ `TrackedAIFunction.ReportAsync` 发 `AgentToolCallCompleted` 带 `Outcome` 与 `Executed`。工具体抛 `AgentToolException` ⇒ `Failed`、`Executed=true`，返回该异常的标准错误信封；未处理异常 ⇒ `Failed`、`code="unexpected"`；工具体内取消（`OperationCanceledException` 且令牌已取消）⇒ `Cancelled`、`Executed=true`，上报后重新抛出；进工体前的取消/闸门拒绝 ⇒ `Executed=false`，不重新抛（工体前取消上报后仍抛 `OperationCanceledException`）。
7. `AccountingStage`（`WorkflowAgentToolkit.CreateAccountingStage`）只处理 **`Executed: true`** 的 `AgentToolCallCompleted`：`Succeeded`、`Failed`、`Cancelled` 都记账并标脏（失败/取消可能已改动图）；仅当 `BudgetBucket != None` 且模式不是 `Bypass` 才 `_ledger.Spend(bucket == Read)`（沿账本链上行），发 `RaiseToolCalledAsync(..., Outcome)`，最后 `MarkTreeDirty()`。预执行拒绝（`Executed=false`）既不记账也不触 `ToolCalled`。
8. 事件继续沿 `AgentPipeline` 走到 `TextPipeline` / `ToolPipeline`，写进 `AgentTranscript`。

**为什么工具开关在注册表选择和闸门两处都看同一个描述符：** `SelectTools` 过滤掉被关掉的工具，避免模型看到不可用的图标；`CheckInvocation` 再按同一 `AgentToolDescriptor.IgnoreToolSwitch` / `IsToolEnabled` 拒绝直接调用，于是开关对内置、技能、子代理与 MCP 工具一致生效。`ResetToolCallLimit` 的描述符豁免开关、类别与预算桶，因为它是宿主设的预算的唯一出口。

---

### 三之末、每一次工具调用，宿主都要付一次账

`WorkflowAgentScope.RaiseToolCalledAsync`**每个已执行（`Executed=true`）的工具调用**都会发一次 `ToolCalled`，成功、失败与取消都带 `AgentToolOutcome`。宿主侧通常拿它刷新画布 ——
而**全量刷新**（重解析命名控件 + 跑布局 + 重算可见集）是幂等的重活：一轮 Agent 回合几十次调用 ⇒ 几十次全量刷新 ⇒
用户实测「对话中节点编辑器的显示响应**非常非常慢**」。修法不是在库里节流（库不知道宿主什么时候算"settle"），而是**宿主把
请求合并**：demo 侧的统一件是 `Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/CoalescedRefresh.cs`（首次请求排队、
其余落在同一趟里；旗标**在刷新执行之前**清，所以刷新期间来的请求会再排一次 —— 那一轮才代表刷新后的最新状态）。

**七家分三种**：Avalonia / WPF / WinUI / WinForms / Jalium **每调用一次就全量刷新**
（本次接上合并器）；**MAUI 早就自己做了同一件事** —— `ScheduleRefresh()`（`Examples/Workflow/MAUI/Demo/Controls/Workflow/WorkflowView.xaml.cs`）用一个
`bool _layoutRefreshPending` 门控 + `MainThread.BeginInvokeOnMainThread`，而且同样是**先清旗标再刷新**，与 `CoalescedRefresh`
的契约逐条一致（差别只在门是普通 `bool`、非原子；眼下都从主线程来，所以行为正确）⇒ **不要再叠第二套**；**Blazor 压根不
在这两个事件上刷新**（页面既不订阅 `ToolCalled` 也不订阅 `VisualRefreshRequested`，而是反应式重渲：`Nodes`/`Links` 的 `CollectionChanged`、`Controller.PropertyChanged`、`Layout.PropertyChanged`，外加 `MCP.Status.PropertyChanged` —— `Workflow.razor.cs` 的 `SubscribeSession` / `UnsubscribeSession`），所以那条前提在它身上不成立。

**顺带一条零调用者**：`AgentHelper.VisualRefreshRequested`（demo 的 Lib，`Helper/AgentHelper.cs`）**声明了、六家订阅了（Blazor 不订阅）、
从来没有人 raise**。所以那六家那份订阅一直是空的 —— 真正的触发只有 `ToolCalled`。（这类"声明了没人发"的面，本模块 §六 有专节。）

## 三点五、编译运行的控制面

编译面工具围绕同一份 `GraphPlan`：`CompileWorkflow(nodeIndex, role, mode, maxLoopIterations, allowUnboundedCycles)` 编译 Root（或 `role=Terminal`）计划，`CompileNodeResult` 固定 Terminal 锥；`InspectPlan` 读最近一次计划的 node plans / edges / loops，`InspectEngineGraph` 读执行器用的稠密引擎 id 拓扑，`GetCompileStatus` 只读每个节点的 `Order`，未编译时返回错误。`RunCompiledWorkflow` / `GetNodeResult` 走同一条 `WorkflowEngine.CompileAsync`，`GetNodeResult` 在 `TargetReached == false` 时不返回任何分支的替代值。

`RunCompiledWorkflow` 是**跑到完才返回**的，所以模型说什么都到不了"还在跑的那一轮"。新增一条后台入口 + 一组控制工具后，一组编译执行能力里"需要有人按一下"的那两件（暂停门、检查点）才真的能被 Agent 用：

| 工具 | 作用 |
|---|---|
| `StartCompiledWorkflow` | 与 `RunCompiledWorkflow` 同一条编译+引擎路径，但**立刻**返回一个句柄 |
| `PauseCompiledRun` / `ResumeCompiledRun` | 门：停在下一个节点边界 / 放行 |
| `StopCompiledRun` | 取消（`outcome = Cancelled`），留下的位置仍在 store 里 |
| `GetCompiledRunStatus` | `isRunning` / `outcome` / `isPaused` / `failures` / 日志尾 / `logFile`；`data` 超过 `maxDataChars`（默认 16 KiB）时换成 `{status:"truncated", dataOffset, totalLength, hash, chunk, nextOffset}`，把 `nextOffset` 当 `dataOffset` 继续读。结束且数据完整交付后才退休；读了一半的句柄留给 `ClearFinishedRuns` |
| `ContinueCompiledWorkflow` | 从**上一次运行实际写过的 store**里最后一次检查点起新一轮（已完成的节点不再驱动）；宿主在 `WithSessionConfiguration` 里换掉 `context.CheckpointStore` 时，读的是那个 store，不是 scope 的默认 store（`WorkflowAgentToolkit._lastCheckpointStore`） |
| `ListCompiledRuns` / `ClearFinishedRuns` | 找回句柄 / 释放已结束的句柄（运行中的不动）。句柄不再只能靠 `GetCompiledRunStatus` 退休 |

所有节点级执行与等待式运行都接受 `timeoutMs`（`ExecuteNode` / `ExecuteNodes` / `BroadcastNode` / `ReverseBroadcastNode` / `RunCompiledWorkflow` / `GetNodeResult`）；超时返回错误，图保持原样。

**超时不能只靠 `catch (OperationCanceledException)`**：`RuntimeEngine` 把取消当作正常结果返回（`outcome = Cancelled`，不抛 OCE），命令层也可能把取消包成异常。等待式入口必须在 `await` 之后检查超时令牌，否则超时被答成 `ok`/`Cancelled`，调用方无法区分用户停止与超时。

两条 `With*` 是宿主的口子：`WithCheckpointStore`（默认给每个 scope 一个内存 store，所以 Continue 开箱可用）与 `WithSessionConfiguration(Action<RuntimeContext>)`（重试策略 / 观察者 / sink / 补偿 / 门 / 检查点，一次配齐）。**填充顺序是契约**：scope 自己的设置 → 宿主钩子 → 工具需要的（门与 store 只在仍是 `null` 时补 ✗ 不覆盖宿主）✓（`WorkflowAgentToolkit.NewSession`）；失败记录与宿主的 sink **并存**（`RecordingErrorSink` 转发 ✓）。

**宿主侧停止后台运行**：`WorkflowAgentScope.TryStopRun(IRuntimeContext)` 按会话引用在 `WorkflowAgentToolkit._runs` 里找后台运行并 `Cancel`。只有 `StartCompiledWorkflow` / `ContinueCompiledWorkflow` 注册进这张表；等待式 `RunCompiledWorkflow` / `GetNodeResult` 不在表里，返回 `false`（它们的生命周期属于那次工具调用）。宿主 UI 没拿到句柄也能停，靠的就是它自己配置过的那个 `RuntimeContext`。

**日志读取取决于宿主的配置，而结果会把答案带出来**：配了文件 `ILogWriter` ⇒ 结果里有 `logFile`（**绝对路径**）⇒ 模型用它自己的文件工具打开即可；默认的内存日志 ⇒ 结果里的 `logs` 就是记录，不需要任何文件工具。`TextWriterLogWriter.Path`（`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Runtime/Model/LogWriters.cs`，`For(path)` 时填、包装外部 `TextWriter` 时为 null）就是为这一条加的。

### 三点六、结果的规模、并发与持久化

**结果封顶分三层，越靠内越好用**：工具自己带 `max*` 参数（`GetFullTopology.maxNodes`、`ListNodes.maxNodes`、`FindNodes.maxMatches`、`GetExecutionLog.maxEntries`、`GetCompiledRunStatus.maxDataChars`、`GetTypeSchema.maxChars`、`GetComponentContext.maxChars`、`ReadMcpResource.maxChars`、`GetSubAgentResult.maxChars`），被裁的回复带 `truncated` 与总数；`ListNodes`/`FindNodes` 只在给了上限时改成对象信封，不给仍是裸数组（既有解析不破）；最后一道是 `ToolPipeline.MaxResultChars`（scope 的 `WithMaxToolResultChars`，默认 64 KiB），它把**整个结果**换成截断信封 —— 所以能分页的工具要自己分页。

**全局这一道看到的 `result` 往往是 `JsonElement`，不是 `string`**：`AIFunctionFactory` 把字符串返回值包成 `JsonElement`，`TrackedAIFunction.CapResult` 必须同时量两种形态的长度。只认 `string` 时这道闸对全部内置工具静默失效（实测：200 字符上限下 `ListNodes` 仍返回 10251 字符）。

**一树一道读写门**：`WorkflowAgentScope.TreeGate` 是 `ConditionalWeakTable<ITreeComponent, ToolGate>` 里的每树一个 `ToolGate`（FIFO 异步读写门）。`TrackedAIFunction` 按描述符的权限类别取模式：`Read` / `Interact` 取 `ToolAccess.Shared`，`Edit` / `Execute` 取 `ToolAccess.Exclusive`；同一批读者可并发，写者与所有调用互斥。FIFO 保证连续读不饿死写者，取消的等待者不占槽。`AgentToolDescriptor.TakesTreeGate=false` 的工具不取门；`SubAgentAgentToolkit` 的 `WaitSubAgents` 就是这样声明的（它要等孩子跑完，而孩子继续跑要取同一把门）。父 scope 与子 scope 共享同一把门；它防的是读写交错，不是 lost update（没有版本检查）。宿主若只给了旧的 `ToolPipeline.MutationGate`（`SemaphoreSlim`），退化为全互斥。

**图的保存/恢复在工具面上**：`SerializeWorkflow(full)` 在 `MaxToolResultChars` 内返回 `Tree.Serialize()`；超过上限时返回截断信封，`suggestedTool` 指向 `SaveWorkflowToFile`（宿主配了 `WithWorkflowDirectory` 时）。`skeleton` / `summary` 走 `CapText(maxChars)`。`SaveWorkflowToFile` / `LoadWorkflowFromFile` 只在 `WithWorkflowDirectory` 非空时注册；路径相对，`WorkflowFileSandbox` 锁在目录内（net10 解析链接，解析失败按拒绝处理；netstandard2.0 拒绝重解析点；Windows 拒绝设备名、备用数据流与尾点/尾空格）。两个工具是 `async Task<string>`：树访问留在调用线程，文件读写走 `Task.Run`；保存用 `<path>.lock`（`FileShare.None`，5 秒）互斥、temp + replace、默认留 `.bak`，`.tmp`/`.lock`/`.bak` 兄弟路径同样过沙箱；读取与内联 `LoadWorkflow` 都受 `WorkflowFileMaxBytes`（默认 64 MiB）约束。`LoadWorkflow` / `LoadWorkflowFromFile` 走 `WorkflowAgentScope.WithWorkflowLoader`（默认 `TreeDefaultViewModel` 反序列化）**换掉 scope 的 `Tree`**，并触发 `TreeChanged` —— 宿主必须把画布重新绑到新树；不订阅事件就还在画旧树。换树经 `WorkflowAgentScope.OnTreeReplaced`：重建 toolkit 的 state tracker、session router 与管线头部阶段，取消旧树上的后台运行。

**低成本读图在工具面上**：`GetWorkflowState(sinceVersion?, maxValueChars?, compact?, maxNodes?, nodeOffset?, skeleton?)` 返回列式 compact 全量快照（`nodeCols`/`nodes`、`linkCols`/`links`，身份一律 RuntimeId）或只含新增/删除/修改节点与连线的 delta。版本是进程内全局单调，`sinceVersion` 只有等于本 tracker 上一次发出的版本才给 diff；其余（null/过期/别的 tracker）返回 `full:true` 与 `reason`。`maxNodes`/`nodeOffset` 分页节点并只保留两端都在本页的连线（`linksOmitted`）；`skeleton` 只给 `[id,type]` 与连线端点，不带标题/几何/slot/props。分页与骨架是局部视图：不签发版本、清掉旧基线，`resumable:false`，下一次不带 `sinceVersion` 的完整读重新建立基线。属性值超过 `maxValueChars` 只给 `{length,hash,readWith}`；正文由 `ReadComponentProperty(runtimeId, propertyName, offset, maxChars, expectedHash?)` 按 UTF-16 字符分块取回，`expectedHash` 与快照/详情里的 FNV-1a-64 指纹同源，值变了返回 `stale`。`GetNodeDetail`/`GetNodeDetailById` 的 `maxValueChars` 默认 256，0 才不截断。delta 的 `from` 只给指纹，不塞旧全文。客户端上下文被压缩后必须省略 `sinceVersion`，版本号不能证明它还持有基线。`GetWorkflowState` 是唯一的图快照/差分工具；坐标与 compact 快照同用 `GetWorldAnchor`/`GetWorldSize`。

**token 预算**：`WithMaxTokens` + `WorkflowAgentScope.TokenUsageStage`（pipeline 阶段）把 `AgentTurnCompleted.Usage` 与 `AgentUsageReported` 都累加进 `Input/Output/TotalTokens`；`ResetTokenUsage` 清账。流式路径的用量是独立事件，不累加它就等于流式回合不花钱。子 scope 经 `WorkflowAgentScope.ShareTokenUsageWith` 共用同一 `TokenCounter`，`CheckInvocation` 沿 `TokenBudgetParent` 检查每一层的 `MaxTokens`；`ResetTokenUsage` 清整棵树的账。

**定位/居中**：`LocateNode` / `LocateSlot` / `LocateLink` 走 Core 的 `WorkflowNavigationEx`，只读、不改缩放；没有挂 surface navigator 时返回错误。它们在 `BuildToolRegistrations` 中注册为 `AgentActionCategory.Read` / `BudgetBucket.Read`。

**`ValidateWorkflow` 现在查环**：可见链接建邻接表做 DFS 着色，每条回边报一次 `error`；SlotEnumerator 没有 selector 时报 `warn`（它此时根本没有端口）。结构检查之后还会遍历 `WorkflowValidation.Snapshot()`（`Agent/Workflow/Validation/WorkflowValidation.cs`，扩展层，不在 Core）：宿主程序集用 `IWorkflowTreeValidator` 注册的领域校验器各贡献记录，每条带 `validator` 与可选 `code`；单个校验器抛错只记一条 `warn`，不带走整次调用。

**大结果的分页/摘要**：`ListConnections(nodeIndex, direction, offset, maxLinks)` 无参数时仍返回原来的裸数组；带筛选或分页时返回 `{total, returned, truncated, nextOffset, links}`。`PreviewLayout` / `ArrangeLayout` 新增 `summaryOnly`（省略 placements）、`changedOnly`（只回 `moved`）与 `maxPlacements`，结果额外带 `changedCount` / `totalPlacements` / `placementsReturned` / `placementsTruncated`；整图 `summaryOnly` 因此不再撞结果上限。

**释放**：`WorkflowAgentScope : IAsyncDisposable` 取消并等待子代理、回收子 scope 并拆 MCP 连接；`McpScope` 现在明确声明 `IAsyncDisposable`（方法本来就有）。`AgentTranscript.ToJson/Restore` 持久化的是**显示记录**，不是模型的会话；要续对话仍需持久化框架的 AgentSession。

## 四、四条承重的不变量

1. **工具只从 provider 出，不从 `ChatOptions.Tools` 出。** 理由见上（并集不去重）。
2. **每个 scope 一个 `WorkflowAgentToolkit`、一个 `ToolPipeline`、一个 `WorkflowAgentContextProvider`。** 工具计数与状态都在 toolkit 实例上，但**计数不再是三个裸字段**：每个 toolkit 持一个 `ToolCallLedger`（`WorkflowAgentToolkit._ledger`），根 scope 的账本 `Outer == null`，被 spawn 出来的子 scope 经 `WorkflowAgentScope.ParentLedger` 接到父的账本上。换实例 = 换账本；**没有父子关系时账本的每个成员逐字退化成那三个计数器**，这是既有预算测试仍然有意义的前提。`WorkflowAgentScope.CreateToolkit()` 是 `_toolkit ??= new(this, ParentLedger)`，`CreateTools` 每次调用**新建工具列表**但复用同一个账本。这与 `ProvideTools()`（一次快照）的区别写在 `skills/veloxdev-drive-workflow-with-ai/SKILL.md` 的「`ProvideTools()` still exists, but it is a one-shot snapshot」那段。详见 `sub-agents.md` §二。
   **每个工具调用还有树级的一道门**：`ToolGate` 由树本身（`ConditionalWeakTable`）持有，跨 scope 共享；`Read`/`Interact` 共享、`Edit`/`Execute` 独占（只豁免 `WaitSubAgents`）。多 scope 同树的读写因此不会交错，读与读可以并行。
3. **提示词按三个时钟切成三份，各有各的载体。** 混起来就会得到一个每轮重建 870 KB、或者永远过期的提示词。

| 内容 | 变化时钟 | 载体 | 缓存键 |
|---|---|---|---|
| 静态骨架（行为约束、参考文档、类型清单、安全策略） | 构造后从不 | 宿主 `ChatOptions.Instructions` | 构造期一次 |
| **能力包络**（闸门 / 关掉的工具 / 预算 / 选中集 / 挡位漂移 / 类型差量） | 配置变更 + 预算用量档 + 选中集变化 | provider 的 `AIContext.Instructions`（框架**追加**在骨架之后，逐字 `"骨架\n"` 前缀稳定） | `ContextKey` = `Version` + 选中集 revision + 用量档 |
| 预算消耗 | 每轮 | 包络内，**分档**：仅 ≥ 上限 80% 时出现，20% 一档 | 靠分档自然稳定 —— 整个预算生命周期最多变 2 次 |

**骨架收据**（`_skeletonReceipt`）是「不说两遍」的机制：骨架渲染时记下它写了什么快照，包络只补漂移的那几段，并用「取代上文」措辞。骨架从没被渲染过时，包络全量输出。**代价**：它假定「渲染出来的骨架就是交给模型的那份」—— 拿去当预览/日志渲染会让包络以为已经说过。

**图状态刻意不进包络**：渐进披露，模型自己 `ListNodes`。

4. **一片提示文本只有一个主人，第二个到场的人让位。** 静态骨架与技能子系统都能渲染嵌入语料：`ProvideProgressiveContextPrompt()` 在 `Skills == null` 时把语料拼进骨架，而 `SkillAgentContextProvider` 本也读 `BuildEmbeddedBlock`。同一个 scope 两样都做 ⇒ 每篇技能文档进两次。解法是让**后接的一方**知情：`WorkflowAgentScope` 用 `_embeddedSkillsFrozenIntoPrompt`（sticky，一旦有骨架带着语料出门就置位）把事实传给 `SkillScope.CreateContextProvider(..., embeddedCorpusDelivered:)`，provider 于是改贡献 `SkillScope.BuildWithdrawnBlock`（**当前停用的嵌入技能名单**）而不是正文。骨架冻住的是当时的启用状态，`SetEnabled(name, false)` 若不发声就成了静默空操作。**正确的宿主顺序是先 `WithSkills` 再取骨架**（`AgentHelper.cs` 即是），语料归子系统，差量机制闲置。

  这条是 §四.3 表格的必然推论：骨架住在宿主的 `ChatOptions.Instructions` 里，构造后**撤不回**。同一推理也适用于「技能/MCP 清单不进包络」—— 那两片各有 provider，第三个说话的人就是重复。

**随包的提示词只有英文一份。** 骨架、能力包络、选中段、安全语料、技能语料、子代理与技能广告都用英文；`WithPromptLanguage` 只影响客户类型说明的渲染语言与注册表键，不切换任何随包文本；说明文字的中文回退见 `memory/modules/AI/architecture.md` §二。

---

### 四之五、权限模式：**唯一一道能够着 MCP 与技能工具的门**

只有 `ToolPipeline` 的两个钩子跑在**调用包装器**里，而它被每个切片共享 ——
`AllowNodeExecution` / `IsGenericCommandAllowed` 是**工具体内的 if**，MCP 与技能来源的工具根本穿不过去。
新的权限判定故意落在这两个钩子上（`Refuse` 判 Deny、`Confirm` 判 Ask），并且**两道各自都正确** —— 只拆一道，行为仍然对（实测过）。同一次调用只评估一次策略：`WorkflowAgentToolkit.EvaluateOnce` 以 `ToolInvocation` 引用缓存判定，两个钩子读到同一份结果；确认缓存按命名空间隔离，闸门用 `gate:<key>`，`RequestConfirmation` 工具用 `request:<key>`，模型选的 key 不能预批准闸门。

三条不变量：

1. **`deny` 压得住 `allow`，也压得住 `Bypass`** —— 所以 Bypass 不是「关掉安全系统」。它关掉的是提问与三道**调用数**上限；token 上限与 deny 规则都照常。
2. **`Plan` 的拒绝与 deny 同级**，`allow` 规则开不了它（否则「我做方案时什么都不变」这个承诺就被一条规则偷偷破了）。
3. **「哪一模式允许什么」只住在提示词里** —— `[Description]` 是静态字符串，跟不上运行期可改的模式；与挡位相关的说明只能**让位**。

拒绝文案必须**点名模式与出口**（`WorkflowAgentScope.DescribePermissionRefusal`）。上一代只说「宿主侧设置」，
于是模型只能告诉用户「我做不到」—— 而用户手上没有任何可按的东西。

**宿主侧的运行期开关**：`WorkflowAgentScope.SetPermissionMode`（返回「有没有动」）
是唯一入口，`WithPermissionMode` 只用于构造期。七家 demo 把它接到侧栏一个下拉上，把手是
`AgentHelper.Scope`（`ProvideAgent` 末尾赋值）—— 没有它就只能重建 agent 才改得动模式。
门逐调用读策略，所以切换对**下一次工具调用**就生效，提示词下一轮跟上。

**移植这个下拉时唯一会咬人的一处**：初值必须在**每次换树时重取**。Select / Load 换来的是新树、新 helper
（模式回到它自己的默认值），而控件还留着上一个值 —— 界面于是在撒谎。七家的换树路径各走各的：
Avalonia / WPF / WinUI 是 `InitializeNetworkDemo` 加文件载入那一支，Blazor 是 `SubscribeSession`，
MAUI 是 `AttachSession`，Jalium 是 `SubscribeTree`，WinForms 是 `LoadDemo`。
摆放位置七家统一为「运行控制之前」—— 只有 Avalonia 有小地图开关可作锚点，别家没有。

---

## 四点六、服务注入（Agent 侧）

Agent 的可选 seam 从树绑定的 graph scope 解析，入口是 `AgentServiceLookup.For(tree)`：先试 `tree as IGraphServiceHost`，未实现时改用 `tree.GetHelper() as IGraphServiceHost`；未绑定容器返回空，一切退回 fluent 配置。

| 事 | 归谁 |
| --- | --- |
| 工具提供者、校验器、管线阶段、技能来源、定位器类 seam | Graph；首次建 toolkit / 提示词 / Pipeline 时解析并缓存 |
| 会话消息转发 | `AgentSessionRouter`（每 scope 一个）在首次 `Pipeline` / `Tools` 时解析 observer / interceptor / store / audit；`AgentPipelineAgent` 在每轮 `RunCore*` 用 `Push(context)` 把 `AgentSessionContext` 放进 AsyncLocal，**不建 per-session DI scope** |
| 工具调用拦截 | `ToolPipeline.SessionRouter` 由 `WorkflowAgentToolkit.Tools` 挂上；`TrackedAIFunction` 在实际调用前后调 `BeforeToolAsync` / `AfterToolAsync`（参数、结果、拦截器都在这里） |
| LLM 请求/响应 | `AgentInterceptingChatClient`（`WithAgentSession` / `CreateAgent` 才包）；`IAgentChatInterceptor`、`IAgentModelSelector` 在 `IChatClient` 边界运行。宿主没自带 `FunctionInvokingChatClient` 时，`CreateAgent` 用 `scope.MaxToolIterationsPerRequest`（默认 128）构造循环 |
| 会话 fork / 输入排队 | `AIAgent.ForkSessionAsync` 走 MAF 序列化/反序列化；`AgentMessageQueue` 串行化 run 与消息，执行中收到的消息排队，fork 用 `EnqueueOperationAsync` 排在同一条流里 |
| Agent 启动的编译运行 | `WorkflowRunContext.Create(Tree)` 建 run scope，`CompiledRun` 持有并释放 |
| 会话轮次 | 不是 workflow run；不为每轮新建 Runtime/Compile scope |

细节、优先级与坑见 `dependency-injection.md`；与 MAF 官方实现的边界见 `maf-official.md`。

## 五、入口：我要改 X，先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 工具清单 / 分类 / 某个工具的 JSON 形状 | `Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs` 的 `BuildToolRegistrations`；单一目录在 `Agent/Tools/AgentToolRegistry.cs`，名称编码在 `Agent/Tools/AgentToolNameEncoding.cs` |
| 哪些工具算「只读」、脏标记怎么落 | 每个工具的 `AgentToolDescriptor.BudgetBucket`（在 `WorkflowAgentToolkit.BuildToolRegistrations` 等工厂里设置）+ `Agent/Tools/AgentToolRegistry.cs` + `AccountAsync` / `AccountingStage`（标脏见 §三 第 7 步） |
| 结果规模（分页、截断信封、全局字符上限、文件通道） | `WorkflowAgentToolkit` 各工具的 `max*` 参数 + `CappedJson`；全局那道在 `TrackedAIFunction.CapResult` / `ToolPipeline.MaxResultChars`（scope：`WithMaxToolResultChars`）；大文档走 `SaveWorkflowToFile` / `LoadWorkflowFromFile` + `WorkflowFileSandbox` |
| 低成本读图 / 差分状态 | `GetWorkflowState`（`WorkflowStateTracker.GetWorkflowState` + `Agent/Workflow/State/WorkflowStateProjector.cs`） |
| 运行结果分页 | `GetCompiledRunStatus(handle, maxDataChars, dataOffset)`；`data` 截断信封里的 `chunk` 是 canonical JSON 文本 |
| 大值分页读 | `ReadComponentProperty` + `WorkflowValueHash`（同一 FNV-1a-64 指纹；`GetNodeDetail` 的 `maxValueChars` 默认 256） |
| 并发（多 scope 同树） | `WorkflowAgentScope.TreeGate`（`ToolGate`）+ `TrackedAIFunction` 的取门分支（共享/独占） |
| 图的保存/恢复 | `SerializeWorkflow` / `LoadWorkflow`、`SaveWorkflowToFile` / `LoadWorkflowFromFile`（`WithWorkflowDirectory` + `WorkflowFileSandbox` + `WithWorkflowFileMaxBytes`）、`WorkflowAgentScope.WithWorkflowLoader` / `TreeChanged` |
| token 账 | `WorkflowAgentScope.WithMaxTokens` / `TokenUsageStage` / `ResetTokenUsage`；事件在 `Agent/Pipelines/Events/AgentEvent.cs` |
| 工具预算（三档、拒绝文案、重置流程） | `WorkflowAgentToolkit.CheckInvocation`、`AccountAsync`、`ResetToolCallLimit`、`BudgetRefusal` 的根/子分叉、`Agent/Workflow/Functions/ToolCallLedger.cs`（树共享的那口锅）。**上限本身**由 `WithMax{Tool,Read,Write}ToolCalls` 设，三个都 `BumpVersion()` —— 门（`CheckInvocation`）读的是实时属性，包络读的是缓存文本，不 bump 就会让模型读到一个不被执行的上限。**`Bypass` 是门的例外**：三道次数上限跳过、账也不记（`AccountAsync`），包络（`AppendBudgets`）相应改说「Bypass 模式下不生效」——文案与门必须同源，否则模型会围着一堵不存在的墙规划 |
| 子代理（派发 / 窄化 / 任意深度为什么终止） | `Agent/SubAgents/`（见 `sub-agents.md`） |
| 提示词（行为约束、失败处理、渐进模式） | `Agent/Workflow/Scope/WorkflowAgentScope.Main.cs` 的 `ProvideProgressiveContextPrompt`、`BuildFailureHandlingProtocol` |
| 模式与规则注入什么 | `WorkflowAgentScope.BuildInteractionSafetyPrompt`（先 `Shared.md`、再 `{mode}.md`、最后宿主覆盖，自己再画真值表）+ `Resources/Workflow/en/Safety/*.md` |
| 每轮渲染的指令与工具 | `Agent/Workflow/WorkflowAgentContextProvider.cs` 的 `BuildContext`；指令是**能力包络**，不是 `null` —— 见 §四.3 |
| 待办清单 / 运行模式 / 上下文压缩 | 三个都是**框架自带的 provider**，本模块只负责挂上去 —— 见 `native-capabilities.md` |
| 每轮都用哪些 provider、按什么顺序 | `WorkflowAgentScope.CreateContextProviders()`；工具只从这里出，不走 `ChatOptions.Tools` |
| 树快照与 diff | `Agent/Workflow/WorkflowStateTracker.cs` |
| 属性补丁的拒绝白名单 | Core 的 `AgentPropertyPatcher` + `Agent/Workflow/Functions/Patching/WorkflowPropertyPatchPolicy.cs` |
| 事件与 transcript 的形状 | `Agent/Pipelines/`（见 `pipelines.md`） |
| 技能发现 / 文件布局 / frontmatter | `Agent/Skills/`（见 `skills.md`） |
| MCP 装载 / 自服务挡位 / 状态 | `Agent/MCP/`（见 `mcp.md`） |
| 宿主可绑定的面板对象 | `Agent/Dashboard/`（见 `dashboard.md`） |

---

## 六、代码与注释不一致 / 零调用者的面

**`Agent/AgentEmbeddedResources.cs` 的 Scripts / 单文件读取 API 不存在**（`Resources/{system}/Scripts/` 目录也不存在）。活着的入口是 `ReadAllReferences` / `ReadAllSkills` / `ReadSkill` / `ListSkills` 与 `ReadSafety`。

| 成员 | 位置 | 状态 |
|---|---|---|
| `ProvideAllContexts` | `WorkflowAgentScope.ProvideAllContexts` 的两个重载 | **仓库内零外部调用者**（无参重载只转发给有参重载）。是给宿主的另一档提示模式，宿主样例走的是渐进模式（`AgentHelper.cs` 调 `ProvideProgressiveContextPrompt`）。**它和渐进模式一样会写骨架收据**，所以两档都算「骨架已交付」 |
| `BuildDynamicInstructions()` | `WorkflowAgentScope.BuildDynamicInstructions` | 渲染**能力包络**（闸门 / 被关掉的工具 / 调用预算的分档用量 / 相对骨架的漂移段）。按 `ContextKey` 缓存，空闲轮零分配；**绝不调用** `ProvideProgressiveContextPrompt`（骨架一次 870 KB、是框架每轮基线的 19 倍，见 `RenderEnvelope` 上方那段注释） |
| `WorkflowToolCategory.Layout`（`1<<5`） | `Agent/Workflow/Functions/WorkflowToolCategory.cs` | 下挂 `GetLayoutInfo` / `PreviewLayout` / `ArrangeLayout`；三者都走 `Tree.Arrange`，因此使用树 helper 上注册的 `IWorkflowLayoutSolver`（自定义 solver 也覆盖）。`PreviewLayout` 用 `DryRun`，`ArrangeLayout` 由 applier 一次性写入 |
| `WorkflowToolCategory.Composite`（`1<<8`） | 同上 | 保留位，**没有工具注册**（与 `CreateAllTools` 的「No composite/bundled tools」注释一致） |
| `GetComponentContext` | `WorkflowAgentToolkit.GetComponentContext` | 按目录条目的 `Kind` 分流：`Kind == DataType` ⇒ `GetDataContext`，否则 Class 形状，与 `ProvideFrameworkDataContext` / `WithData` 的渲染一致。**Class 表比 Data 表少一档**：只列 `IsPromotedField` / `HasVeloxProperty` / `IsSlotEnumerator` / `IsSingleSlot` 四种成员，`Fields` 目录不读，声明成**字段**的成员不出现。守卫 `Agent/Workflow/Functions/ComponentContextDiscoveryTests.cs` |
| `AgentContextTreeRenderer.Class` | `Agent/Workflow/AgentContextTreeRenderer.cs` 的 `Class` | 提升出来的属性只列一次：目录给提升条目同时打了 `IsPromotedField` 与 `HasVeloxProperty`（生成器 `AIContextModel.cs` 的 `BuildPromotedProperty`），所以第二趟（带标注的属性）排除 `IsPromotedField`。反射那条本来就只列一次 —— 生成出来的属性不带 `[VeloxProperty]`。`[AgentContext] + [VeloxProperty]` 是每个 demo 节点写设置项的写法 |

**语料按模式切，没有「挡位」这个概念**：
`Resources/Workflow/en/Safety/` 下是 `Shared.md` 加一组**同名于模式**的文件（`Plan`/`Manual`/`AutoEdit`/`Auto`/`Bypass`）。
`BuildInteractionSafetyPrompt` 先读 `Shared.md`（跨模式不变的那一半：宿主边界、选择器约束），再读 `{mode}.md`，
最后**追加**宿主用 `WithModePrompt(mode, text)` 加的规则（`WorkflowAgentScope.BuildInteractionSafetyPrompt`；它不替换随包的 Shared/mode 语料），然后**自己再画一张真值表**（模式 × 五个动作类别）与宿主规则清单。

**新增一个模式要同时改几处**：`AgentPermissionMode` 枚举、`AgentPermissionPolicy.ModeDefault` 的矩阵、
两份语料同名文件、`AgentPermissionPolicyTests.TheMatrix_...` 里那张写死的表。
`Shared.md` 里那条**宿主边界**：**被禁的是绕过那条路**（能执行命令的节点、另一个恰好做得到的工具、磨用户直到同意），**不是「问」本身**；`SetMcpServerArguments` 是正规路径。守卫 `CapabilityEnvelopeTests.TheSharedPolicy_CarriesTheHostBoundaries` 同时钉「点名了正规路径（`SetMcpServerArguments`）」「被禁的是 going around」，并断言 **Plan 也带它** —— 模式只限制能跑什么，从不放宽边界。

`Resources/` 的加载只剩 `Skills/`、`References/` 与 `Safety/`；加一个 `Scripts/` 目录不会被加载（读取它的 API 不存在）。`Safety/` 下的文件名按 `mode.ToString()` 拼，名字不对应枚举值的文件不会有任何效果。

---

## 七、平台差异

**本模块没有平台差异轴。** `netstandard2.0;net10.0;net11.0`（`VeloxDev.Extensions.Agent.csproj` 的 `<TargetFrameworks>`），只依赖 `SynchronizationContext` 抽象，七家 GUI 一视同仁。

平台差异出现在**宿主接线**上：各家 demo 自己决定把 agent 面板、MCP 状态面板挂在哪、用什么对话框实现 `RequestSelection` / `RequestConfirmation`。要照抄接线方式看 `Examples/Workflow/Avalonia/Demo/Views/Workflow/WorkflowView.axaml.cs`、`Examples/Workflow/Blazor/Demo/Demo/Components/Pages/Workflow.razor.cs`、`Examples/Workflow/Jalium/Demo/MainWindow.cs` 三家。平台侧的通用陷阱见 `memory/modules/TransitionSystem/adapters/<平台>.md` 与 `memory/modules/WorkflowSystem/adapters/<平台>.md`，此处不重复。

---

## 八、附：序列化（引擎与通用面都在 Core，本项目只剩两个领域封装）

**本项目里没有序列化 facade**：`ComponentModelEx.cs` 在
`Src/Core/VeloxDev.Core/Serialization/ViewModelSerializer.cs`，命名空间 `VeloxDev.MVVM.Serialization`
并入 **`VeloxDev.Serialization`**，类型名 `ViewModelSerializer`。扩展方法名不变，调用点只需改
`using`。
详见 [`Serialization/architecture.md`](../Serialization/architecture.md)。

**留在这里的是 `CheckpointEx.cs` 与 `CompiledGraphEx.cs`**（同命名空间），它们是**工作流领域**对通用面的
预设，不是通用 API 的一部分。本项目**没有 Newtonsoft 依赖**。

**通用面的公开形状**：`Serialize<T>` / `TryDeserialize<T>` / `Deserialize<T>` 一族（同步 / 异步 / 流 /
字节 / `TextWriter`），全部 `where T : INotifyPropertyChanged`。它是所有 demo 存/读工作流走的那条路
（`TreeViewModel.cs` 的 `this.Serialize()`）。**流式入口是真流式**（内存有界），另有
同步的 `SerializeToStream` / `DeserializeFromStream` 一族。

**`SerializationOptions` 只剩 `WithIndented` / `WithCompact`（`VeloxJsonFormat`）与
`WithExcludedPropertyTypes`**（`CompiledGraphEx` 用它把节点引用挡在快照外）。

**同一命名空间下还有两个「物理在本项目、语义属于别的模块」的文件**：`CompiledGraphEx.cs`
（编译图存/读，见 [`WorkflowSystem/compiler-execution.md`](../WorkflowSystem/compiler-execution.md) §八）
与 `CheckpointEx.cs`（运行检查点存/读 + `FileCheckpointStore`，见同文件 §十一）。

### 八·一、闭世界：什么类型能进文档

**一个类型能进文档，当且仅当生成器为它编出了读写器**。收录条件是：它是四个组件接口之一的实现、
或带 `[WorkflowBuilder.*]`、或带 `[VeloxProperty]` 字段、或带 `[Archivable]`（**非 ViewModel 的普通
文档类型用它自报家门**，`ExecutionCheckpoint` 就是），或者能从这些类型出发沿**成员的声明类型**走到。
「能走到」比声明本身宽：派生类向下展开、字典的键、根形状开放泛型上的类型参数约束
（详见 `memory/modules/Serialization/architecture.md` §一）。
`[Archivable(typeof(T))]` 还能把走不到的类型点名收进来；进了闭世界之后，哪些成员进文档由
`[Archive(ArchiveOptions)]` 按成员放行/改名/排除 —— 两者都见 `memory/modules/Serialization/`。
生成器走整编译遍历而不是特性触发集：组件的身份是「实现了哪个接口」，特性触发表达不了。

**代价是真的**：一个没被标注、又没有成员声明它的普通 POCO 进不了文档 —— 写它会抛
`MissingWriter`（错误信息直接写着为什么）。这不是 bug，是这套东西能裁剪的前提。

**两条契约由此而来**（都在 `memory/modules/AI/architecture.md` §七 记着，这里只给结论）：
- 组件接口是**另一个生成器**加上去的，所以收录认的是作者写下的 `[WorkflowBuilder.*]` 特性，不是最终接口。
- 泛型类型（`SlotEnumerator<T>` 这类）只有**封闭实例**才有条目，而条目由**见过那个组合的那一边**发出。

### 八·二、逐字节兼容

新引擎的输出与旧 Newtonsoft 引擎**逐字节相同**，这是硬要求（用户机器上已有存档）。冻结在
`Src/Test/Unit/Extensions/VeloxDev.Extensions.Test/Serialization/Golden/` 的文档是契约，由
`VeloxJsonSerializerTests` 逐字节比对。**成员顺序是最难的一条**，量出来的规则是：

> 手写的可写属性按声明顺序在前，`[VeloxProperty]` 提升出来的属性按字段顺序在后。

`SerializationOrderTests` 对若干代表形状（含 `SlotEnumerator<TSlot>` 这种混合的）钉住它。**改生成器的
成员收录顺序会直接打翻这条**，改之前先看那份测试。

### 八·三、读入侧只有两处按名字找类型（实测确认消不掉）

`SlotEnumerator` 的选择器类型走的是**目录查询**（`AgentTypeResolver.ResolveType`，实测换过去全绿）。
另外两处**实测过**换不掉，注释里写着实测结果：

| 处 | 换过去会怎样 |
|---|---|
| `CompileKeyNormalizer` 的路由键 | Extension 的编译图序列化测试当场红，症状 `Branch 'Low' has no downstream node` —— 键停在 `long`，动态分支谁都不匹配 |
| `TransitionProperty.FindIndexer` 的索引器属性 | `Expression must be writeable (Parameter 'left')` —— 写路径是 `Expression.Assign(<成员访问>, value)`，方法调用不是可赋值的左值 |

两处都是「宿主在运行期选定的类型、编译单元里没有任何地方提到它」，所以目录收录不到。**代价写在各自的
注释里**：宿主必须自己保住那些类型的元数据。

**⚠ 一个可写属性会被写出去，包括委托。** 新引擎同样只看「能不能写」：一个
`public Action<T>? Hook { get; set; }` 写出去没问题，**读回来时构造委托会抛**。运行期状态用
`{ get; private set; }`，需要外部可设就用**方法**而不是属性（实测：`ControllerViewModel`
加了这样的钩子，编译图快照测试当场红）。

### 八·四、嵌在容器里的容器：写得出、读不回

**写侧对容器是按形状递归的**（`VeloxJsonSerializer.WriteValue` 的 `IDictionary` / `IEnumerable` 两条
分支），所以任何嵌套都写得出去。**读侧没有这条分支**：一个成员自己那层容器由该成员的生成 reader 就地填
（`VeloxJsonCodeWriter.ReadMember` 发 `ReadArray` / `ReadMap`），再往里一层就没有「就地」了 ——
`ReadValue` 落到 `ReadObjectValue`，而容器类型不会有生成条目，于是抛
`'…' has no registered JSON reader`。

**症状是「带连接的树存下来读不回去」**：`ITreeComponent.LinksMap` 是
`Dictionary<ISlotComponent, Dictionary<ISlotComponent, ILinkComponent>>`
（`WorkflowTreeEx` 那一片都在读写它）。`TryDeserialize` 会把这个异常吞成 `false`，所以七个 demo 的
「加载工作流」看起来只是按钮没反应。**框架树和 demo 树同病** —— 两边生成的是同一句
`ReadMap(reader, map, typeof(…ISlotComponent), typeof(Dictionary<…>), interfaceKeys: true)`。

**修法：登记构造，不登记 reader。** 生成器为它见过的每个嵌容器组合发一句
`VeloxJsonRegistry.RegisterContainerFactory(typeof(闭容器), () => new …())`；读侧 `ReadValue` 命中就先造实例、
再按声明类型推形状递归读（`ReadValue` 里那一段 + 私有 `ReadContainer`）。形状规则因此只有一处，
和写侧同源。

**不能用反射造**：`Activator.CreateInstance(Type)` / `MakeGenericType` 正是这套东西要躲开的 ——
同一条理由让 `ReadValue` 连顶层数组入口都不给（`Array.CreateInstance` 是 `RequiresDynamicCode`）。
生成器侧落点：`VeloxJsonModelBuilder.CollectNestedContainers`（起点是成员的 `ElementType`，**不是**
`DeclaredType` —— 外面那层由成员自己读）、`IsContainerReadable`（序列只在 `List<T>` 顶得住时才登记，
`HashSet` / `Queue` / `Stack` 不是 `IList`，声明处本来就跳过）、`VeloxJsonCodeWriter.ContainerFactory`
（接口类型落到 `Dictionary<K,V>` / `List<T>`）。

**守卫只有两处，`Golden/tree.json` 不守这条**（那棵树是 `SerializationGoldenTests.BuildTree` 建的，
**没有连接**，`LinksMap` 恰好是 `{}`）：`Serialization/DemoTreeRoundTripTests.cs` 几条
（空树 / 单节点 / 带连接）与 `Agent/Workflow/Functions/WorkflowSerializationTests.cs` 的
`TreeWithAConnection_RoundTripsItsLinksMap`。改容器的写读两侧之前先看它们。

**一个连带依赖**：接口键的 map 靠 `reader.ResolveReference(int.Parse(成员名))` 解键，所以键对象必须
**先于**这张 map 被登记 —— 文档里 `Nodes` 排在 `LinksMap` 前面才成立；成员顺序反过来会静默丢条目
（`ReadMap` 里 `key is null → SkipValue`）。

**`VeloxJsonRegistry` / `ReadValue` 那半边在源码里、两种配置都生效；但工厂是生成代码**，而 Release 走的是 NuGet 包（`VeloxDev.Core.csproj` 的 `<Version>` 与
`VeloxDev.Extensions.Test.csproj` 的生成器 `PackageReference` 必须同版）—— 不升包，Release 下带连接的树仍然读不回来。
哪几处要一起升见 [`VeloxDev.Core.Generator/extension.md`](../VeloxDev.Core.Generator/extension.md) §四。

## 投递失败与并发

- **MCP 同名加载只有一个 host**：`LoadAsync` 在 `_loadedToolsLock` 内先查后插，败者 `DisposeAsync` 后返回赢家的工具；否则被覆盖的 stdio 子进程/连接永久泄漏（`McpScopeConcurrencyTests.TwoConcurrentLoadsOfOneName_ReleaseTheLosingConnectionOnce`）。`SetServerEnabled` 在任何 UI 投递之前推进 `_version`，投递失败只走 `ServerError`，不影响版本（`DisablingAServerOnAShutdownDispatcher_AdvancesVersionAndDropsTheTool`）。
- **管线不丢批、阶段表是快照**：`TextPipeline` 在 dispatch 成功后才清 `_pending`（`PipelineConcurrencyTests.AFailedTextDispatch_KeepsTheBatchForTheNextBoundary`）；`AgentPipeline._stages` 是 volatile 数组，`Stages` 返回不可变快照（`AnEnumeratorOverStages_SurvivesAnAppendedStage`）。
- **WorkflowStateTracker 的基线读改写过 `_sync`**，`Version` 用 `Volatile.Read`（`ConcurrentChangeReads_SerialiseSoExactlyOneReturnsFull`）。
- **SkillScope 的 `RunOnUI` 返回 bool**：`Send` 失败不提交 `_discovered`/`_owners`/版本（`RefreshingOnAShutdownDispatcher_DoesNotThrowOrCommit`）。
