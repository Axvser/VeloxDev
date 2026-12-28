# VeloxDev.Extensions.Agent — 架构

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/`（`AgentEx.cs`；`Agent/` 下 `Workflow/`、`Sessions/`、`Pipelines/`、`Tools/`、`Safety/`、`Skills/`、`MCP/`、`SubAgents/`、`Media/`、`Dashboard/`、`Configuration/`；`Compat/`）。
> 依赖：`Src/Core/VeloxDev.Core/AI/`（命名空间 `VeloxDev.AI`）。本模块是它的调用方，Core 不引用本模块。外部包版本以 `VeloxDev.Extensions.Agent.csproj` 为准；`Microsoft.Agents.AI.Compaction` 命名空间带 `[Experimental("MAAI001")]`，见 [native-capabilities.md](native-capabilities.md)。
> 宿主样例：`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs`。测试：`Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/`。

---

## 一、这个模块是什么，不解决什么

**是什么。** 把一棵工作流树（`ITreeComponent`）包成 MAF agent 可读可写、受宿主节制的工具面：

1. **统一工具目录与追踪包装** —— 内置、`SetTools` 注册、技能、MCP 与子代理工具汇入 `WorkflowAgentScope.BuildToolRegistry` 产生的 `AgentToolRegistry`（`Agent/Tools/AgentToolRegistry.cs`）；每条 `AgentToolRegistration` 带 `AgentToolDescriptor`（权限位、预算桶、来源、是否取树门、开关/类别豁免）。`SelectTools` 把选中的工具包成 `Agent/TrackedAIFunction.cs` 的 `TrackedAIFunction`，编组、门禁、预算、回调与标脏集中在一处。
2. **上下文渲染** —— 每轮渲染选中节点、输出语言、自定义工具提示、授权权限块（`## Authorized Permissions`）、宿主技能、MCP 清单与子代理简报；各 provider 按自己的版本缓存。
3. **可独立使用的子系统** —— Skills、MCP、SubAgents、Dashboard（宿主只读面板投影）。

**不解决什么：**

| 不在本模块内 | 实际归谁 |
|---|---|
| 命令发现、参数绑定、属性读写、类型解析 | `Src/Core/VeloxDev.Core/AI/`（`AgentCommandDiscoverer` / `AgentCommandExecutor` / `AgentPropertyPatcher` / `AgentJsonConverter` / `AgentTypeResolver`）；本模块的 `AgentObjectToolkit` 与 `WorkflowAgentToolkit` 调用它们，工作流特有的是 `WorkflowPropertyPatchPolicy` |
| undo/redo 栈 | Core。每个操作是单个组件命令步骤，不另加复合工具 |
| 对话历史 / 会话状态 | `Microsoft.Agents.AI` 的 `AgentSession`；`AgentTranscript` 只是显示记录，见 `pipelines.md` |
| 模型调用与 tool-calling 循环 | `Microsoft.Agents.AI` |
| 面板控件 | 模块只发可绑定的 `[VeloxProperty] partial` 对象；控件在宿主（如 `Examples/Workflow/Avalonia/Demo/Views/Workflow/WorkflowView.axaml` 的 `McpStatusPanel`、`Examples/Workflow/Blazor/Demo/Demo/Components/Pages/Workflow.razor.cs` 的 `McpStatus`、`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs`） |

**本模块自己叠加的**：工具预算（三档 + 逃生舱，账本树共享，见 `sub-agents.md` §二）、整段调用编组到 `SynchronizationContext`、事件管线、技能 / MCP / 子代理 / 媒体子系统、被禁用工具的闸门。

---

## 二、分层与依赖方向

```
宿主 / demo / CLI
  │  tree.AsAgentScope()                         AgentEx.cs
  ▼
WorkflowAgentScope                               Agent/Workflow/Scope/WorkflowAgentScope.*.cs
  │  配置 facade：Version / 语言 / 预算 / 开关 / 子系统 / 工具注册
  ├─ ToolRegistry ──► AgentToolRegistry           (单一工具目录)
  │                      ├─ WorkflowAgentToolkit.BuildToolRegistrations()   内置 + 自定义
  │                      ├─ SkillAgentToolkit.BuildRegistrations()          技能工具
  │                      ├─ SubAgentAgentToolkit.BuildRegistrations()       子代理工具
  │                      └─ McpAgentToolkit.BuildAllRegistrations()         管理 + 服务器工具
  ├─ CreateToolkit() ──► WorkflowAgentToolkit     每 scope 一个
  │                        ├─ CreateTools()       过滤开关，给模型
  │                        ├─ CreateAllTools()    不过滤开关，给面板/子代理授权
  │                        ├─ Tools(ToolPipeline) 每 scope 一个；共享给各子系统
  │                        └─ Ledger(ToolCallLedger) 子 scope 经 ParentLedger 接父账本
  ├─ Pipeline ──► TextPipeline ► SharedTools ► CreateAccountingStage() ► TokenUsageStage ► 图 scope 阶段
  │                                                        （见 pipelines.md）
  ├─ CreateContextProviders() ──► [Compaction?, self, Skills?, MCP?, SubAgents?, Todo?, AgentMode?, 宿主工厂…, 图 scope 工厂…, UserContext?]
  │                                   │  固定顺序，与宿主 Set* 先后无关
  │                                   ▼ 每轮渲染；未变时返回同一实例
  │                             AIContext{Instructions, Tools}
  ├─ CreateAgent() ──► IAgentFactory 或 AsAIAgent；宿主未自带循环时套 FunctionInvokingChatClient(scope.MaxToolIterationsPerRequest)
  ▼
MAF agent ──► 模型 ──► 工具调用
  ▼
TrackedAIFunction ──► SessionRouter.BeforeToolAsync ──► ToolPipeline.Refuse / Confirm
                   └─► 编组到 SynchronizationContext 上跑工具体
                         ├─► 工具体 finally ──► ToolPipeline.AfterExecution ──► MarkTreeDirty
                         └─► AgentToolCallCompleted ──► AccountingStage ──► AccountAsync
                                                      └─► TextPipeline / ToolPipeline ──► AgentTranscript
```

