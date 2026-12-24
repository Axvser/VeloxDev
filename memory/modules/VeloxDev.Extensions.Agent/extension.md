# VeloxDev.Extensions.Agent — 扩展

> 配套：`architecture.md`（分层与控制流）、`pipelines.md`、`skills.md`、`mcp.md`、`sub-agents.md`、`dashboard.md`、`native-capabilities.md`。

---

## 一、扩展点地图

| 想加的东西 | 扩展点 | 落在哪个文件 | 是否代码强制 |
|---|---|---|---|
| 一个工作流工具 | `WorkflowAgentToolkit` 加 `private async Task<string> Xxx(...)` + `[Description]`，在 `BuildToolRegistrations` 里用 `Add(类别, R(Xxx, 名字, 权限位, 预算桶?))` 注册 | `Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs` 的 `BuildToolRegistrations` | 是（描述符驱动闸门 / 预算 / 开关） |
| 一个工具类别 | `WorkflowToolCategory` 加 `[Flags]` 位 | `Agent/Workflow/Functions/WorkflowToolCategory.cs` | — |
| 一个技能来源 | 实现 `ISkillSource`（磁盘根目录或自定义来源） | `Agent/Skills/ISkillSource.cs` 的 `ISkillSource` | — |
| 一个管线阶段 | 实现 `IAgentPipelineStage` / 用 `Use(handler)` | `Agent/Pipelines/AgentPipeline.cs` 的 `IAgentPipelineStage`、`AgentPipeline.Use` | — |
| 一个上下文提供者 | `WorkflowAgentScope.SetContextProvider(Func<scope, AIContextProvider>)` | `Agent/Workflow/Scope/WorkflowAgentScope.DynamicAndProviders.cs` 的 `SetContextProvider` | 排在自带 provider 之后、图 scope 工厂之前 |
| 待办清单 / 运行模式 / 上下文压缩 | `SetTodoTracking()` / `SetAgentModes(options)` / `SetContextCompaction(cw, out)` —— 都挂框架自带 provider | `WorkflowAgentScope.DynamicAndProviders.cs` 的 `SetTodoTracking` / `SetAgentModes` / `SetContextCompaction` | 见 `native-capabilities.md`；压缩命名空间 `[Experimental]` |
| 让模型能派子代理 | `SetSubAgents(SubAgentScope)`，子系统用 `SubAgentScope.ForClient(client)` / `ForClientFactory` / `FromFactory` / `FromServices` 造 | `WorkflowAgentScope.DynamicAndProviders.cs` 的 `SetSubAgents`、`Agent/SubAgents/` | 是（窄化 + 树共享账本，见 `sub-agents.md`） |
| 一个 MCP 管理工具 | `McpAgentToolkit` 加方法 + 加入 `ManagementDescriptors` 并在 `BuildRegistrations()` 绑定函数 | `Agent/MCP/McpAgentToolkit.cs` 的 `ManagementDescriptors` / `BuildRegistrations` | 是（描述符同时决定权限、预算与只读集合） |
| 一个 MCP 运行模式 | 枚举 + `GetRuntimeDir` + 装载分支 + 选项白名单 + 描述 | `Agent/MCP/McpServerRunMode.cs`、`McpScope.cs`（见 `mcp.md` §六） | 是 |
| 一个宿主可开关的成员 | 继承 `AgentMemberViewModel` + 实现 `ApplyToScope` | `Agent/Dashboard/AgentMemberViewModel.cs`、`AgentDashboardViewModel.cs` | 是（必须穿透到 scope） |
| 宿主提供只读工具 | `SetQueryTools(promptContext, tools…)` | `WorkflowAgentScope.SetQueryTools` | 是（读桶、不标写预算） |
| 宿主提供任意工具 | `SetTools(promptContext, tools…)` | `WorkflowAgentScope.SetTools` | 是（写桶） |
| 从 graph scope 提供工具 | 实现 `IAgentToolProvider`，注册到 `GraphServices` | `Agent/AgentToolProvider.cs`、`WorkflowAgentScope.EnsureScopedTools` | 物化成 custom-tool 组，预算/授权/prompt 照旧 |
| 从 graph scope 提供领域校验器 | 实现 `IWorkflowTreeValidator` | `Agent/Workflow/Validation/WorkflowValidation.cs` | 与进程级注册表取并集 |
| 从 graph scope 追加管线阶段 | 实现 `IAgentPipelineStage` | `Agent/Pipelines/AgentPipeline.cs`、`WorkflowAgentScope.Pipeline` | 排在四个内置阶段之后、宿主追加阶段之前 |
| 从 graph scope 提供技能来源 | 实现 `ISkillSource`，或 `SetSkills()` 无参重载 | `Agent/Skills/ISkillSource.cs`、`WorkflowAgentScope.SetSkills` | 显式来源先入 |
| 从 graph scope 提供权限 judge / 交互 handler / context provider factory / 工作流加载器 / 媒体转码器 / 子代理工厂 | 实现对应接口并注册到 `GraphServices`（媒体转码器也可放 `ApplicationServices`） | `Agent/AgentInteractionHandlers.cs`、`Agent/Safety/IAgentPermissionJudge.cs`、`Agent/Workflow/IAgentContextProviderFactory.cs`、`Agent/Workflow/IWorkflowLoader.cs`、`Agent/Media/IAgentMediaTranscoder.cs`、`Agent/SubAgents/ISubAgentAgentFactory.cs` | 显式 `Set*` 优先；解析表见 `dependency-injection.md` |
| 转发/拦截会话消息 | `IAgentSessionObserver`（只观察）、`IAgentSessionInterceptor`（返回 null 丢弃，可改写）、`IAgentMessageStore`（逐条 Save，启动时 Load）、`IAgentAuditSink`；注册到 `GraphServices` | `Agent/Sessions/AgentSessionRouter.cs`、`Agent/Sessions/Messages/AgentSessionMessage.cs` | 每 scope 一个 router；session 是传入的 `AgentSessionContext`，不建 DI scope |
| 改写工具参数/结果 | `IAgentToolInterceptor`（`ToolInvocation`，Before/After）与 `IAgentToolResultTransformer`（仅成功结果） | `Agent/Sessions/Messages/AgentSessionMessage.cs`、`Agent/TrackedAIFunction.cs`、`Agent/Pipelines/ToolPipeline.cs` | Before 可写回参数；After 只走成功路径，拒绝/失败走 `ReportToolResultAsync` |
| 改写系统提示 / 注入用户上下文 | `IAgentPromptInterceptor`（两个 prompt builder 的返回值）、`IAgentUserContextProvider`（自动挂 `UserContextAgentProvider`） | `WorkflowAgentScope.ProvideAllContexts` / `ProvideProgressiveContextPrompt` / `CreateContextProviders` | 没有 user provider 时不挂空 provider；自定义工具提示走动态指令 |
| LLM 请求/响应 / 模型选择 | `IAgentChatInterceptor`、`IAgentModelSelector` | `Agent/Sessions/AgentChatClient.cs` | 经 `SetAgentSession` 或 `CreateAgent` 包装的 client 生效 |
| 配置、压缩策略、MCP 服务器、子代理观察、UI context | `AgentConfigViewModel`、`IAgentConfigStore`、`IAgentContextCompactionPolicy`、`IMcpServerProvider`、`ISubAgentObserver`、`IAgentSynchronizationContextProvider`、`IAgentArtifactSink` | `Agent/Configuration/`、`WorkflowAgentScope.EnsureConfig` / `EnsureCompactionFromPolicy` / `SetMcps`、`SubAgentScope.NotifyObservers`、`WorkflowAgentScope.UIContext` / `EffectiveArtifactSink` | 配置 VM 可由 graph scope 注入；store 在首次配置解析时加载、变更时保存；显式 `SetArtifactSink` 优先于 DI sink |
| 宿主自定义 agent 构造 | `IAgentFactory` + `scope.CreateAgent(chatClient, options)` | `Agent/Sessions/AgentChatClient.cs` | 返回的 agent 自动挂 `scope.Pipeline`；绕过 `CreateAgent` 时宿主自己 `SetPipeline` |
| 宿主 UI 从会话路径取对话 | 实现 `IAgentSessionObserver`，把消息映射到宿主转录/面板；demo 的 `DemoSessionObserver` 写 `AgentTranscript` | `Examples/Workflow/Common/Lib/DependencyInjection/DemoSessionObserver.cs`、`AgentHelper.Transcript` | 不要再调 `scope.SetTranscript`（内置 TextPipeline/ToolPipeline 会写第二遍）；UI 线程投递由宿主负责 |
| 从当前位置 fork 独立会话 | `agent.ForkSessionAsync(session)`（MAF 序列化 → 反序列化） | `Agent/Sessions/AgentSessionFork.cs` | 原会话不动；载荷含对话内容，按敏感数据处理 |
| 执行中收到的输入排队 | `AgentMessageQueue`：`EnqueueAsync` / `SendAsync` / `EnqueueOperationAsync` | `Agent/Sessions/AgentMessageQueue.cs`；demo 的 `TreeViewModel.AskAsync` | 一轮一个；fork 与消息共用同一队列；取消/失败清空待发 |
| 宿主接对话记录 | `SetTranscript(AgentTranscript)` | `WorkflowAgentScope.SetTranscript` | 同一实例幂等；换另一个实例抛 `InvalidOperationException` |
| 让模型读写工作流文件 | `SetWorkflowDirectory(dir)` + `SaveWorkflowToFile` / `LoadWorkflowFromFile` | `WorkflowAgentScope`、`WorkflowAgentToolkit.Compiler.cs`、`Agent/Workflow/WorkflowFileSandbox.cs` | 是（未配置目录时不注册；相对路径锁在目录内，链接解析失败拒绝，兄弟文件同过沙箱；读取与内联 `LoadWorkflow` 受 `SetWorkflowFileMaxBytes` 限制） |
| 让模型交付文本产物 | `SetArtifactDirectory(dir)`（或自定义 `SetArtifactSink`）+ `SaveArtifact` | `IAgentArtifactSink`、`DirectoryAgentArtifactSink`、`WorkflowAgentToolkit.Artifacts.cs` | 是（未配置 sink 时不注册；目录 sink 走 `WorkflowFileSandbox`；`overwrite` 默认 false；`Execute` / 写桶） |
| 调整工作流文件读取上限 | `SetWorkflowFileMaxBytes(int)` | `WorkflowAgentScope.SetWorkflowFileMaxBytes` | 默认 64 MiB；`0` = 无上限；同样约束内联 `LoadWorkflow` |
| 出 OpenTelemetry 埋点 | `UseAgentTelemetry(AIAgentBuilder, 源名?, 敏感数据?)` / `SetAgentTelemetry(AIAgent, …)` | `Agent/AgentTelemetryExtensions.cs` | 库不产出埋点，只收束框架接线；宿主自己 `AddSource(源名)` 与持有导出器；默认 `EnableSensitiveData = false` |
| 写工具要人工批准 | 在 `AgentConfigViewModel.PermissionRules` 添加 `Ask` 规则问人 | `ToolPipeline.Confirm` → `WorkflowAgentToolkit.ConfirmMutationAsync` → `AgentPermissionPolicy.Evaluate` | 无 handler 也拒绝（fail-closed）；无会话确认缓存，`AllowOnce` 只放行本次 |

