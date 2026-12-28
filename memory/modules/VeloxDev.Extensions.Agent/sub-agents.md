# VeloxDev.Extensions.Agent — 子代理子系统

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/SubAgents/`（命名空间 `VeloxDev.AI.SubAgents`）。
> 账本：`Agent/Workflow/Functions/ToolCallLedger.cs`（`internal`）。
> 测试：`Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/Agent/SubAgents/`。
> 不依赖 MAF 的 `BackgroundAgentsProvider`：它吃死的 `IEnumerable<AIAgent>`，没有每次派发配置子能力的概念，整体带 `[Experimental("MAAI001")]`。

---

## 一、执行模型：派发 + 轮询

`SubAgentAgentToolkit.SpawnSubAgent` 的工体返回 `Task.FromResult(...)`，立刻返回；孩子的运行由 `parent.AsyncTasks.Track(() => Task.Run(() => RunAsync(...)))` 承接（`SubAgentScope.TrySpawn`）。五个工具都是 `Task<string>`，schema 呈现派发后轮询，不是调用即阻塞。

一次 spawn 发生在工具调用内，工体已被 `TrackedAIFunction` 编组到宿主 UI 线程。工体里不许 `.Result` / `.Wait()`，也不许写 `ConfigureAwait(false)`。

**根 scope 持有异步任务总队列**：`WorkflowAgentScope.AsyncTasks`（`AgentAsyncTaskQueue`）在根 scope 创建，子 scope 经 `ShareAsyncTasksWith` 与 `GrantInteractionTo` 共享同一实例。每个孩子的 `entry.Run` 由 `parent.AsyncTasks.Track` 计入；子代理的 `RequestSelection` / `RequestConfirmation` / 权限确认经 `EnqueueInteractionAsync` 串行转发到根队列并等待自己的结果（一次只弹一个交互）。根 scope 的 `AgentPipelineAgent` 在 run 收尾前 `WaitForIdleAsync`，总队列有未完成任务时根 Agent 不结束当前 run。守卫 `AgentAsyncTaskQueueTests`。

**`WaitSubAgents` 是 WhenAll-or-timeout**（`SubAgentScope.WaitAsync`）：`Task.WhenAll` 与 `Task.Delay` 都成功完成，超时判定靠 `!ReferenceEquals(finished, all)`。点名的 id 一个都不存在时返回空名册且 `timedOut:false`，不是报错（名册按 scope 隔离，见 §五）。

---

## 二、一口锅：任意深度是终止的

深度与分身数无界，预算是一棵树一口锅（`ToolCallLedger`），额度沿路径严格递减：

```text
有效上限 = MaxToolCalls ?? SpawnBudget   // 恒为有限值
子额度   = min(请求值 ?? 剩余, 剩余 − 1)        // TrySpawn 里的 min(...)
剩余     = min(有效上限 − 本层已用, 根上限 − 根已用)   // RemainingAllowance
子额度 < 1 ⇒ 拒绝这次 spawn（不是给 0）
```

- `SpawnBudget`（默认 64，`SetSpawnBudget`）顶替未设 `Config.MaxToolCalls` 的父；父剩余对无上限宿主没有定义，靠它成立。
- `RemainingAllowance` 还额外夹一次根锅（`root.Owner.MaxToolCalls - root.Usage.ToolCalls`），授权不超出整棵树能交付的量。
- `− 1` 是界：`SpawnSubAgent` 归 `Execute`（写桶）并被 `AccountAsync` 记一次，逐级减一保证终止。
- 推论：深度 ≤ 根额度，是算术；`TheRootsCap_BitesThroughASibling_NotThroughTheChildsOwnShare` 断言。
- 终止 ≠ 可用：根设 200 且未花过，可允许 199 层深链。`SetSubAgentDepth` 是让它可用的上限，宿主两个都设（`SubAgentScope` 与 `SetSubAgentDepth` 的注释）。
- `ResetChain` 清零计数，但不动 spawn 时已定的 `granted`；孩子拿重置工具也不会变得无限深。

**账本行为**（`ToolCallLedger.cs`）：`Spend` 向上走（自增本层，再 `Outer?.Spend`），本层 `Usage` 含整个子树；`Root => Outer?.Root ?? this`。根 scope 账本 `Outer == null`，账本成员退化为计数器（`WithoutAnySubAgents_TheAccountingIsTheScopesOwn`）。

**`ResetChain` 只向上，重置刻意不对称**：已经发出的授权不被改写；花完自己那份的孩子仍被拒在自己那层，父的重置从根出发清不到孩子。`TheParentsReset_ReopensTheTree_WithoutRewritingAGrantAlreadyMade` 与 `ASpentChild_ReportsUpward_RatherThanWaitingToBeUnstuck` 钉住。

**孩子自己持有 `ResetToolCallLimit`**：`ResetChain` 从孩子那层向上清，孩子自己与全部祖先归零（`AChildsReset_ReachesTheUser_AndReopensTheWholeTree`）。重置仍是用户闸：需要宿主确认处理器且用户同意（`ResolveConfirmationAsync` 无处理器即拒绝）。

---

## 三、能力三条轴：工具用名单，技能与 MCP 用视图，默认都是继承

### 3.1 工具：授权与关停走两份名单

| | 集合 | 出处 | 约束 |
|---|---|---|---|
| 可被授权 | `available` = 父当前开启的工具，全部 | `everyName.Where(parent.IsToolEnabled)` | 名单对模型说它拿得到什么，就必须真拿得到 |
| 必须被关掉 | `everyName` = 孩子够得着的全部（工体 + 技能工具名 + 五个子代理工具名 + MCP 工具名，不过滤开关） | `TrySpawn` 构建末尾的 `foreach` | 父关掉的工具不能被孩子继承成父没有的能力 |

`everyName` 收「孩子够得着的」，四个来源各有守卫（`SubAgentScope.TrySpawn`）：

| 来源 | 守卫 | 说明 |
|---|---|---|
| `CreateAllTools()` | 无 | 父自己的工体 |
| `SkillAgentToolkit.ToolNames` | `parent.Skills is not null` | 技能工具由父技能源贡献；父无技能则无此轴 |
| `SubAgentAgentToolkit.ToolNames` | 无 | `child.SetSubAgents(grand)` 无条件，每个孩子都有这五个，即使父没挂子系统；照抄技能守卫是错的 |
| `parent.Mcp.LoadedToolsByServer` 的 canonical 工具名 | 无（父无 MCP 时为空） | 由孩子自己的 MCP provider 贡献（视图）；`LoadedToolsByServer` 已排除关闭的服务器与工具 |

这三个来源漏在 `everyName` 之外（五个子代理工具、技能工具、MCP 工具名）时，轴会反转：省略 `allowedTools` 全部留开、点名时被判不存在；MCP 同理，被漏掉时进 `dropped`（`TrySpawn` 的 `dropped` 文案）。`everyName` 因此包含全部可达名字，关停只由 `TrySpawn` 末尾那个循环执行（跳过 MCP 名字，见下）。五个工具在 `SubAgentAgentToolkit.BuildRegistrations` 均标 `BudgetBucket.Read`，走继承时孩子的默认面就含这五个，孙代理默认成立。

**`dropped` 必定回报**，理由按成因分叉：超出父能力 / 父开关关闭（`TrySpawn`）/ 父读写档位不够（`ApplyCap`）/ 父不允许节点执行（`RequestableNodeExecution`）/ 父不在 `allowedGenericCommands`（`RequestableCommands`）/ 授予零技能而收走技能工具。能给出的集合与报告的名字必须一致。

省略 `allowedTools` = 继承父当前启用的全部，含变更类（`CreateNode` / `DeleteNode` / `ExecuteNode` / `ExecuteCommandOnNode`）；传 `[]` = 一个工具都不给，但与 `ResetToolCallLimit` 的豁免叠加后实际剩预算逃生舱（见 §4.2）。

`grantedTools` 报告 provider 贡献的名字：继承分支含技能工具与五个子代理管理工具；`SubAgentFixture.SurfaceOf` 只读 `ProvideTools()`（工体半边），`SubAgentFixture.FullSurfaceOf` 是孩子被展示的全部。省略参数继承父能力时，`ResetToolCallLimit` 总会被补进 `grantedTools`（`TrySpawn` 中 `ResetBudgetToolName` 那段）。

预算与权限由 `AgentToolDescriptor` 的 `BudgetBucket` / `RequiredPermissions` 决定；没有按名字查的只读集合。

孩子拿到的每个名字都要在它自己的 scope 上存在且可调用：五个管理工具、技能工具、MCP 工具进 `everyName`（上表）；交互工具（`RequestSelection` / `RequestConfirmation`）需要孩子 scope 上也有处理器（§4.1）。

**没有「无 UI 上下文 ⇒ 变更类工具全被 drop」闸门**。`TrySpawn` 把父的 UI 上下文转交给孩子（`child.SetSynchronizationContext(parent.UIContext)`），孩子编组到同一泵；无头宿主的孩子也能改图，改动发生在不属于组件的线程上。`WithNoUIContext_TheSurfaceIsStillTheParentsOwn` 与 `TheUIContext_ChangesNothingAboutWhatIsGranted` 钉住授出面逐字相同。

### 3.2 技能与 MCP：给的是视图

技能工具与 MCP 工具不在 `WorkflowAgentToolkit.CreateAllTools()` 里，由各自 `AIContextProvider` 贡献，数据层独立；工具名清单表达不了「能读到哪几个技能 / 服务器」；这两条轴给视图：父把自己的源按请求收窄成新子源（`TrySpawn` 里建窄化视图那段）。

| | 接口 | 实现 | 性质 |
|---|---|---|---|
| 技能 | `SkillScope.CreateNarrowed(allowed)` | 新 `SkillScope`，`_narrow` 在 `Apply` 最顶部过滤 | 过滤在入口，后续 `Refresh()` 仍保持窄化 |
| MCP | `McpScope.CreateGrantedView(parent, granted, grantedTools)` | 新 `McpScope`，`IsGrantedView = true` | `_hosts` 留空（不托管服务器，只共享父的 `McpToolProxy` 引用），销毁视图不拆父连接 |

三条轴默认值相同：省略参数 = 父当前启用的全部；白名单是收窄手段。视图边界可执行：孩子 `ListSkills` 只列被授予者（`SubAgentCapabilityGrantTests`）；`load_skill` 点未授予名字在孩子内部报错。

**授予 MCP 服务器 ≠ 给它开关**：`McpAgentToolkit.CreateTools()` 对 `IsGrantedView` 分叉，视图只剩 `ListMcpServers` + `DescribeMcpServer` + 读资源/提示词工具；`LoadMcpServers` / `UnloadMcpServer` / `RemoveMcpServer` / `AddMcpServer` / `SetMcpServerArguments` 结构性不存在。孩子的 MCP 面 = 读工具 + 被授予服务器已开启的工具。

**MCP 轴的取走在视图里，不在关停循环里**：MCP 学工具开关是 `server/tool`、落在 `McpScope` 上，把名字交给 `WorkflowAgentScope.Config.SetToolEnabled(name, false)` 看起来像删除却什么都没删。关停循环跳过 MCP 名字，由 `CreateGrantedView` 的 `grantedTools` 在源的键处过滤：省略参数 ⇒ `grantedTools = null` ⇒ 不过滤（继承）；点名 ⇒ 取走未点名者（`AWhitelistThatOmitsAnMcpTool_TakesItOffTheChildsSurface`）。

**零技能收尾**：被授予零个技能的孩子连技能工具一起丢掉（`TrySpawn` 授予零技能时收走技能工具那段），理由与 `dropped` 文案一致——留着 `load_skill` 等于告诉模型它握着必然失败的工具。判定排在 `available` 计算之后。

### 3.3 自定义工具：分组才是继承单位

`SetTools(prompt, tools)` 除注册工具外还把提示追加进 `_customToolPrompt` 并登记 `CustomToolGroup`。`_customToolGroups` 记下每组提示与工具；`GrantCustomToolsTo` 按被授予工具筛组建新组给孩子，孩子拿到的提示恰好覆盖它持有的工具；整组被拒绝时提示一起消失（`TheGuidanceGoesWithTheTools_NotWithTheGroupTheParentRegistered`）。

**子 scope 在 `SetSkills` / `SetMcps` 之前调 `MarkSpawnedChild()`**（`TrySpawn` 里 `parent.Tree.AsAgentScope()` 之后）：两者取 `SharedTools` 触发 `CreateToolkit()` → `EnsureScopedTools()`；置位晚时子 scope 会自行物化 graph-scope `IAgentToolProvider` 的工具，随后 `GrantCustomToolsTo` 下发同名工具，构造工具表报 `Duplicate tool name`。`EnsureScopedTools` 的 `scopedToolsMaterializing` 挡住 `BumpVersion` 通知重入物化。回归 `SubAgentScopedToolTests.AChildOfAScopeWithAGraphToolProvider_GetsEachProviderToolOnce`。

---

## 四、孩子与父同权及代价

省略 `allowedTools` ⇒ 孩子与父同权，白名单是收窄手段。孩子持有 `ResetToolCallLimit` 且调得动（`AChild_HoldsTheResetTool`）。

### 4.1 交互配置随授权转交

`RequestSelection` / `RequestConfirmation` 只在对应处理器非 null 时被提供（`WorkflowAgentToolkit.BuildToolRegistrations` 按 `HasSelectionHandler` / `HasConfirmationHandler` 注册）。孩子是新 scope（`parent.Tree.AsAgentScope()`），两个处理器为 null，权限为默认值。

`TrySpawn` 调 `parent.GrantInteractionTo(child)`（实现在 `WorkflowAgentScope.GrantInteractionTo`），转交：

- 整套 `_permission` 策略快照（权限位、规则；judge 若已在策略上则随快照，DI judge 由孩子在同一个 graph scope 按需解析）；
- `SelectionHandler` / `ConfirmationHandler` 两个委托（直接赋值，不走公开 `Set…` 重载）；
- `InheritConfigurationFrom(parent)` 配置克隆，并继承 `selectionHandlerExplicitlySet` / `confirmationHandlerExplicitlySet`；
- `_asyncTasks` 共享根队列。
- DI 解析的 handler 不复制：孩子在同一棵树的 graph scope 上自行解析，避免固定父的解析结果。

不转交时授权清单会列出 `RequestConfirmation` 而孩子 scope 上没有这把工具或永远调不通（`SubAgentHierarchyTests` 的 `A tool the model can see but never use is a trap`）。宿主的处理器落到宿主视图对话框；后台孩子可弹模态问题，弹窗在 UI 上没有归属上下文，父回合不阻塞（派发 + 轮询）。

三条钉子：`AChild_InheritsTheHostsInteractionConfiguration`、`AChildsReset_ReachesTheUser_AndReopensTheWholeTree`、`NamingAnMcpTool_IsNotARefusal`。

`task` 参数描述只陈述任务本身；子代理能否向用户提问由它持有的交互工具表达，不在工具描述里另写禁止句。

### 4.2 重置工具：用户闸不是免费续命

`ResetToolCallLimit` 语义（权限 `Configure`）：未耗尽时回 `ok` + 当前没有触顶的限制；没有确认处理器时 `denied`；用户同意时 `ok` + `ResetChain()`（`CheckInvocation` 中 `BudgetBucket.None` 跳过预算，权限仍走 Confirm 钩子）。

它总在授权清单里：`CreateTools` 对它豁免，`TrySpawn` 在算完 `grantedTools` 后补入（含空白名单的孩子）。空白名单的准确结果是「只剩预算逃生舱」。

代价：

1. 孩子可以把问题递到用户面前；`ResetChain` 从孩子那层往上清，整棵树归零，仍需用户同意。
2. 后台孩子能把模态弹窗放到用户面前，弹窗没有归属上下文（§4.1）。

深度终止不受影响：终止来自 spawn 时 `Math.Min(requested ?? remaining, remaining - 1)`，`ResetChain` 清计数、动不了已发出的 `granted`。重置方向不对称：父的重置清不到孩子，孩子重置清掉包括父在内的祖先。

拒绝文案 `BudgetRefusal` 正文由 `LimitRefusal` 给出：两类 scope 都指向 `ResetToolCallLimit`；孩子额外被告知**向上报告**（`AChildThatRunsOut_IsSentToTheEscapeHatch_AndToldToReportUpward`）。

---

## 五、名册：隔离、快照与树的边

- 句柄按 scope 隔离：`_entries` 是每个 scope 私有的（`SubAgentScope._entries`）。`Select` 跳过查不到的 id，一个模型点名兄弟孩子得到空名册；`ListSubAgents` 描述写明。
- `Snapshot` 是跨线程读的那一份：`Children` 是绑定 UI 的 `ObservableCollection`，提示词在框架自选线程渲染，不能在那里枚举 `Children`。`RefreshCallCounts()` 在名册渲染前与等待返回前各刷一次，面板/模型读到孩子实际花掉的调用数。
- 行不能反查父：名册只有自己那层，spawn 时把父行 id 写进子 scope 的 `SelfId`，孩子构造行时拿它当 `ParentId`；树可只凭行建起来。
- 每个孩子无条件挂一个 `SubAgentScope`（`child.SetSubAgents(grand)`），即便到深度上限；拒绝来自 `CanSpawn`，不来自没挂。
- `SubAgentAgentContextProvider.BuildContext` 在 `_scope.Parent is null` 时返回空 `AIContext`，未 Attach 前不抛。
- `ChildBriefing` 承载孩子自己的事实（名字、深度、额度、notes、dropped、能否派发、剩余深度、被授予技能/服务器、是否 `Narrowed`），由 provider 每轮补在名册旁，不写进孩子的 instructions（instructions 是宿主的，自定义会丢掉这些）。`Narrowed` 仅在 spawn 明确指定了任一 `Allowed*` 时为真，决定是否列授予清单。

**提示词：名册与事实简报**

`SubAgentAgentToolkit.BuildRosterBlock()`（`SubAgentAgentContextProvider.BuildInstructions` 调用）只输出事实：

- 子代理自身的 `AppendBriefing`：深度、调用额度、宿主附加 `notes`、窄化时列出的技能/MCP 服务器、`dropped` 清单、能否派发与预算共享事实。
- 宿主代理的当前子代理名册：名字、短 id、状态、调用数、任务预览、已有结果预览或错误。

不写强制委派规则、推销句或标题要求；`SpawnSubAgent` 的 `name` 参数描述说明它是宿主面板显示标题、可省略（省略时按父编号回退 `Sub-agent N`）。

---

## 六、与 Workflow 侧的接线

| 落点 | 位置 |
|---|---|
| `WorkflowAgentScope.SubAgents` / `SetSubAgents` | `WorkflowAgentScope.DynamicAndProviders.cs`；无参重载从 graph scope 取 `ISubAgentAgentFactory`，经 `SubAgentScope.FromFactory` 建 |
| `_subAgentProvider` 进 `CreateContextProviders()` | 位于 `MCP` 与 `Todo` 之间 |
| `ParentLedger` → toolkit 构造器 | `WorkflowAgentScope.ParentLedger`、`CreateToolkit()` |
| 同步上下文往下传 | `SetSynchronizationContext`、`SetSubAgents` 内 `subAgents.SetSynchronizationContext(UIContext)` |
| 交互配置转交 | `GrantInteractionTo` |
| 账本字段 / 公开读法 | `WorkflowAgentToolkit._ledger`、`Ledger` |
| 预算判定顺序 | `CheckInvocation` |
| 记账 / 重置 / 用量 | `AccountAsync`、`ResetToolCallLimit`（`_ledger.ResetChain()`）、`CallUsage` |
| 五个工具描述符统一 `BudgetBucket.Read` | `SubAgentAgentToolkit.BuildRegistrations` |
| 自定义工具分组 | `_customToolGroups`、`AppendCustomToolPrompt`、`GrantCustomToolsTo` |

**`CheckInvocation` 顺序见 `architecture.md` §三**。子代理侧：根 scope 跳过根锅段（`ReferenceEquals(root, _ledger)` 分支），避免同一计数器对同一上限报两次；报错指名对的墙（根锅先于本层）；`DescribeExhaustedLimit` 走同一套根/本层判定。禁用判定排最前，是宿主能对孩子单独关工具的入口（`TrySpawn` 末尾循环），不对任何类做无条件关停。token 计数经 `ShareTokenUsageWith` 与父共用，`CheckInvocation` 沿 `TokenBudgetParent` 检查各层 `MaxTokens`。

**五个工具预算全部只读**（`SubAgentAgentToolkit.BuildRegistrations` 给每个描述符设 `BudgetBucket.Read`）：spawn/wait/cancel 不改图，只花读预算（`ASpawnIsAQuery_AndSoIsNotChargedToTheMutationBudget` 连读预算花光时 spawn 被拒一起钉住）。权限位按动作分：`SpawnSubAgent` / `CancelSubAgent` 为 `Execute`，`WaitSubAgents` / `GetSubAgentResult` / `ListSubAgents` 为 `Observe`；`WaitSubAgents` 另设 `TakesTreeGate = false`。

**只有 `WaitSubAgents` 不取树门**（`SubAgentAgentToolkit.BuildRegistrations` 的描述符设 `TakesTreeGate = !IsWaitTool(name)`）：它要等孩子跑完，而孩子继续跑要取同一道门（`ToolGate`），持门等待只能等到超时；它不读写图。`SpawnSubAgent` 的 `autoMarkDirty` 参数不起作用（`Description` 写「Ignored.」，`RequestableAutoMarkDirty` 的结果被丢弃）。

---

## 七、继承什么，不继承什么

**每个孩子拿到**：自己的 `WorkflowAgentScope`（`parent.Tree.AsAgentScope()`）、自己的 `AgentTranscript`（`SetTranscript` 每个 scope 只能设一次）、父当前启用的全部能力（除非点名收窄）、父的 UI 上下文、父的账本、父的交互配置（`GrantInteractionTo`）、无条件挂上的 `SubAgentScope`（`TrySpawn` 里 `child.SetSubAgents(grand)`）、`InheritConfigurationFrom` 的配置克隆。

**按视图继承**：技能与 MCP（§3.2）。两条都新建一个源：`SetMcps` 会无条件顶掉宿主在共享 `McpScope` 上设的确认处理器（`WorkflowAgentScope.SetMcps` 注释），多个孩子各挂一次就各覆盖一次；交给孩子的是 `CreateGrantedView` 造的新 `McpScope`，父的从头到尾没被 `SetMcps` 碰过。视图 ≠ 收窄：省略参数时视图承载父的全部，收窄是按名取走一部分。

**一律不继承**：`SetTodoTracking` / `SetAgentModes` / `SetAutoDiscovery` —— 宿主在工厂里决定的静态形状，不由模型每次 spawn 决定，不属于「能力」。

**`StateKeys` 用每个实例一个 `Guid`**（`SubAgentAgentContextProvider` 的 `_stateKeys`），不用 `StateDiscriminator`；后者派生自 `tree.RuntimeId`，父与子在同一棵树上会撞在绝不能撞的那一对 provider 上。

---

## 八、树面板（`SubAgentTreeViewModel`）

| 事实 | 依据 / 后果 |
|---|---|
| 节点身份跨重建保留（`Fill` 的 `existing` 字典） | 每个孩子改状态时树不塌掉、用户选中项保留 |
| `_watched` 在走路时登记，不是事先 | 不存在的孩子无法预先订阅；`Dispose` 退订访问过的每一个 |
| 重建合并（`_rebuildQueued`）并串行化（`_rebuildGate`）并编组到构造时的 `SynchronizationContext` | 同一瞬间多个事件只花一趟；`_ui == null` 时 `QueueRebuild` 在抛事件的线程上同步 `Drain()`，同时扇出会并发改集合 |
| `Dispose` 也走 `_rebuildGate` | 它同时改 `Roots` / `_flat` / `_watched` |
| `Dispose` 不取消任何孩子 | 关面板不是对工作的决定；取消是 `SubAgentScope.Cancel` 或 scope `DisposeAsync` |
| 计数随节点走，`Dispose` 清空子节点并 `NotifyCounts` | 只清 `Roots` 会让 `TotalCount` / token 合计保持原值，`Rebuild` 已提前返回；`AfterDispose_NothingRebuilds` 连计数与节点一致断言 |
| 面板状态不进工作流文档 | `SubAgentTreeNodeViewModel` / `SubAgentTreeViewModel` 的 `[VeloxProperty]` 字段带 `[Archive(ArchiveOptions.IgnoreField)]` |
| `Finish` 先写载荷再写状态 | `State` 触发 `PropertyChanged` → `Republish()` → `Changed`；状态先动时消费者读到已完成但没有 `Result`。三个分支统一；`StartedAt` 同理排在 `State = Running` 之前 |
| `Fill` 返回新集合、复用节点实例 | 每个 `ScopeRoot.Children` 与 `node.Children` 替换实例，持有原枚举器的消费者不中断；不就地 `Clear()` |

**测试写法约束**：断言放在 `ui.Send(...)` 的 lambda 里不能阻塞（泵单线程）；先 `WaitFor`，再 `Send` 进去只读。

### 度量：时长、token、作用域根节点

| 事实 | 依据 / 后果 |
|---|---|
| token 接缝在 `SubAgentScope.RunAsync` 的 `var response = await agent.RunAsync(...)` | `AgentResponse.Usage` 是这里拿得到用量的地方；`Finish` 写入 `TokensUsed` / `InputTokens` / `OutputTokens`。五个管理工具、`AgentTranscript`、`AgentPipeline` 事件没有 token，`CallUsage` 是调用次数 |
| token 只在成功分支写 | 被取消或抛异常的孩子 response 不存在，留 null 表示「未计量」，不写没测过的 0 |
| MAF 把 `ChatResponse.Usage` 聚合进 `AgentResponse.Usage` | `SubAgentMetricsTests.TokenUsage_FromTheProvider_ReachesTheRowAndTheSummary` 守卫；换 MAF 版本后这条是回归信号 |
| `Republish()` 投影 `StartedAt` / `FinishedAt` | `Snapshot`（跨线程与五个工具的来源）才有 `Duration` |
| 时长计算为 `FinishedAt ?? Now − StartedAt`，不存储 | `NotifyElapsed()` / `TickElapsed()` 负责通知；库不持有计时器，demo 用 1 秒 `DispatcherTimer`（`WorkflowView.axaml.cs` 的 `StartSubAgentTick`），随面板挂载/卸载走 |
| 行存自身消耗，节点算子树合计 | `TokensUsed` vs `SubtreeTokens` 不能相加；`ShowSubtreeTokens` 在自身有值且子树更大时为真；`Fill` 先递归孩子再 `RecomputeAggregates()` |
| 顶节点代表作用域（`Row == null`，`Id = "__scope__"`），`Roots` 是它的 `Children` | 最上面是会话本身；`ScopeTokens` / `ScopeTitle` 由宿主填，留 null 时退显示子树合计；`ScopeTokens` 可在树建好后设，`partial` 钩子重算 |
| `Fill` 按名册顺序重建并复用节点 | 节点移动按名册新顺序放置；名册在每一行属性写入时重发，重建必须高效 |

### 把面板挂上屏（Avalonia，`Examples/Workflow/Avalonia/Demo/Views/Workflow/WorkflowView`）

| 事实 | 依据 / 后果 |
|---|---|
| 接线点在 `SubscribeAutoScroll` / `UnsubscribeAutoScroll` 中的 `AttachSubAgents` / `DetachSubAgents` 调用，不是构造器 | `AgentHelper.SubAgents` 在 `ProvideAgent` 读出 key、建 client 后才建；换工作流会换 helper，这对方法是随换工作流变化的接线点 |
| `SubAgentPanel.IsVisible` 由代码置位（`.axaml.cs` 的 `AttachSubAgents` / `DetachSubAgents`），XAML 初值 `False` | `DataContext == null` 绑不出来，无 key 的 `helper.SubAgents` 为 null |
| 换树时 `DetachSubAgents` 调 `_subAgentTree.Dispose()` 而不动 scope | 原 scope 的孩子仍在跑；不 Dispose 树 VM 会持续订阅没人看的 scope |
| 默认展开靠 `<Style Selector="TreeViewItem">` 上的 `{ReflectionBinding IsExpanded, Mode=TwoWay}` | `SubAgentTreeNodeViewModel.IsExpanded` 默认 `true`，`TreeViewItem.IsExpanded` 默认 `false`；Style 内无 `x:DataType`，须 `ReflectionBinding` |
| 状态灯是库外控件 `SubAgentStatusLight : Ellipse`（`Demo/Views/Workflow/SubAgentStatusLight.cs`），节点模板绑 `Row="{Binding Row}"` | `Row` 是 `StyledProperty`（模板带 `x:DataType` 走编译绑定）；`Row` 可为 null，`Paint()` 取 `?? Completed` 显示灰色不呼吸 |
| 树绑 `{Binding Tree}`（单节点：作用域节点），`MaxHeight="240"` 在外层 `ScrollViewer` 上 | 高度上限移出 `TreeView`，避免嵌套滚动区争滚轮事件 |
| 时长由 `StartSubAgentTick` / `OnSubAgentTick` / `StopSubAgentTick` 驱动 1 秒 `DispatcherTimer` | 与面板同生共死；库不提供计时器 |
| 灯只在 `Running` / `Queued` 时呼吸，`Failed` 红，其余灰（含 `Cancelled`） | 动画由静态 `Transition<T>` 驱动（`Duration = 800ms`, `IsAutoReverse`, `LoopTime = int.MaxValue`, `Ease = Eases.Sine.InOut`），`OnDetachedFromVisualTree` 调 `Stop()` → `Transition.Exit`；零长动画会变空转 |
| 节点两行：「灯 + 标题」/「时长 · tokens (· 子树 N) (+ 被拒数) (状态)」；作用域根节点第二行 `IsVisible="{Binding !IsScopeRoot}"` | 面板是状态视图不是内容视图：`Task` / `Result` / `Error` 不上屏（失败节点也只红灯 + 状态），数据仍在 `SubAgentSummary` 与五个工具 |
| 调用数不上屏；`ShowStateText = State != Completed` | 调用数与 token 争同一位置，token 更优；灰灯已表达完成，文字只在灯说不清的档位出现；表头写「N 个」 |
| 选中与悬停强调色块：`UserControl.Resources` 四个 `TreeViewItemBackground*` 画刷设为 `Transparent`，再加 `Style Selector="TreeViewItem:selected"` / `:pointerover` / `:selected:pointerover` 的 `Background` | 面板只读，Fluent 默认蓝色选中块刺眼；`SelectionMode` 无 `None` 档 |
| 模板只绑节点自己的成员（`Title` / `DurationText` / `TokensText` / `SubtreeTokensText` / `DroppedRequestCount` / `StateText` / `HasDroppedRequests`），不写 `Row.*` 路径 | 顶节点无行，`Row.*` 恰好在该节点取不到值；节点经 `NotifyRow` 转发；`{Binding Row.Name}` 类型合法但取不到值 |
| 标题是 `Title`（`Row?.Name ?? ScopeTitle`），`Name` 是任务标题非标识符 | 不印 id；省略 `name` 回退 `Sub-agent N`，N 按父各自编号（`SubAgentScope.Describe` 收 `Children.Count + 1`）；标题裁剪不折行 |

**验证边界**：

- Avalonia demo 的 `Demo.csproj` 开 `AvaloniaUseCompiledBindingsByDefault=true`，绑定路径错误是编译错误；它只证明路径存在性，不证明 XAML 运行时加载或视觉排版。改完 XAML 要真启动一次。
- 窗口起来的判据是 `Get-Process Demo | Select MainWindowHandle` 非 0 且 `Responding=True`；`MainWindowTitle` 早读会得 0。
- PowerShell `System.Drawing` 抓窗口（`GetWindowRect` + `Graphics.CopyFromScreen`）可读回 PNG；`PrintWindow` 对 GPU 合成窗口返回残帧。可验证排版/配色/样式，不能滚侧栏（WebView 吞滚轮）或从空状态输入驱动派发（`SendKeys` / 剪贴板到不了 demo 的 `TextBox`）；超过屏幕高的窗口会被系统钳住，带孩子的状态需人工跑出。
- 样式类改动可自行验，交互类不能。
- `AVLN9999`（文件被占）先 `dotnet build-server shutdown`。
- Fluent 12 把主题编译进二进制资源，取不到键名或模板部件名；蓝色选中块的两处覆盖与两行节点在侧栏宽度下的换行都只经过编译校验。

---

## 九、扩展点与捷径

**加第六个管理工具**：`SubAgentAgentToolkit` 加方法 + 名字加进 `ToolNames` + 在 `BuildRegistrations()` 里 `AIFunctionFactory.Create(Xxx, ToolNames[n])` 并配描述符（预算桶、权限、是否取树门）+ 需要时改 `BuildRosterBlock` / `AppendBriefing`。

**让每次 spawn 选模型**：`SubAgentScope.ForClientFactory(Func<string?, IChatClient>, instructions)`，或用双参构造函数 `SubAgentScope(Func<WorkflowAgentScope, string?, AIAgent>)`；`SpawnSubAgent` 的 `model` 参数原样交给工厂，`null` 表示宿主默认。库不校验模型名，工厂抛错落到孩子的 `Failed` 行。单参构造函数存在，等价于忽略模型。graph scope 还可注册 `ISubAgentAgentFactory`，用 `SubAgentScope.FromFactory` / `FromServices` 或 `scope.SetSubAgents()` 无参重载。

**加第四条能力轴**：先问「它是不是工具名能表达的」。是 ⇒ 并入 `available` / `everyName` 两份名单，四个来源不能漏（§3.1）。否 ⇒ 照 §3.2 给父源加 `CreateNarrowed` / `CreateGrantedView`，并把本轴省略参数默认值定为继承父全量。

| 捷径（能编译，但是错的） | 后果 |
|---|---|
| 让 `SpawnSubAgent` 同步等孩子 | 工体跑在宿主 UI 线程，按住整个 UI 走完孩子对话 |
| 在工体里 `.Result` / `.Wait()` / `ConfigureAwait(false)` | 前两个死锁在编组块里；第三个把 await 后工作挪出宿主线程 |
| 给每个孩子一份独立预算（`new ToolCallLedger(childScope)`） | 「父是超集」只在 spawn 那一刻成立，整棵树实际开销无界 |
| 只把 `available` 里没授权的工具关掉 | 父自己关掉的工具漏给孩子，孩子持有父没有的能力 |
| 授权清单与孩子实际持有不一致 | 模型围绕不存在的能力做计划；剩余风险是交互工具（父有处理器/孩子没有，§4.1）与零技能时残留 `load_skill` |
| 把深度上限做成「到顶就不挂 `SubAgentScope`」 | 孩子无法得知自己为何不能派发；拒绝应来自 `CanSpawn` |
| 用 `StateDiscriminator` 当 `StateKeys` | 父子在同一棵树，派生值相同，框架构造 agent 时抛 |
| 从别的线程枚举 `Children` | `Children` 绑 UI；跨线程读 `Snapshot` |
| 在 `Dispose` 里再 `Rebuild()` | `Rebuild` 在 `_disposed` 后早返回；清单走 `NotifyCounts()` |
| 把交互工具名字放进授权清单却不转交宿主交互配置 | 孩子是新 scope，清单多出两把永远调不通的工具；必须 `parent.GrantInteractionTo(child)` |
| 指望 `ResetToolCallLimit` 把父已花掉的份额还给孩子 | `ResetChain` 只向上，父的重置清不到孩子那层；新 spawn 才拿到新份额 |
| 以为孩子握着 `ResetToolCallLimit` 等于开销无界 | 重置仍是用户闸（确认处理器 + 用户同意） |
| 在提示词里写强制委派规则或标题要求 | 工具描述与简报只写事实，委派是模型决策 |
| 用技能/MCP 工具名表达技能/MCP 窄化 | 两者不在 `CreateAllTools()`，名字清单表达不了能读哪几个；给孩子窄化后的源 |
| 把父的 `SkillScope` / `McpScope` 直接交给孩子 | 技能会连父开关一起给出去；MCP 的 `SetMcps` 顶掉共享 scope 确认处理器，孩子挂一次覆盖一次 |
| 在 `Apply` 之后过滤技能列表 | 后续 `Refresh()` 让窄化长回来；过滤须在 `Apply` 入口 |
| 让 `McpScope.CreateGrantedView` 沿用父的 `_hosts` | 销毁视图拆掉父连接；视图只复制父的工具引用，重建落在父的锁上 |
| 只在 `TrySpawn` 里按名关掉技能工具、不给窄化视图 | 关 `load_skill` 与能读哪个技能是两件事；授予零技能时必须关掉 |
| 让自定义工具继承工具名却继承父的 `_customToolPrompt` | 父所有组提示拼在一起，孩子被教了没有的工具；分组才是单位 |
| 把 `SubAgentTreeViewModel._rebuildGate` 当优化去掉 | 无 UI 上下文时它是串行化来源；损坏表现为「某个孩子无辜失败」 |
| 在 `Finish` 里先赋 `State` 再赋 `Result` | 消费者在通知上读到已完成但无结论 |
| 把孩子的 `Task` / `Result` / `Error` 印在树节点上 | 面板是状态视图；这些数据从五个工具与 `SubAgentSummary` 出去 |
| 拿 id 前缀当面板标题 | 该格是 `name`（任务标题），省略时回退 `Sub-agent N` |
| 只把 `CreateAllTools()` 名字当 `everyName`，另给 provider 工具补专用关停循环 | 关停循环只关看得见的名字；漏源导致「省略时留着、点名时消失」；MCP 漏源表现为点名即失败 |
| 照抄技能那行 `if (parent.Skills is not null)` 守卫子代理工具名 | 子代理工具由 `child.SetSubAgents(grand)` 无条件挂到孩子身上；照抄导致父没挂子系统的孩子的名字掉出 `everyName` |
| 把孩子提示词只写成否定 | 模型不知道可以派发；「不能派发」的两种原因（到顶 / 白名单）分开写 |
| 拿 `CallUsage` / `ToolCallLedger.Usage` 当 token 计量 | 它们是调用次数 `(ToolCalls, ReadCalls, WriteCalls)`；token 接缝只在 `SubAgentScope.RunAsync` |
| 去 `AgentEvent` / `AgentPipeline` / `AgentTranscript` 上接 token，或改 `AgentTurnCompleted` 公共构造器 | 都没有 token；`SubAgentScope.RunAsync` 的 `response.Usage` 直接可读 |
| 给被取消 / 抛异常的孩子补 `TokensUsed = 0` | response 不存在，0 是编的；留 null 表示未计量（`HasTokens` 区分没测过与花 0） |
| 在树节点模板写 `{Binding Row.Name}` | 顶节点无行；编译绑定不报错（类型合法）；节点转发成员为此存在 |
| 删树 VM 的 `[VeloxProperty]` 字段（如改 `Roots` 别名时） | 生成器按类里有无 `VeloxProperty` 成员决定是否注入 `OnPropertyChanged`；删掉通知代码编译不过 |
| 让 `SubAgentTreeViewModel` 自己起计时器 | 库与面板寿命不同；未停在 `DetachSubAgents` 的 `DispatcherTimer` 持续写无人看的树 |
| 在 `Fill` 里 `Clear()` 后就地重建 | 容器拆装、丢展开状态与选中项；须返回新集合并复用节点（`ARebuild_ReplacesTheLevel_ButKeepsItsNodes`） |
| 在 `Dispose` 之外忽略计数重置 | 面板不刷新时 `TotalCount` / token 合计保持原值 |

---

## 十、实测才能回答的几件事（门控测试）

`SubAgentLiveTests.cs` 经 `LiveModelGate` 门控：`VELOXDEV_LIVE` 未设或为 `0` 时 `Assert.Inconclusive`（报为已跳过），设为其它值且环境有 `API_KEY_DEEPSEEK` 时才跑真实模型。

1. `ARealModel_DispatchesAChildAtAll`——工具描述是否让模型真的用 `SpawnSubAgent`；喂的 `DispatchInstruction` 明确要求派子代理。
2. `ARealChild_DoesTheWork_AndReportsItBack`——被夹紧的孩子是否真的调工具再汇报；断言 `callCount > 0`。
3. `ARealModel_PassesTheNarrowingOnRatherThanIgnoringIt`——模型是否填 `allowedSkills`（测试断言孩子 `GrantedSkillCount == 1`；`allowedMcpServers` 轴未在门控测试中覆盖）；省略参数意味着拿到父全量，静默失败离线全绿。实测通过。
4. `ARealModel_TitlesTheTaskItDelegates`——模型是否填 `name`；断言 `Name` 不以 `Sub-agent ` 开头且长度 ≤ 60。实测通过（`deepseek-v4-flash`）。
5. `ARealChild_ReportsWhatItSpent`——真实 provider 是否报用量、MAF 是否聚合到 `AgentResponse.Usage`；断言 `TokensUsed > 0` / `InputTokens > 0` / `Duration > 0`，及树上数字一致。实测通过（`deepseek-v4-flash`）。

**未证明**：宿主 UI 线程在一棵树跑着时是否自由。轮询模型倚赖此假设（`PipelineDispatch.RunOnContextAsync` 是 post + await TCS），离线替身同步上下文（`SingleThreadContext` / `CountingUIContext`）只跑自建队列，不是真消息泵；验证需要真 `DispatcherSynchronizationContext`，本仓库暂无该环境。

`AgentHelper.Install` 在缺 `API_KEY_DEEPSEEK` 时直接跳过 agent 初始化，测试进程继续。