**方向约束：**

- `WorkflowAgentContextProvider` 的类注释写明「This provider is the sole source of tools」：组合进工作流时，工作流 provider 从 `ToolRegistry` 贡献全部工具，各子系统 provider 的 `contributeTools=false`，只贡献 prompt 与状态。Agent Framework 把 provider 工具与 `ChatOptions.Tools` 并集且不按名去重，`Agent/AgentClientExtensions.cs` 的 `AsAIAgent(providers, instructions)` 因此没有 tools 参数。独立使用的 `SkillScope` / `McpScope` / `SubAgentScope` provider 仍贡献自己的工具。
- `WorkflowAgentToolkit.Tools`：每 scope 一个 `ToolPipeline`，由 `WorkflowAgentScope.SharedTools` 共享给所有 `TrackedAIFunction`；权限、预算、拦截与会计钩子读 scope 的实时值。
- `WorkflowAgentContextProvider.BuildContext` 的缓存键是 `_scope.ContextKey` 与 `_scope.ToolCatalogVersion`：`ContextKey` = `Version` 与选中集 revision（高/低 32 位）；`ToolCatalogVersion` = `Version` 与 `McpScope.Version` 混合，决定工具清单何时重建。`RefreshRunContext` 在每次模型请求前按 `ToolCatalogVersion` 更新 `ChatOptions.Tools`，并替换 Workflow 动态指令与 MCP inventory 指令块；它只按名替换本 scope 目录拥有的工具（含已摘除的工具名），保留外来工具（todo/mode、宿主 `SetContextProvider`、`UserContextAgentProvider` 等）及其顺序，重名时 scope 自己优先。`AgentSessionRouter.CreateContextAsync` 在 run 开始调用 `BeginAgentRun`。

---

## 三、一次工具调用的完整流向

1. `WorkflowAgentScope.BuildToolRegistry` 汇总工具，`AgentToolRegistry.SelectTools` 过滤并包成 `TrackedAIFunction`。每条注册的 `Function.Name` 必须等于 `Descriptor.Name`；非 `AIFunction` 的自定义/服务器工具在注册时抛 `AgentToolRegistrationException`。MCP 服务器工具用 canonical 名 `mcp__<encoded-server>__<encoded-tool>`（`AgentToolNameEncoding.ForMcp`，超长时哈希缩短），`RawName` 保留原名；非 MCP 工具不得占用 `mcp__` 前缀，重名/非法名 fail-closed。`ToolInvocation` 持有 `Descriptor` 与 `Arguments`，`Name` / `RequiredPermissions` / `Source` 是描述符投影。
2. `TrackedAIFunction` 把整段调用编组到宿主 `SynchronizationContext`（`PipelineDispatch.RunOnContextAsync`）。包装层、工具体与事件管线都不带 `ConfigureAwait(false)`；`PermissionGatedAIFunction` 走同一个 `RunOnContextAsync`。进入编组块先跑 `SessionRouter.BeforeToolAsync`：拦截器可改写参数，异常 ⇒ `Failed` 信封且 `Executed=false`。
3. 跑 `ToolPipeline.CheckRefusal`（`TrackedAIFunction.InvokeCoreInnerAsync` → `WorkflowAgentToolkit.CheckInvocation`）。拒绝不跑工具体，直接发 `AgentToolCallCompleted{Refused, Executed=false}` 并返回标准错误信封 `{"status":"error","code":…,"message":…,"details":…}`（`TrackedAIFunction.Envelope`）；不计预算、不触 `ToolCalled`。`CheckInvocation` 顺序：`BudgetBucket.None` 跳过预算 → 开关关闭 → 权限 Deny（`EvaluateOnce`）→ 根账本上限（子 scope）→ 本层 `MaxToolCalls` → 写/读分档上限 → `MaxTokens`（沿 `TokenBudgetParent` 逐层）。`ResetToolCallLimit` 的描述符带 `BudgetBucket.None`、`IgnoreToolSwitch`、`IgnoreCategoryFilter`。
4. 跑 `ToolPipeline.CheckConfirmationAsync` → `WorkflowAgentToolkit.ConfirmMutationAsync`：策略判 `Deny` 拒绝，`Allow` 放行，`Ask` 调 `ResolveConfirmationAsync`；拒绝同样按 `Refused` 上报。权限位与规则由 `AgentPermissionPolicy.Evaluate` 判定。
5. 取树门：`TakesTreeGate=false` 不取；其余 `WorkflowAgentScope.TreeGate` 按 `ToolAccess.Shared`（所需权限只在 `Observe`/`Interact` 内）或 `Exclusive` 进入；宿主只设置 `ToolPipeline.MutationGate` 时退化为全互斥。取门后仍取消 ⇒ 上报 `Cancelled, Executed=false` 并重新抛 `OperationCanceledException`；之后才发 `AgentToolCallStarted`。
6. 跑工具体。`finally` 立即调用 `ToolPipeline.NotifyAfterExecution` → `WorkflowAgentToolkit.MarkTreeDirty`，先于结果处理、`AfterTool` 与事件上报。`OperationCanceledException` 且令牌已取消 ⇒ `Cancelled, Executed=true`，上报后重抛；`AgentToolException` ⇒ `Failed, Executed=true`，返回该异常信封；未处理异常 ⇒ `Failed, code="unexpected", Executed=true`。成功先 `CapResult`，再经 `SessionRouter.AfterToolAsync`（成功路径的结果变换），最后 `ReportAsync`。
7. `AccountingStage`（`WorkflowAgentToolkit.CreateAccountingStage`）只处理 `Executed: true` 的 `AgentToolCallCompleted`：`Succeeded` / `Failed` / `Cancelled` 都记账；仅当 `Bucket != None` 才 `_ledger.Spend(bucket == Read)`（沿账本链上行），并发 `RaiseToolCalledAsync(..., Outcome)`。