本模块的立场是**代码挡**（`WorkflowAgentScope` 的「Capability gates (enforced in code, not just prompt)」）：

| 闸门 | 默认 | 代码在哪拒 |
|---|---|---|
| `Config.AllowNodeExecution` | `false`（拒绝） | `AgentConfigViewModel.AllowNodeExecution`、`WorkflowAgentScope.AllowNodeExecution`；这些工具跑节点的任意业务代码 |
| `Config.AllowedGenericCommands` | 空集合 = 禁用 | `AgentConfigViewModel.SetAllowedGenericCommands` / `AllowsGenericCommand`、`WorkflowAgentScope.IsGenericCommandAllowed`；名字的 `"Command"` 后缀可省 |
| `SetSelectionHandler` / `SetConfirmationHandler` | 未设处理器（显式或 graph scope）= 不注册 `RequestSelection` / `RequestConfirmation` | `WorkflowAgentToolkit.BuildToolRegistrations` 按 `HasSelectionHandler` / `HasConfirmationHandler` 分叉；`Effective*Handler` 先显式、后 graph scope |
| `McpScope` 的权限接线 | 管理写工具在普通 scope 注册，授权视图只注册读工具；能否执行由 `Configure` 权限位与规则决定 | `WorkflowAgentScope.SetMcps` 把 `PermissionCheck` 接到 `McpScope`；独立时 `McpScope.PermissionGate` 管制 |
| 子代理交互转发到根队列 | 根 scope 共享 `AsyncTasks`，子交互经根队列串行并等待；根 Agent run 等队列空闲才收尾 | `WorkflowAgentScope.AsyncTasks` / `SubAgentScope.TrySpawn` 的 `parent.AsyncTasks.Track` / `WorkflowAgentScope.InvokeSelectionAsync` 与 `ResolveConfirmationCoreAsync` |
| `Config.MaxToolCalls` / `MaxReadToolCalls` / `MaxWriteToolCalls` | 无上限 | `WorkflowAgentToolkit.CheckInvocation`；`BudgetBucket.None` 的 `ResetToolCallLimit` 跳过；token 上限独立检查各层 |
| `Config.MaxToolIterationsPerRequest` | 128 | `CreateAgent` 在宿主没有自带 `FunctionInvokingChatClient` 时用它构造循环；长流程应设到不小于 `Config.MaxToolCalls` |
| `Config.SetToolEnabled` | 全开 | `SelectTools` 的 `.Where` 加 `CheckInvocation` |
| 一个子代理的额度 | 从父取份额 | 授权在 `SubAgentScope.TrySpawn` 夹紧，执行期由 `CheckInvocation` 的根账本分支兜底；根的总数、读/写档与 token 上限约束子树 |
| 权限的确认闸 | 规则命中直接决定 `Deny`/`Ask`/`Allow`；未命中时权限位缺失拒绝；judge 可选 | `ToolPipeline.Confirm` → `WorkflowAgentToolkit.ConfirmMutationAsync`，判定 `AgentPermissionPolicy.Evaluate`；`## Authorized Permissions` 随配置变化 |

**「被关掉」由描述符同时覆盖两层**：`AgentToolRegistry.SelectTools` 按 `AgentToolDescriptor.IgnoreToolSwitch` 与 `IsToolEnabled(Name)` 过滤可见工具，`WorkflowAgentToolkit.CheckInvocation` 对直接调用再拒一次；来源都是 `AgentToolDescriptor`。`ResetToolCallLimit` 的 `IgnoreToolSwitch=true`。

---

## 二、官方做法 vs 看着能编译、但错的捷径

| 想做的事 | 官方做法 | 捷径（能编译，但是错的） |
|---|---|---|
| 让模型用上某套工具 | 挂 provider：`scope.CreateContextProviders()` → `AIAgent` 的 `AIContextProviders` | 把工具塞进 `ChatOptions.Tools`：框架把两者并集且不按名去重，模型收到两遍 |
| 让模型保存/加载大图 | `scope.SetWorkflowDirectory(dir)`，模型用相对路径调 `SaveWorkflowToFile` / `LoadWorkflowFromFile`；宿主在 `TreeChanged` 上重绑 | 让模型走 `SerializeWorkflow("full")` / `LoadWorkflow(json)`：64 KiB 上限会把整份文档换成信封，加载还要模型逐字复述 |
| 让模型低成本反复读图 | `GetWorkflowState(sinceVersion)`：首次 compact 全量，之后带版本取 delta；大图用 `maxNodes`/`nodeOffset` 分页，先看 `skeleton`；大值只给 `{length,hash,readWith}` | 每轮 `ListNodes`/`GetFullTopology` 全量重读；上下文已压缩时仍传版本；拿分页视图算 delta |
| 读回运行结果的大 `data` | `GetCompiledRunStatus(handle, maxDataChars, dataOffset)` 按 canonical JSON 文本分块；结束且读完才退休 | 只调一次然后放弃，句柄留在 `ListCompiledRuns` |
| 读回巨大单值 | `ReadComponentProperty` 按 `runtimeId` + 属性名分块；带 `expectedHash` 防跨版本拼块 | 让模型从 `GetNodeDetail` 一次拿走整段脚本（默认 256 字符后截断） |
| 给模型加指令 | `ChatOptions.Instructions = scope.ProvideProgressiveContextPrompt()`（架构法则）；每轮变化的选中集、输出语言、自定义工具提示、授权块由 provider 自动追加 | 把会变的内容写进 `ChatOptions.Instructions`：那是构造期冻住的一份 |
| 给 Agent 加待办清单 / 运行模式 | `SetTodoTracking()` / `SetAgentModes(options)` 挂框架 provider | 自写一套 todo 工具：框架已有 `todos_*` 与配套文本 |
| 给 Agent 加上下文压缩 | `SetContextCompaction(窗口, 输出上限)`，两个数必须是宿主模型的真实值 | 猜窗口大小（策略拿 `窗口 - 输出上限` 当输入预算）；让公开签名收 `CompactionStrategy`（把宿主拖进 `[Experimental]`） |
| 读 Agent 当前待办 / 模式 | `scope.Todo` / `scope.AgentMode`（框架 provider 的公开访问器） | 自己再 new 一个 provider（拿到第二本账） |
| 让技能、MCP 的工具受预算管 | 交给 `WorkflowAgentScope.BuildToolRegistry` 汇入同一目录，由共享 `ToolPipeline` 包装 | 把子系统工具注册两次（重名抛 `AgentToolRegistrationException`），或自己 `new ToolPipeline(...)` |
| 关掉一个工具 | `Config.SetToolEnabled(name, false)` | 只在宿主侧过滤 `ProvideTools()`：模型侧走 provider 渲染的集合，过滤不掉，且不推进 `Version` |
| 关掉一个技能 | `SkillScope.SetEnabled(name, false)`（推进 `Version`，provider 重渲染） | 直写 `SkillStatusViewModel.IsEnabled`：绕过 `Version` 自增，缓存提示继续送旧文本 |
| 加一个只读工具 | 注册时 `RequiredPermissions = Observe`（或 `Interact`），`BudgetBucket = Read` | 漏设权限位：默认 `None` 视为隐藏；权限位与预算桶分别决定可调用性与读/写上限 |
| 加一个技能工具 | 加进 `SkillAgentToolkit.ToolNames` 与 `BuildRegistrations()` | 另起名字或漏描述符：注册表与 `ToolNames` 必须一致 |
| 加一个子代理工具 | 加进 `SubAgentAgentToolkit.ToolNames` 与 `BuildRegistrations()`（预算桶 `Read`，权限按动作给） | 只加方法不登记描述符：不会被注册表选中 |
| 给模型派子代理的能力 | `scope.SetSubAgents(SubAgentScope.ForClient(client))`，窄化由子系统按父的实时能力算 | 自己 `new WorkflowAgentScope(tree)` 当孩子：不继承父账本、UI 上下文与开关，等于第二棵不受限工作流（见 `sub-agents.md` §二、§三） |
| 写一个 pipeline 阶段 | 实现 `IAgentPipelineStage`，自己 `try/catch` | 靠抛异常中断 run：工具路径上已被 `TrackedAIFunction` 变成工具错误，模型以为工具失败 |
| 在工具体里 await | 不加 `ConfigureAwait(false)` | 加上它：await 后的工作移到线程池，连接校验、`ExecuteNodes` 后续节点、执行引擎都在那里跑 |
| 从后台线程改绑定集合 | 走 scope 的 `Set*`（内部编组） | 直改 `SkillsViewModel.Skills`、`McpStatusViewModel.Servers` 等绑定到 UI 的 `ObservableCollection` |
| 让面板开关生效 | `ApplyToScope` 穿透 | 直接改行的 `IsEnabled` 字段：不触发 `OnIsEnabledChanged`（生成器只挂属性 setter） |
| 加复合工具 | 不加；每个操作是单个组件命令步骤 | 批量工具会绕过或重复提交 Core 的 undo/redo 栈 |
| 给 MCP 自服务配审批 | 在 scope 上 `SetConfirmationHandler`，工作流工具与 MCP 共用 | 在 `McpScope` 上调：`SetMcps` 会无条件顶掉它 |
| 让子代理继承技能 / MCP / todo / 运行模式 | 技能与 MCP 默认继承（省略参数 = 父全量）；todo 与运行模式不继承，要在传给 `SubAgentScope` 的工厂里显式加 | 让子 scope 共享宿主的 `McpScope`：`SetMcps` 顶掉确认处理器，N 个孩子各覆盖一次；应交给孩子 `CreateGrantedView` 造的新 `McpScope` |
| 给子代理它看得见的工具 | 名字来自父能力，孩子侧也真实存在：交互工具先 `GrantInteractionTo` 转交宿主处理器，MCP 工具通过视图键开关 | 只改授权清单：`RequestConfirmation` 在孩子 scope 没有处理器时不提供，清单列出调不通的工具 |