**工具开关看两处同一描述符**：`SelectTools` 按 `IgnoreToolSwitch` 与 `IsToolEnabled(Name)` 过滤可见工具；`CheckInvocation` 对直接调用再拒一次。内置、技能、子代理、MCP 与自定义工具一致生效。`ResetToolCallLimit` 豁免开关、类别与预算桶。

### 三之末、每次已执行调用宿主都收到一次 `ToolCalled`

`WorkflowAgentScope.RaiseToolCalledAsync` 对每个 `Executed=true` 的调用发 `ToolCalled`，附带 `AgentToolOutcome`。宿主侧刷新画布要合并请求：`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/CoalescedRefresh.cs` 首次请求排队，旗标在刷新执行前清。

- `Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs` 的 `VisualRefreshRequested` 已声明并由 Avalonia / WPF / WinUI / WinForms / Jalium / MAUI 订阅，但仓库内没有 raiser；这些视图的实际触发是 `ToolCalled`。
- Avalonia / WPF / WinForms / Jalium 通过 `CoalescedRefresh` 合并 `ToolCalled` 与 `VisualRefreshRequested`。WinUI 在 `OnAgentToolCalled` / `OnVisualRefreshRequested` 里用 `DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, …)` 投递刷新（`Examples/Workflow/WinUI/Demo/Views/Workflow/TreeView.xaml.cs`）。
- MAUI 用自己的 `ScheduleRefresh()`（`Examples/Workflow/MAUI/Demo/Controls/Workflow/WorkflowView.xaml.cs`）：`bool _layoutRefreshPending` + `MainThread.BeginInvokeOnMainThread`，先清旗标再刷新，未叠加第二个合并器。
- Blazor 不订阅这两个事件，按 `Nodes` / `Links` / `VisibleItems` / `ExecutionLog` / `AgentLog` / `CompiledStructure` 集合变化与 `Controller` / `Tree` / `Layout` / `Mcp.Status` 等 `PropertyChanged` 重渲（`Examples/Workflow/Blazor/Demo/Demo/Components/Pages/Workflow.razor.cs` 的 `SubscribeSession` / `UnsubscribeSession`）。

---

## 三点五、编译运行的控制面

`CompileWorkflow(nodeIndex, role, mode, maxLoopIterations, allowUnboundedCycles, summaryOnly)` 编译 Root（或 `role=Terminal`）计划；`CompileNodeResult` 固定 Terminal 锥。`summaryOnly` 返回计数与 `nodeOrders`，不含完整 entries。`InspectPlan` / `InspectEngineGraph` 读最近一次计划，均支持 `summaryOnly`（`InspectPlan` 带 `nodeOrders`）；`GetCompileStatus` 只读每个节点的 `Order`，未编译时返回错误。`RunCompiledWorkflow` / `GetNodeResult` 走同一条 `WorkflowEngine.CompileAsync`；`GetNodeResult` 在 `TargetReached == false` 时返回错误，不伪造替代值。

`RunCompiledWorkflow` 跑到结束才返回；后台执行由以下工具控制：

| 工具 | 作用 |
|---|---|
| `StartCompiledWorkflow` | 与 `RunCompiledWorkflow` 同一条编译+引擎路径，立刻返回句柄 |
| `PauseCompiledRun` / `ResumeCompiledRun` | 门：停在下一个节点边界 / 放行 |
| `StopCompiledRun` | 取消（`outcome = Cancelled`），检查点位置留在 store |
| `GetCompiledRunStatus` | `isRunning` / `outcome` / `isPaused` / `failures` / 日志尾 / `logFile`；`data` 超过 `maxDataChars`（默认 16 KiB）时返回 `{status:"truncated", dataOffset, maxChars, totalLength, hash, chunk, nextOffset}`；结束且数据完整交付后才退休，读了一半的句柄留给 `ClearFinishedRuns` |
| `ContinueCompiledWorkflow` | 从 `_lastCheckpointStore`（最近一次运行实际写入的 store，含宿主在 `SetSessionConfiguration` 里替换过的）起新一轮；已完成的节点不重复驱动 |
| `ListCompiledRuns` / `ClearFinishedRuns` | 找回句柄 / 释放已结束句柄（运行中的不动） |