---

## 三、步骤清单

### A. 加一个工作流工具

1. `Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs`：加 `private async Task<string> Xxx(...)`，参数用 `[Description]` 写清；失败抛 `AgentToolException(code, message, details?)`，成功返回 `Ok(...)` 或文档化 JSON。
2. 同一文件在 `BuildToolRegistrations` 里选 `WorkflowToolCategory`，用 `Add(category, R(Xxx, nameof(Xxx), 权限位, 预算桶))` 注册。类别只影响 `ProvideTools(类别)` 的切片；`Composite` 是保留位。`Layout` 只注册 `ArrangeLayout()`，直接走 Core `Tree.Arrange(new WorkflowLayoutOptions())`。工具名必须合法（`[A-Za-z0-9_-]`，1..64，不得占用 `mcp__` 前缀）。
3. 只读工具：`RequiredPermissions = Observe`（或 `Interact`），`BudgetBucket = Read`（`ResetToolCallLimit` 才用 `None`）；`None` 表示对 Agent 隐藏。
4. 若它改变工作流架构法则：只把直接影响模型理解编辑操作的法则写进 `WorkflowAgentScope.AppendArchitectureRules`；权限、开关、预算不写进提示词。
5. 若它属于能力闸门：闸门判定在 `WorkflowAgentScope`（`AllowNodeExecution` / `IsGenericCommandAllowed`），注册条件在 `BuildToolRegistrations`（按 `HasSelectionHandler` / `HasConfirmationHandler` 等决定）。
6. 文档与描述同步：`skills/veloxdev-drive-workflow-with-ai/references/practices/tools.md` 与 `Src/Extensions/VeloxDev.Extensions.Agent/README.md`、csproj `Description`。
7. 测试：`VeloxDev.Extensions.Test` 里按 `ProvideTools().Single(t => t.Name == "…")` 拿工具（范式 `Agent/Workflow/Functions/ToolThreadAffinityTests.cs`）；工具调用助手用同目录 `WorkflowToolInvoker.Invoke`。
8. 若它改几何（位置 / 尺寸 / 层级）：相对移动用 `MoveCommand(new Offset(...))`，不要自己算绝对锚点（`node.Anchor` getter 是缩放坍缩值）；改完补 `RefreshSlotAnchors(node)`（或 `RefreshSlotAnchorsIfEnumSlotNode`，视槽位形状而定）。详见 [geometry-tools.md](geometry-tools.md)。

### B. 给宿主加技能

1. 首选文件来源：`<root>/<name>/SKILL.md` + 可选 `references/`，顶部 YAML frontmatter（`name` kebab-case ≤ 64，`description` ≤ 1024）。
2. 自定义来源实现 `ISkillSource`；需要全文注入时把 `Kind` 设为 `SkillSourceKind.Embedded`。
3. 通过 `SetSkills(root)` / `SetSkills(SkillScope)` 或 graph scope 的 `ISkillSource` 挂接；库本身不携带内置技能资源。

### C. 加一个 pipeline 阶段

1. 选位置：`TextPipeline` 之前（原始事件）、`SharedTools` 之后（已过闸门）。内置顺序为 `TextPipeline → SharedTools → AccountingStage → TokenUsageStage`，之后是图 scope 阶段，最后是宿主 `Use` 追加的阶段。
2. 实现 `IAgentPipelineStage`，或 `pipeline.Use((e, next, ct) => …)`。
3. 在 UI 线程改绑定对象用 `await PipelineDispatch.RunAsync(SynchronizationContext.Current, …)`（`Agent/Pipelines/PipelineDispatch.cs`），不要 fire-and-forget。
4. 订阅 `StageFailed` 观察被隔离的异常。

### D. 加一个 MCP 运行模式 / 打开自服务