所有节点级执行与等待式运行接受 `timeoutMs`（`ExecuteNode` / `ExecuteNodes` / `BroadcastNode` / `ReverseBroadcastNode` / `RunCompiledWorkflow` / `GetNodeResult`）；超时返回错误，图保持原样。`RuntimeEngine` 把取消作为正常结果返回（`outcome = Cancelled`，不抛 OCE），等待式入口在 `await` 后还要检查超时令牌。

`SetCheckpointStore` / `SetSessionConfiguration(Action<RuntimeContext>)` 是宿主配置口。`WorkflowAgentToolkit.NewSession` 填充顺序：scope 的 `LogWriter`（非空才覆盖）→ 宿主钩子 → 工具所需项。门：宿主提供 `ManualExecutionGate` 时被采纳为 `run.Gate`；宿主提供其它门时 `PauseCompiledRun` / `ResumeCompiledRun` 报错；宿主未提供时用工具自己的门。`CheckpointStore` 只在仍是 `null` 时补 scope 默认内存 store，并记入 `_lastCheckpointStore`。错误记录用 `RecordingErrorSink` 与宿主 sink 并存；观察者用 `DirtyMarkingExecutionObserver` 在节点成功、失败、重试与 `RunEnded` 标脏，宿主的 observer 仍被转发。

**宿主停止后台运行**：`WorkflowAgentScope.TryStopRun(IRuntimeContext)` 按会话引用匹配 `WorkflowAgentToolkit._runs` 并 `Cancel`。等待式 `RunCompiledWorkflow` / `GetNodeResult` 不在表中，返回 `false`。

**日志**：配了文件 `ILogWriter`（如 `TextWriterLogWriter.For(path)`）时结果带 `logFile`（绝对路径）；默认内存日志时 `logs` 即记录。`TextWriterLogWriter.Path` 定义在 `Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Runtime/Model/TextWriterLogWriter.cs`，`For(path)` 时填、包装外部 `TextWriter` 时为 null。

### 三点六、结果的规模、并发与持久化

**节点执行与槽枚举**：`ExecuteNode` / `ExecuteNodes` 的 `parameterMode` 为 `auto`（默认，合法 JSON 转结构化值，非 JSON 留字符串）、`json`（要求合法 JSON）或 `text`（始终字符串）；`ExecuteNodes` 返回 `total/completed/failed/status`，部分失败为 `partial`，全部失败抛标准错误信封（`details` 带每节点错误）。`RunCompiledWorkflow` / `GetNodeResult` / `GetCompiledRunStatus` 的 `logs` 受 `maxLogEntries`（默认 40，0 = 全部）与 `maxLogChars`（0 = 不封顶）控制并返回 `logsTruncated`；结果带 `skipped` / `skippedCount`。`ListSlotProperties` 的 `SlotEnumerator` 输出 `items`（`name/value/id/ch`），hint 按 selector 类型区分 enum/bool 与非枚举 `ISlotProvider`；`GetNodeDetail` 的槽对象也带条件槽 `name/value`；`SetEnumSlotCollection` 可用 `channel` 统一设置生成槽通道。

**结果封顶三层**：工具自己的 `max*` 参数（`GetFullTopology.maxNodes`、`ListNodes.maxNodes`、`FindNodes.maxMatches`、`GetExecutionLog.maxEntries`、`GetCompiledRunStatus.maxDataChars`、`GetTypeSchema.maxChars`、`GetComponentContext.maxChars`、`ReadMcpResource.maxChars`、`GetSubAgentResult.maxChars`），被裁回复带 `truncated` 与总数；`ListNodes` / `FindNodes` 只在给了上限时改成对象信封，不给仍是裸数组；最后一道是 `ToolPipeline.MaxResultChars`（`Config.MaxToolResultChars`，默认 64 KiB），把整个结果换成截断信封。`TrackedAIFunction.CapResult` 同时量 `string` 与 `JsonElement`（`AIFunctionFactory` 把字符串返回值包成 `JsonElement`）。

**一树一道读写门**：`WorkflowAgentScope.TreeGate` 是 `ConditionalWeakTable<ITreeComponent, ToolGate>` 里的每树一个 `ToolGate`（FIFO 异步读写门）。同一批读者可并发，写者与所有调用互斥；取消的等待者不占槽。`SubAgentAgentToolkit` 的 `WaitSubAgents` 设 `TakesTreeGate=false`（它等孩子，孩子要取同一把门）。父 scope 与子 scope 共享同一把门；门防读写交错，不做版本检查。

**产物输出**：`SetArtifactSink(IAgentArtifactSink?)` 或 `SetArtifactDirectory(existingDir)` 配置 `ArtifactSink` 后，`SaveArtifact(path, content, overwrite?)` 注册（`Execute` / 写桶）；路径相对宿主边界，目录 sink 复用 `WorkflowFileSandbox` 并默认拒绝覆盖。未配置时工具不存在。

**图的保存/恢复**：`SerializeWorkflow(mode, maxChars)`（`full` / `skeleton` / `summary`）；`full` 在 `MaxToolResultChars` 内返回 `Tree.Serialize()`，超过时返回截断信封，`suggestedTool` 在配置了工作流目录时指向 `SaveWorkflowToFile`；`skeleton` / `summary` 走 `CapText(maxChars)`。`SaveWorkflowToFile` / `LoadWorkflowFromFile` 仅在 `SetWorkflowDirectory` 非空时注册；路径相对，`WorkflowFileSandbox` 锁在目录内（net10+ 解析链接，解析失败拒绝；netstandard2.0 拒绝重解析点；Windows 拒绝设备名、备用数据流与尾点/尾空格）。两个工具把树访问与文件读写分开（后者走 `Task.Run`）；保存用 `<path>.lock`（`FileShare.None`，5 秒）互斥、temp + replace、默认留 `.bak`，`.tmp`/`.lock`/`.bak` 兄弟路径同样过沙箱；读取与内联 `LoadWorkflow` 都受 `WorkflowFileMaxBytes`（默认 64 MiB）约束。`LoadWorkflow` / `LoadWorkflowFromFile` 经 `SetWorkflowLoader`（默认 `TreeDefaultViewModel` 反序列化）换掉 scope 的 `Tree` 并触发 `TreeChanged`；宿主须重绑画布。换树经 `WorkflowAgentScope.OnTreeReplaced`：重建 toolkit 的 state tracker、session router 与管线头部阶段，取消前一棵树上的后台运行。

**低成本读图**：`GetWorkflowState(sinceVersion?, maxValueChars?, compact?, maxNodes?, nodeOffset?, skeleton?)` 返回列式 compact 全量快照（`nodeCols`/`nodes`、`linkCols`/`links`，身份用 RuntimeId）或 delta。版本进程内全局单调；只有等于本 tracker 上一次发出的版本时给 diff，其余返回 `status:"full"`、`full:true` 与 `reason`（`initial` / `stale` / `unknown`）。`maxNodes`/`nodeOffset` 分页节点并只保留两端都在本页的连线（`linksOmitted`）；`skeleton` 只给 `[id,type]` 与连线端点。分页与骨架是局部视图：不签发版本、清掉基线、`resumable:false`。属性值超过 `maxValueChars` 给 `{length,hash,readWith}`；`ReadComponentProperty(runtimeId, propertyName, offset, maxChars, expectedHash?)` 按 UTF-16 字符分块取回，`expectedHash` 与快照/详情里的 FNV-1a-64 指纹同源，值变了返回 `stale`。`GetNodeDetail` / `GetNodeDetailById` 的 `maxValueChars` 默认 256，0 不截断。客户端上下文被压缩后必须省略 `sinceVersion`。

**token 预算**：`TokenUsageStage` 把非流式 `AgentTurnCompleted.Usage` 与流式 `AgentUsageReported` 都累加进 `Input/Output/TotalTokens`；`ResetTokenUsage` 清账。子 scope 经 `ShareTokenUsageWith` 共用同一 `TokenCounter`，`CheckInvocation` 沿 `TokenBudgetParent` 检查各层 `MaxTokens`；子 scope 重置清整棵树的账。

**定位**：`LocateNode` / `LocateSlot` / `LocateLink` 走 Core 的 `WorkflowNavigationEx`，只读、不改缩放；没有 surface navigator 时返回错误。描述符为 `Observe` / `Read`。

**`ValidateWorkflow`**：可见链接建邻接表做 DFS 着色，每条回边报一次 `error`；`SlotEnumerator` 没有 selector 时 `warn`；重复连接 `warn`。之后合并进程级 `WorkflowValidation.Snapshot()` 与 graph scope 的 `IWorkflowTreeValidator`（按引用去重），每条带 `validator` 与可选 `code`；单个校验器抛错只记一条 `warn`。

**其他分页**：`ListConnections(nodeIndex, direction, offset, maxLinks)` 无参数返回裸数组；带筛选或分页返回 `{total, returned, truncated, nextOffset, links}`。`ArrangeLayout` 只返回摘要字段 `applied/appliedCount/skipped/changedCount/totalPlacements/cost/bounds/diagnostics`。

**释放**：`WorkflowAgentScope : IAsyncDisposable` 取消并等待子代理、回收子 scope 并拆 MCP 连接；`WorkflowAgentToolkit` 持后台运行并释放 `WorkflowRunContext`。`AgentTranscript.ToJson/Restore` 只持久化显示记录，不保存模型会话。

---

## 四、承重的不变量

1. **工具只从 provider 出，不走 `ChatOptions.Tools`。** 框架并集不去重。
2. **每个 scope 一个 `WorkflowAgentToolkit`、一个 `ToolPipeline`、一个 `WorkflowAgentContextProvider`。** 工具计数在 `ToolCallLedger`（`WorkflowAgentToolkit._ledger`）：根 scope 的 `Outer == null`，被 spawn 的子 scope 经 `ParentLedger` 接父账本；无父子关系时账本成员与单 scope 计数器一致。`WorkflowAgentScope.CreateToolkit()` 是 `_toolkit ??= new(this, ParentLedger)`；`CreateTools` 每次新建工具列表但复用账本。`ProvideTools()` 是一次快照（见 `skills/veloxdev-drive-workflow-with-ai/SKILL.md`）。每个工具调用还有树级 `ToolGate`：`Observe`/`Interact` 共享，其余独占（`WaitSubAgents` 豁免）。
3. **提示词按变化来源分三份，各有载体。**