见 `mcp.md` §六。要点：枚举、`GetRuntimeDir`、`LoadOneAsync` 装载分支、`EnsureKnownKeys` 白名单、`AddServer` 的 `[Description]`。

### E. 宿主接线（照 `AgentHelper`）

`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs` 是完整接线，顺序：

1. 建 scope：`tree.AsAgentScope().Set…(…)`，先配语言、预算、闸门、子系统。需要文件通道时 `SetWorkflowDirectory(existingDir)`；目录即沙箱，模型只给相对路径，`TreeChanged` 上重绑画布；读取上限用 `SetWorkflowFileMaxBytes`。
2. `scope.SetTranscript(transcript)` 只在宿主自己维护转录时调用，必须在 agent 之前；走 `IAgentSessionObserver` 喂面板的宿主（demo）不调它。
3. 解析模型（`OpenAIClient` → `AsIChatClient`），随即 `scope.SetSubAgents(SubAgentScope.ForClient(client))`（demo 用 `CreateSubAgents` 优先 `SubAgentScope.FromServices(tree)`，再 `SetSubAgentDepth(3)`）。
4. `scope.ProvideProgressiveContextPrompt()` 取架构法则文本，塞进 `ChatOptions.Instructions`。
5. `scope.CreateAgent(chatClient, new ChatClientAgentOptions { ChatOptions = …, AIContextProviders = scope.CreateContextProviders() })` —— 不传 tools；`CreateAgent` 内部包装 session client、挂 `scope.Pipeline`，无需再 `SetPipeline`。
6. 不要再手动注册技能/MCP 管理工具；provider 每轮贡献各自那套，再注册就是每个工具两份。