| 内容 | 变化时钟 | 载体 | 缓存键 |
|---|---|---|---|
| 静态提示：工作流架构法则（`AppendArchitectureRules`） | 构造后不变 | 宿主 `ChatOptions.Instructions` | 构造期一次 |
| 动态指令：当前选中集、输出语言、自定义工具提示、授权权限块 | 配置变更 / 选中集变化 | provider 的 `AIContext.Instructions` | `ContextKey` = `Version` + 选中集 revision |
| 子系统提示：宿主技能、MCP 清单、子代理名册与简报 | 各子系统 `Version` | 各自 provider 的 `AIContext.Instructions` | 各 provider 自己的缓存键 |

**图状态不进提示**：模型自己 `ListNodes`。`ProvideProgressiveContextPrompt` 不读权限、预算或工具开关；这些只在运行期策略、拒绝信封与 `## Authorized Permissions` 中表达。`ProvideAllContexts` 是宿主的显式全量选项，额外拼接框架/客户类型说明，不参与每轮渲染。

**随包提示词只有英文一份。** 架构法则恒英文；输出语言按 `Config.OutputLanguage` 渲染；`Config.PromptLanguage` 影响客户类型说明的渲染语言与注册表键，不切换架构法则；说明文字的中文回退见 `memory/modules/AI/architecture.md` §二。

---

### 四之五、权限：可组合权限位与统一管制

`[Flags] AgentPermissions`：`None = 0`（隐藏策略：`RequiredPermissions` 为 `None` 的工具/成员对 Agent 不可见，`AgentToolRegistry.SelectTools` 与 `AgentObjectToolkit` 过滤掉）；`Observe` / `Modify` / `Execute` / `Configure` / `Interact` 可组合。配置对象 `AgentConfigViewModel` 由 `AgentConfigResolver.Resolve` 取得：graph scope 注册的实例优先，未注册时新建；有 graph scope 且未注册 `IAgentConfigStore` 时使用 `FileAgentConfigStore`（应用根目录 `veloxdev/workflow/config.agent.json`）。`WorkflowAgentScope.Config` 订阅其 `Changed`；`Permissions` / `GrantedPermissions` 是 scope 的只读投影；子代理获得配置 VM 的独立克隆并按 spawn 授权收窄。

判定顺序（`AgentPermissionPolicy.Evaluate` 与 `WorkflowAgentScope`）：`None` 隐藏 → 命中 `Deny` → 命中 `Ask` → 命中 `Allow` → 所需权限位全部持有 → 可选 DI `IAgentPermissionJudge` → `Allow`。规则直接决定且覆盖权限位；未命中规则时权限位缺失直接 Deny；judge 只在规则未命中和权限位已持有后运行，抛错按 Deny。规则模式支持工具名通配、`permission:<flag>` 与 `source:<source>`。确认无会话级缓存：`AgentConfirmationResult` 只有 `Deny` / `AllowOnce`，每次确认都调用处理器。拒绝信封点名缺失权限或 Deny 规则。

**所有 VeloxDev AI 工具面都受同一权限策略管制**：Workflow 内置/自定义工具、独立 `SkillScope` / `McpScope` / `SubAgentScope` provider（各带 `PermissionGate` 与 `ToolPipeline`）、`AgentObjectToolkit`（`PermissionGate`），以及挂到 workflow scope 的框架原生 todo/mode 工具（`PermissionGatedContextProvider` + `PermissionGatedAIFunction` 包装）。`GetPermissions` / `RestrictPermissions` / `RestorePermissions` 是权限自管理工具；`RestrictPermissions` 只能收窄且必须保留 `Configure`；`ResetToolCallLimit` 归 `Configure`。

预算内工具受调用数预算约束；`BudgetBucket.None` 的 `ResetToolCallLimit` 跳过预算，权限仍走 Confirm 钩子。token 上限与 Deny 规则独立生效。工具描述与可用性不随权限位变化；动态提示词的 `## Authorized Permissions` 随 `AgentConfigViewModel` 重渲染。未标记 `[AgentPermission]` 的成员 `RequiredPermissions` 为 `All`（持有任一非 `None` 权限位即见）。

成员级权限来自 `[AgentPermission]` / XML `permission` 写进 `AIContextNode.RequiredPermissions` 的生成期数据；`None` 成员在生成阶段从节点与访问器剔除，读 context tree 的路径（`GetNodeDetail`、`GetWorkflowState`、`GetTypeSchema`、`GetComponentContext`、提示词、属性补丁与命令/方法工具）都读不到。`AgentObjectToolkit` 通过 `PermissionGate.Permissions`、`WorkflowAgentToolkit` 通过 `WorkflowAgentScope.Permissions` 把调用方权限传给 Core/渲染助手。

## 四点六、服务注入（Agent 侧）

Agent 的可选 seam 从树绑定的 graph scope 解析，入口是 `AgentServiceLookup.For(tree)`：`tree as IGraphServiceHost`；未实现时改 `tree.GetHelper() as IGraphServiceHost`。未绑定容器返回空，一切退回 fluent 配置；只有 graph scope 与其 Application 链可见，不为每轮会话新建 Runtime/Compile scope。

- 工具提供者、校验器、管线阶段、技能来源、媒体转码器、压缩策略、交互 handler、子代理工厂与 `IAgentFactory` 在各自首次使用时解析（详见 `dependency-injection.md` 的表）。
- `AgentSessionRouter` 每 scope 一个，在首次 `Pipeline` / `Tools` 时解析 observer / interceptor / store / audit；`AgentPipelineAgent` 每轮把 `AgentSessionContext` 放进 AsyncLocal，不建 per-session DI scope。
- 工具调用拦截由 `ToolPipeline.SessionRouter` 接入，`TrackedAIFunction` 调 `BeforeToolAsync` / `AfterToolAsync` / `ReportToolResultAsync`。
- LLM 请求/响应经 `AgentInterceptingChatClient`；`CreateAgent` 先看 `IAgentFactory`，宿主无 `FunctionInvokingChatClient` 时用 `scope.MaxToolIterationsPerRequest`（默认 128）构造循环。
- 编译运行由 `WorkflowRunContext.Create(Tree)` 建 run scope，`CompiledRun` 持有并释放。
- 与 MAF 官方实现的边界见 `maf-official.md`。

## 五、入口：我要改 X，先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 工具清单 / 分类 / 某个工具的 JSON 形状 | `Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs` 的 `BuildToolRegistrations`；目录在 `Agent/Tools/AgentToolRegistry.cs`，名称编码在 `Agent/Tools/AgentToolNameEncoding.cs` |
| 哪些工具算只读、脏标记落点 | 各工具的 `AgentToolDescriptor.BudgetBucket` + `Agent/Tools/AgentToolRegistry.cs` + `TrackedAIFunction` 内层 finally / `ToolPipeline.AfterExecution` / `MarkTreeDirty`；`AccountAsync` / `AccountingStage` 只记账与回调 |
| 结果规模（分页、截断信封、全局字符上限、文件通道） | `WorkflowAgentToolkit` 各工具的 `max*` 参数 + `CappedJson`；全局在 `TrackedAIFunction.CapResult` / `ToolPipeline.MaxResultChars`；大文档走 `SaveWorkflowToFile` / `LoadWorkflowFromFile` + `WorkflowFileSandbox` |
| 低成本读图 / 差分状态 | `Agent/Workflow/WorkflowStateTracker.cs`、`Agent/Workflow/State/WorkflowStateProjector.cs`、`Agent/Workflow/State/WorkflowValueHash.cs` |
| 运行结果分页 | `GetCompiledRunStatus(handle, maxDataChars, dataOffset)`；`data.chunk` 是 canonical JSON 文本 |
| 大值分页读 | `ReadComponentProperty` + `WorkflowValueHash` |
| 并发（多 scope 同树） | `WorkflowAgentScope.TreeGate`（`Agent/Pipelines/ToolGate.cs`）+ `TrackedAIFunction.EnterGateAsync` |
| 图的保存/恢复 | `SerializeWorkflow` / `LoadWorkflow`、`SaveWorkflowToFile` / `LoadWorkflowFromFile`（`SetWorkflowDirectory` + `WorkflowFileSandbox` + `SetWorkflowFileMaxBytes`）、`WorkflowAgentScope.SetWorkflowLoader` / `TreeChanged` |
| 宿主产物输出 | `WorkflowAgentScope.SetArtifactSink` / `SetArtifactDirectory`、`IAgentArtifactSink`、`DirectoryAgentArtifactSink`、`SaveArtifact` |
| token 账 | `AgentConfigViewModel.MaxTokens` / `TokenUsageStage` / `ResetTokenUsage`；事件在 `Agent/Pipelines/Events/AgentEvent.cs` |
| 工具预算（上限、拒绝文案、重置） | `WorkflowAgentToolkit.CheckInvocation`、`AccountAsync`、`ResetToolCallLimit`、`BudgetRefusal`；`Agent/Workflow/Functions/ToolCallLedger.cs`；上限由 `Config.MaxToolCalls` / `MaxReadToolCalls` / `MaxWriteToolCalls` 设，门读实时属性 |
| 子代理（派发 / 窄化 / 终止） | `Agent/SubAgents/`（见 `sub-agents.md`） |
| 提示词（架构法则 / 动态指令） | `WorkflowAgentScope.Prompting.cs` 的 `ProvideProgressiveContextPrompt` / `AppendArchitectureRules`；动态指令在 `WorkflowAgentScope.Envelope.cs` 的 `RenderDynamicInstructions`；授权块在 `WorkflowAgentScope.AuthorizationPrompt.cs` |
| 权限位与规则 | `Src/Core/VeloxDev.Core/AI/Safety/AgentPermissions.cs`、`Agent/Safety/AgentPermissionPolicy.cs`、`Agent/Safety/AgentPermissionGate.cs`；scope API 在 `WorkflowAgentScope.InteractionAndPermissions.cs` |
| 每轮渲染的指令与工具 | `Agent/Workflow/WorkflowAgentContextProvider.cs` 的 `BuildContext`；空指令为 `null` |
| 待办清单 / 运行模式 / 上下文压缩 | 框架自带 provider，本模块只挂载，见 `native-capabilities.md` |
| 每轮 provider 列表与顺序 | `WorkflowAgentScope.CreateContextProviders()` |
| 属性补丁的拒绝白名单 | Core 的 `AgentPropertyPatcher` + `Agent/Workflow/Functions/Patching/WorkflowPropertyPatchPolicy.cs` |
| 事件与 transcript 形状 | `Agent/Pipelines/`（见 `pipelines.md`） |
| 技能发现 / 文件布局 / frontmatter | `Agent/Skills/`（见 `skills.md`） |
| MCP 装载 / 自服务 / 状态 | `Agent/MCP/`（见 `mcp.md`） |
| 宿主可绑定的面板对象 | `Agent/Dashboard/`（见 `dashboard.md`） |