**`SetSubAgents` 必须在 `CreateContextProviders()` 之前**（`WorkflowAgentScope.SetSubAgents`）：子代理 provider 在 `CreateContextProviders()` 里拼进列表，之后挂只得到一份没有它的 provider 列表。`SetSubAgents` 自己会：把子系统 `Attach` 到 scope（窄化读父实时能力）、传 UI 上下文、用 `SharedTools` 与 `Pipeline` 造 provider；每个 spawn 因此像内置工具一样被计数、拦闸与上报。子系统不持有聊天客户端：`SubAgentScope.ForClient(client)` 只包出孩子用什么模型，自定义工厂就换模型。

**宿主还要给的两件**：`SetSubAgentDepth(3)`（预算只保证终止，深度上限让它可用，见 `sub-agents.md` §二）；`Uninstall` 里的 `DisposeAsync()`（取消并等待在跑的孩子，见 `AgentHelper.Uninstall`）。

---

## 四、联动清单（加一个工具时必须同时看的地方）

| 位置 | 作用 |
|---|---|
| `WorkflowAgentToolkit.BuildToolRegistrations` 的 `Add(类别, R(…))` | 不登记 ⇒ 工具不存在；描述符 `Name` 必须等于 `AIFunction.Name` |
| `WorkflowToolCategory` | 类别只影响切片；新增类别确认 `All` 覆盖 |
| 工具的 `AgentToolDescriptor.BudgetBucket` | 决定读/写预算分档；`None` 只给 `ResetToolCallLimit` |
| `SkillAgentToolkit.BuildRegistrations` / `SubAgentAgentToolkit.BuildRegistrations` / `McpAgentToolkit.BuildRegistrations` | 各来源描述符；技能与子代理全部 `Read`；MCP 管理读工具 `Read`、写工具与服务器工具 `Write` |
| `AgentToolRegistry.SelectTools` 的开关过滤 | 按 `IgnoreToolSwitch` 与 `IsToolEnabled(descriptor.Name)` 过滤；`ResetToolCallLimit` 豁免 |
| 新工具的 `max*` 参数 | 全量列表/日志工具自带分页；全局 `MaxResultChars` 只把整个结果换成提示 |
| 新的 `Set*` 开关（预算、结果上限、token 上限） | 闸门读实时值；`BumpVersion()` 让工具/状态视图刷新 |
| `WorkflowAgentScope.SetWorkflowLoader` / `TreeChanged` | `LoadWorkflow` 换树后宿主重绑画布；demo 的 `DemoWorkflowLoader(target)` 用 `Populate` 原地读入，不需要重绑 |
| `WorkflowAgentScope.AppendArchitectureRules` | 仅当新工具引入改变编辑语义的规则时追加 |
| `skills/veloxdev-drive-workflow-with-ai/references/practices/tools.md`、同目录 `mcp.md`、`SKILL.md` | 公开文档里的工具清单 |
| `Src/Extensions/VeloxDev.Extensions.Agent/README.md` 与 csproj `Description` | 含工具数量描述 |
| `VeloxDev.Extensions.Test/Agent/**` | `ProvideTools()` 按名取工具；改名会让 `Single` 抛、`FirstOrDefault` 静默找不到 |