---

## 六、行为细节与调用面

库不携带内置提示词语料；`SkillScope` 只服务宿主提供的来源（磁盘根目录或自定义 `ISkillSource`）。

| 成员 | 位置 | 当前状态 |
|---|---|---|
| `ProvideAllContexts` | `WorkflowAgentScope.ProvideAllContexts` 两个重载 | 仓库内无外部调用者（无参重载转发给有参重载）；显式全量选项，额外拼接框架/客户类型说明；宿主样例走 `ProvideProgressiveContextPrompt` |
| `BuildDynamicInstructions` | `WorkflowAgentScope.Envelope.cs` | 渲染选中集、输出语言、自定义工具提示与授权权限块；按 `ContextKey` 缓存，`BuildRender` 与 `RefreshRunContext` 调用 |
| `WorkflowToolCategory.Layout`（`1<<5`） | `Agent/Workflow/Functions/WorkflowToolCategory.cs` | 只下挂 `ArrangeLayout()`：调用 `Tree.Arrange(new WorkflowLayoutOptions())`，使用树 helper 上注册的 `IWorkflowLayoutSolver`，由 applier 一次性写入 |
| `WorkflowToolCategory.Composite`（`1<<8`） | 同上 | 保留位，没有工具注册 |
| `GetComponentContext` | `Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Introspection.cs` | 按目录条目的 `Kind` 与类型分流：枚举 / 接口 / `DataType`（`GetDataContext`）/ Class；Class 表只列 `IsPromotedField` / `HasVeloxProperty` / `IsSlotEnumerator` / `IsSingleSlot` 四类成员，`Fields` 目录不读，声明成字段的成员不出现；守卫 `Agent/Workflow/Functions/ComponentContextDiscoveryTests.cs` |
| `AgentContextTreeRenderer.Class` | `Agent/Workflow/AgentContextTreeRenderer.cs` | 提升出的属性只列一次：目录给提升条目同时打 `IsPromotedField` 与 `HasVeloxProperty`，带标注那趟排除 `IsPromotedField`；反射路径只列一次（生成属性不带 `[VeloxProperty]`） |

**没有按模式切换的提示语料。** 权限位只影响运行期策略；`AgentPermissions` 枚举决定可用权限位，工具描述符声明各自的 `RequiredPermissions`。

---

## 七、平台差异

**本模块没有平台差异轴。** 只依赖 `SynchronizationContext` 抽象，各 GUI 一视同仁。平台差异在宿主接线：各家 demo 决定面板挂载位置与 `RequestSelection` / `RequestConfirmation` 的对话框实现。接线样例见 `Examples/Workflow/Avalonia/Demo/Views/Workflow/WorkflowView.axaml.cs`、`Examples/Workflow/Blazor/Demo/Demo/Components/Pages/Workflow.razor.cs`、`Examples/Workflow/Jalium/Demo/MainWindow.cs`。平台侧通用陷阱见 `memory/modules/TransitionSystem/adapters/<平台>.md` 与 `memory/modules/WorkflowSystem/adapters/<平台>.md`。

---

## 八、附：序列化不属于本模块

本模块不承载序列化 facade。引擎与通用序列化在 `Src/Core/VeloxDev.Core/Serialization/`（见 [`Serialization/architecture.md`](../Serialization/architecture.md)）；`CheckpointEx.cs`、`CompiledGraphEx.cs` 与工作流快照封装在 `Src/Extensions/VeloxDev.Extensions.Execution/`（见 [`WorkflowSystem/compiler-execution.md`](../WorkflowSystem/compiler-execution.md)）。`WorkflowAgentToolkit` 只调用 `Tree.Serialize(...)` / `WorkflowAgentScope.LoadWorkflow(...)`。

## 投递失败与并发

- **MCP 同名加载只有一个 host**：`LoadAsync` 在 `_loadedToolsLock` 内先查后插，败者 `DisposeAsync` 后返回赢家工具（`McpScopeConcurrencyTests.TwoConcurrentLoadsOfOneName_ReleaseTheLosingConnectionOnce`）。`SetServerEnabled` 在 UI 投递前推进 `_version`，投递失败只走 `ServerError`（`DisablingAServerOnAShutdownDispatcher_AdvancesVersionAndDropsTheTool`）。
- **管线不丢批、阶段表是快照**：`TextPipeline` 在 dispatch 成功后才清 `_pending`（`PipelineConcurrencyTests.AFailedTextDispatch_KeepsTheBatchForTheNextBoundary`）；`AgentPipeline._stages` 是 volatile 数组，`Stages` 返回不可变快照（`AnEnumeratorOverStages_SurvivesAnAppendedStage`）。
- **WorkflowStateTracker 的基线读改写过 `_sync`**，`Version` 用 `Volatile.Read`（`ConcurrentChangeReads_SerialiseSoExactlyOneReturnsFull`）。
- **SkillScope 的 `RunOnUI` 返回 bool**：`Send` 失败不提交 `_discovered`/`_owners`/版本（`RefreshingOnAShutdownDispatcher_DoesNotThrowOrCommit`）。