**`WorkflowAgentToolkit.CreateTools` 与 `CreateAllTools`**：模型用 `CreateTools`（过滤开关），面板与子代理授权用 `CreateAllTools`（含被关掉的工具）。

---

## 五、调用面与已知空接点

| 面 | 位置 | 当前状态 |
|---|---|---|
| `WorkflowAgentScope.BuildDynamicInstructions` | `WorkflowAgentScope.Envelope.cs` | 渲染选中集、输出语言、自定义工具提示、授权权限块；`WorkflowAgentContextProvider.BuildRender` 与 `RefreshRunContext` 调用 |
| `WorkflowAgentScope.ProvideAllContexts` | `ProvideAllContexts` 两个重载 | 仓库内无外部调用者；显式全量选项，宿主样例走渐进模式 |
| `AgentConfigViewModel.PromptLanguage` | `PromptLanguage` | 影响客户类型说明与注册表键；架构法则恒英文；scope 的 `Config` 订阅变化并同步技能源 |
| `McpScope.SetMcpRoot` | `SetMcpRoot` | 仓库内无调用者；`.evn/mcp` 是默认根 |
| `AddMcpServer` 的完整路径 | `McpScope` / `McpAgentToolkit` | 只有测试跑完整路径 |
| `AgentDashboardViewModel` | `Agent/Dashboard/AgentDashboardViewModel.cs` | 有测试、无 UI 消费者；demo 绑的是 `McpScope.Status` |
| `WorkflowToolCategory.Layout` | `WorkflowToolCategory.cs` | 注册单工具 `ArrangeLayout`，用树 helper 的 solver |
| 节点组批量工具 | `WorkflowAgentToolkit.GroupOperations.cs` | Mutation 下的 `DeleteNodes`、`ForkNodes`、`MoveNodes`；每次调用在方法体内把解析出的节点建成一次性 `NodeGroup`（`Tree.SelectGroup(nodes)`）再执行 `Delete()` / `Fork(Offset)` / `Move(Offset)`，工具面不持有组对象；`nodeIndicesJson` 参数是 `JsonElement`，原生数组与 JSON 文本都接受，逐元素严格解析（非法元素报告后跳过，不回落成下标 0），`DeleteNodes`/`ForkNodes` 在提交后核对节点与连线确实落入树中（Core `Submit` 吞异常） |
| `WorkflowToolCategory.Composite` | 同上 | 保留位，无工具注册 |
| `SubAgentScope.SetSubAgentDepth` | `Agent/SubAgents/SubAgentScope.cs` | 生效的深度上限，宿主与 `Config.MaxToolCalls` 一起设（见 §三.E） |
