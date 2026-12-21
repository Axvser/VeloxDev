# VeloxDev.Extensions.Agent — 扩展

> 配套：`architecture.md`（分层与控制流）、`pipelines.md`、`skills.md`、`mcp.md`、`sub-agents.md`、`dashboard.md`、`native-capabilities.md`（框架自带的三条原生能力）。

---

## 一、扩展点地图

| 想加的东西 | 扩展点 | 落在哪个文件 | 是否代码强制 |
|---|---|---|---|
| 一个工作流工具 | `WorkflowAgentToolkit` 里加 `private async Task<string> Xxx(...)` + `[Description]`，在 `BuildToolRegistrations` 里用 `R(Xxx, 名字, 类别, 预算桶)` 加入对应 `WorkflowToolCategory` | `Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs`（`BuildToolRegistrations`） | 是（描述符驱动闸门 / 预算 / 开关） |
| 一个工具类别 | `WorkflowToolCategory` 加 `[Flags]` 位 | `Agent/Workflow/Functions/WorkflowToolCategory.cs` | — |
| 一个技能来源 | 实现 `ISkillSource`（磁盘根目录或自定义来源） | `Agent/Skills/ISkillSource.cs` 的 `ISkillSource` | — |
| 一个管线阶段 | 实现 `IAgentPipelineStage` / `Use(handler)` | `Agent/Pipelines/AgentPipeline.cs` 的 `IAgentPipelineStage`、`Use(handler)` | — |
| 一个上下文提供者 | `WorkflowAgentScope.SetContextProvider(Func<scope, AIContextProvider>)` | `Agent/Workflow/Scope/WorkflowAgentScope.Main.cs` 的 `SetContextProvider` | 顺序固定在自带的三片之后 |
| 待办清单 / 运行模式 / 上下文压缩 | `SetTodoTracking()` / `SetAgentModes(options)` / `SetContextCompaction(cw, out)` —— **都是挂框架自带的 provider** | `Agent/Workflow/Scope/WorkflowAgentScope.Main.cs` 的 `SetTodoTracking` / `SetAgentModes` / `SetContextCompaction` | 见 `native-capabilities.md`；压缩那条的 MAF 命名空间是 `[Experimental]` |
| 让模型能派子代理 | `SetSubAgents(SubAgentScope)`，子系统本身用 `SubAgentScope.ForClient(client)`（或自定义工厂）造 | `Agent/Workflow/Scope/WorkflowAgentScope.Main.cs` 的 `SetSubAgents`、`Agent/SubAgents/` | 是（窄化 + 树共享账本，见 `sub-agents.md`） |
| 一个 MCP 管理工具 | `McpAgentToolkit` 加方法 + 加进 `ManagementDescriptors` 并在 `BuildRegistrations()` 绑定函数 | `Agent/MCP/McpAgentToolkit.cs` 的 `ManagementDescriptors` / `BuildRegistrations` | 是（描述符同时决定分类、预算与只读集合） |
| 一个 MCP 运行模式 | 枚举 + `GetRuntimeDir` + 装载分支 + 选项白名单 + 提示文案 | `Agent/MCP/McpScope.cs`（见 `mcp.md` §六） | 是 |
| 一个宿主可开关的成员 | 继承 `AgentMemberViewModel` + `ApplyToScope` | `Agent/Dashboard/AgentMemberViewModel.cs` 的 `AgentMemberViewModel`、`ApplyToScope` | 是（必须穿透到 scope） |
| 宿主提供只读工具 | `SetQueryTools(promptContext, tools…)` | `WorkflowAgentScope.SetQueryTools` | 是（计入读预算） |
| 宿主提供任意工具 | `SetTools(promptContext, tools…)` | `WorkflowAgentScope.SetTools` | 是（计入写预算） |
| 从 graph scope 提供工具 | 实现 `IAgentToolProvider`，注册到 `GraphServices` | `Agent/AgentToolProvider.cs`、`WorkflowAgentScope.EnsureScopedTools` | 物化成普通 custom-tool 组，预算/授权/prompt 全部照旧 |
| 从 graph scope 提供领域校验器 | 实现 `IWorkflowTreeValidator` | `Agent/Workflow/Validation/WorkflowValidation.cs` | 与进程级注册表取并集 |
| 从 graph scope 追加管线阶段 | 实现 `IAgentPipelineStage` | `Agent/Pipelines/AgentPipeline.cs`、`WorkflowAgentScope.Pipeline` | 排在四个框架阶段之后 |
| 从 graph scope 提供技能来源 | 实现 `ISkillSource`，或 `SetSkills()` 无参重载 | `Agent/Skills/ISkillSource.cs`、`WorkflowAgentScope.SetSkills` | 显式来源先入 |
| 从 graph scope 提供权限 judge / 交互 handler / context provider factory / 工作流加载器 / 媒体转码器 / 子代理工厂 | 实现对应接口并注册到 `GraphServices`（媒体转码器也可放 `ApplicationServices`） | `Agent/AgentInteractionHandlers.cs`、`Agent/Safety/IAgentPermissionJudge.cs`、`Agent/Workflow/IAgentContextProviderFactory.cs`、`Agent/Workflow/IWorkflowLoader.cs`、`Agent/Media/IAgentMediaTranscoder.cs`、`Agent/SubAgents/ISubAgentAgentFactory.cs` | 显式 `Set*` 优先；解析表见 `dependency-injection.md` |
| 转发/拦截会话消息（系统上下文、用户消息、reasoning、tool call/result、LLM 文本、媒体、usage、turn 边界） | `IAgentSessionObserver`（只观察）、`IAgentSessionInterceptor`（返回 null 丢弃，可改写）、`IAgentMessageStore`（逐条 Save，启动时 Load）、`IAgentAuditSink`；注册到 `GraphServices` | `Agent/Sessions/AgentSessionRouter.cs`、`Agent/Sessions/Messages/AgentSessionMessage.cs` | 每 scope 一个 router；session 是传入的 `AgentSessionContext`，不是 DI scope |
| 改写工具参数/结果 | `IAgentToolInterceptor`（完整 `ToolInvocation`，Before/After）与 `IAgentToolResultTransformer`（仅成功结果） | `Agent/Sessions/Messages/AgentSessionMessage.cs`、`Agent/TrackedAIFunction.cs`、`Agent/Pipelines/ToolPipeline.cs` | 参数写回 `AIFunctionArguments`；After 只改成功路径，拒绝/失败走 `ReportToolResultAsync` |
| 改写系统提示 / 注入用户上下文 | `IAgentPromptInterceptor`（两个 prompt builder 的返回值）、`IAgentUserContextProvider`（自动挂 `UserContextAgentProvider`） | `WorkflowAgentScope.ProvideAllContexts` / `ProvideProgressiveContextPrompt` / `CreateContextProviders` | 没有 user provider 时不挂空 provider；自定义工具提示走动态指令 |
| LLM 请求/响应 / 模型选择 | `IAgentChatInterceptor`、`IAgentModelSelector` | `Agent/Sessions/AgentChatClient.cs` | 只有 `SetAgentSession` 或 `CreateAgent` 包过的 client 才生效 |
| 配置、压缩策略、MCP 服务器、子代理观察、UI context | `AgentConfigViewModel`、`IAgentConfigStore`、`IAgentContextCompactionPolicy`、`IMcpServerProvider`、`ISubAgentObserver`、`IAgentSynchronizationContextProvider`、`IAgentArtifactSink` | `WorkflowAgentScope.EnsureConfig` / `EnsureCompactionFromPolicy` / `SetMcps`、`SubAgentScope.NotifyObservers`、`UIContext`、`EffectiveArtifactSink` | 配置 VM 为 DI 单例（权限、规则、语言、预算、节点执行、通用命令、工具开关）；store 在加载 Agent 时 `Load()`、变更时 `Save()`；显式 `SetArtifactSink` 优先于 DI sink |
| 宿主自定义 agent 构造 | `IAgentFactory` + `scope.CreateAgent(chatClient, options)` | `Agent/Sessions/AgentChatClient.cs` | 返回的 agent 统一挂 `scope.Pipeline`；不调 `CreateAgent` 的宿主需自己 `SetPipeline` |
| 宿主 UI 从会话路径取对话 | 实现 `IAgentSessionObserver`，把消息映射到宿主自己的转录/面板；demo 的 `DemoSessionObserver` 写 `AgentTranscript` | `Examples/Workflow/Common/Lib/DependencyInjection/DemoSessionObserver.cs`、`AgentHelper.Transcript` | **不要同时调 `scope.SetTranscript`**：内置 TextPipeline/ToolPipeline 会写第二遍；UI 线程投递由宿主自己负责 |
| 从当前位置 fork 一个独立会话 | `agent.ForkSessionAsync(session)`（MAF 序列化 → 反序列化） | `Agent/Sessions/AgentSessionFork.cs` | 原会话不动；载荷含对话内容，按敏感数据处理 |
| 执行中收到的输入排队 | `AgentMessageQueue`：`EnqueueAsync` / `SendAsync` / `EnqueueOperationAsync` | `Agent/Sessions/AgentMessageQueue.cs`；demo 的 `TreeViewModel.AskAsync` | 一轮只跑一个；fork 与消息共用同一条队列；取消/失败清空待发 |
| 宿主接对话记录 | `SetTranscript(AgentTranscript)` | `WorkflowAgentScope.SetTranscript` | **只能设一次**，重复抛 `InvalidOperationException` |
| 让模型读写工作流文件 | `SetWorkflowDirectory(dir)` + `SaveWorkflowToFile` / `LoadWorkflowFromFile` | `WorkflowAgentScope`、`WorkflowAgentToolkit`、`Agent/Workflow/WorkflowFileSandbox.cs` | 是（未配置目录时两个工具不注册；相对路径锁在目录内，链接解析失败拒绝，兄弟文件同过沙箱；读取与内联 `LoadWorkflow` 受 `SetWorkflowFileMaxBytes` 限制） |
| 让模型交付文本产物 | `SetArtifactDirectory(dir)`（或自定义 `SetArtifactSink`）+ `SaveArtifact` | `IAgentArtifactSink`、`DirectoryAgentArtifactSink`、`WorkflowAgentToolkit.Artifacts.cs` | 是（未配置 sink 时工具不注册；目录 sink 走 `WorkflowFileSandbox`；`overwrite` 默认 false；`Execute` / 写桶） |
| 调整工作流文件读取上限 | `SetWorkflowFileMaxBytes(int)` | `WorkflowAgentScope.SetWorkflowFileMaxBytes` | 默认 64 MiB；`0` = 无上限；同样约束 `LoadWorkflow` 的内联文档 |
| 出 OpenTelemetry 埋点 | `UseAgentTelemetry(AIAgentBuilder, 源名?, 敏感数据?)` / `SetAgentTelemetry(AIAgent, …)` | `AgentTelemetryExtensions.cs` | 库自己**不产出任何埋点**，只是把框架的接线收成一次调用；宿主仍须自己 `AddSource(源名)` 与持有导出器。默认 `EnableSensitiveData = false` |
| 写工具要人工批准 | 由权限规则决定：在 `AgentConfigViewModel.PermissionRules` 添加 `Ask` 规则把对应调用问人 | `ToolPipeline.Confirm` → `WorkflowAgentToolkit.ConfirmMutationAsync` → `EvaluateOnce` / `AgentPermissionPolicy.Evaluate` | **没有 handler 也拒绝**（fail-closed）；无会话确认缓存，`AllowOnce` 只放行本次 |

本模块的立场是**代码挡**（`WorkflowAgentScope` 的「Capability gates (enforced in code, not just prompt)」小节标题就是这句话）：

| 闸门 | 默认 | 代码在哪拒 |
|---|---|---|
| `Config.AllowNodeExecution` | **`false`（拒绝）** | `AgentConfigViewModel.AllowNodeExecution`、scope 代理 `AllowNodeExecution`。这些工具跑**节点的任意业务代码**，「Security is enforced here, not in prompt prose」 |
| `Config.AllowedGenericCommands` | **空集合 = 完全禁用** | `AgentConfigViewModel.SetAllowedGenericCommands` / `AllowsGenericCommand`、scope 代理 `IsGenericCommandAllowed`。名字的 `"Command"` 后缀可省 |
| `SetSelectionHandler` / `SetConfirmationHandler` | 未设对应处理器（显式或 graph scope）= 不注册 `RequestSelection` / `RequestConfirmation` | 注册处 `WorkflowAgentToolkit.BuildToolRegistrations` 按 `HasSelectionHandler` / `HasConfirmationHandler` 分叉；`Effective*Handler` 先显式、后 graph scope |
| `McpScope` 的权限接线 | 两个写工具永远注册，能否执行由 `Configure` 权限位与规则决定 | `WorkflowAgentScope.SetMcps` 把 `PermissionCheck` 接到 `McpScope`；独立时 `McpScope.PermissionGate` 管制；`McpAgentToolkit.CreateTools` 注册全部工具 |
| 子代理交互转发到根队列 | 根 scope 共享 `AsyncTasks`，子交互经根队列串行并等待；根 Agent run 等队列空闲才收尾 | `WorkflowAgentScope.AsyncTasks` / `SubAgentScope.TrySpawn` 的 `Track` / `WorkflowAgentScope.InvokeSelectionAsync` 与 `ResolveConfirmationCoreAsync` |
| `Config.MaxToolCalls` / `MaxReadToolCalls` / `MaxWriteToolCalls` | 无上限 | `WorkflowAgentToolkit.CheckInvocation`。调用数与记账始终生效；token 上限独立生效 |
| `Config.MaxToolIterationsPerRequest` | 128（MAF 原生 40） | `CreateAgent` 在没有宿主自带 `FunctionInvokingChatClient` 时用它构造循环；长流程应设到不小于 `Config.MaxToolCalls`。到限时最后一批调用不执行，这一轮以空助手结束 |
| `Config.SetToolEnabled` | 全开 | `SelectTools` 的 `.Where` **加** `CheckInvocation` 的第一条 |
| **一个子代理的额度** | 从父那里取一份**份额**，不是独立预算 | 授权在 `SubAgentScope.TrySpawn` 就被夹紧，执行期由 `CheckInvocation` 的根账本分支兜底；根的总数、读/写档与 token 上限同样约束子树 |
| 权限的确认闸 | 规则命中直接决定 `Deny`/`Ask`/`Allow`；未命中时权限位缺失拒绝；judge 可选 | `ToolPipeline.Confirm` → `WorkflowAgentToolkit.ConfirmMutationAsync`，判定 `AgentPermissionPolicy.Evaluate`；提示词的 `## Authorized Permissions` 随 `AgentConfigViewModel` 变化 |

**「被关掉」由描述符同时覆盖两层**：`AgentToolRegistry.SelectTools` 按 `AgentToolDescriptor.IgnoreToolSwitch` 与 `IsToolEnabled(Name)` 过滤可见工具，`WorkflowAgentToolkit.CheckInvocation` 对直接调用再拒一次；两个来源都是 `AgentToolDescriptor`，内置、技能、子代理与 MCP 工具一致生效。`ResetToolCallLimit` 的 `IgnoreToolSwitch=true`。

---

## 二、官方做法 vs 看着能编译、但错的捷径

| 想做的事 | 官方做法 | 捷径（能编译，但是错的） |
|---|---|---|
| 让模型用上某套工具 | 挂 provider：`scope.CreateContextProviders()` → `AIAgent` 的 `AIContextProviders` | 把工具塞进 `ChatOptions.Tools`。框架把两者**并集且不按名去重** ⇒ 模型收到两遍（`WorkflowAgentContextProvider` 的类注释） |
| 让模型保存/加载大图 | `scope.SetWorkflowDirectory(dir)`，模型用相对路径调 `SaveWorkflowToFile` / `LoadWorkflowFromFile`；宿主在 `TreeChanged` 上重绑 | 继续让模型走 `SerializeWorkflow(full)` / `LoadWorkflow(json)`：64 KiB 上限会把整份文档换成信封，加载还要模型逐字复述 |
| 让模型低成本地反复读图 | `GetWorkflowState(sinceVersion)`：首次 compact 全量，之后带版本取 delta；大图用 `maxNodes`/`nodeOffset` 分页，先看 `skeleton`；大值只给 `{length,hash,readWith}` | 每轮 `ListNodes`/`GetFullTopology` 全量重读；只传版本号、上下文已压缩时仍按 delta 处理；拿分页视图去算 delta |
| 读回运行结果的大 `data` | `GetCompiledRunStatus(handle, maxDataChars, dataOffset)` 按 canonical JSON 文本分块；结束且读完才退休 | 只调一次 `GetCompiledRunStatus` 然后放弃大结果，句柄留在 `ListCompiledRuns` 里 |
| 读回一个巨大的单值 | `ReadComponentProperty` 按 `runtimeId` + 属性名分块；带 `expectedHash` 防跨版本拼块 | 让模型从 `GetNodeDetail` 里一次拿走整段脚本（默认 256 字符后已截断） |
| 给模型加指令 | `ChatOptions.Instructions = scope.ProvideProgressiveContextPrompt()`（只含架构法则）。**每轮变化的选中集、输出语言与自定义工具提示由 `BuildDynamicInstructions()` 渲染**，provider 自动追加 | 把会变的东西也写进 `ChatOptions.Instructions`：那是构造期冻住的一份 |
| 给 Agent 加待办清单 / 运行模式 | `SetTodoTracking()` / `SetAgentModes(options)` —— **挂框架自带的** | 自己写一套 todo 工具：MAF 已经给了 `todos_*` 与配套的提示文本 |
| 给 Agent 加上下文压缩 | `SetContextCompaction(窗口, 输出上限)`，两个数必须是**宿主模型的真实值** | ① 猜一个窗口大小 —— 策略拿 `窗口 - 输出上限` 当输入预算，猜错就在错误的时刻压缩；② 让签名收 `CompactionStrategy` —— 那会把宿主拖进 `[Experimental]` 命名空间 |
| 读 Agent 当前的待办 / 模式 | `scope.Todo` / `scope.AgentMode`（框架 provider 的公开访问器） | 自己再 new 一个 provider —— 拿到的是**第二本账**，与模型实际看到的那份无关 |
| 让技能、MCP 的工具受预算管 | 什么都不做：`WorkflowAgentScope.BuildToolRegistry` 把内置、自定义、技能、子代理与 MCP 工具汇入同一目录，再由工作流 provider 用共享 `ToolPipeline` 包装 | 把子系统工具注册两次（注册表重名会抛 `AgentToolRegistrationException`），或自己 `new ToolPipeline(...)` |
| 关掉一个工具 | `Config.SetToolEnabled(name, false)` | 只在宿主侧过滤 `ProvideTools()` 的结果。模型那一侧走的是 provider 渲染的集合，过滤不掉，而且不推进 `Version` ⇒ 缓存不失效 |
| 关掉一个技能 | `SkillScope.SetEnabled(name, false)` —— 它会推 `Version`，provider 重渲染 | 直写 `SkillStatusViewModel.IsEnabled` —— 绕过 `Version` 自增，缓存的提示继续送旧文本（`AgentMemberViewModel` 的类注释） |
| 加一个「只读」工具 | 注册时给 `AgentToolDescriptor` 设 `RequiredPermissions = Observe`（或 `Interact`）与 `BudgetBucket = AgentToolBudgetBucket.Read` | 权限位决定是否可调用，预算桶决定读/写上限；RequiredPermissions 默认 None 会被视为隐藏，必须显式声明 |
| 加一个技能工具 | 加进 `SkillAgentToolkit.ToolNames` 与 `SkillAgentToolkit.BuildRegistrations()` | 另起一套名字或漏掉描述符 —— 注册表与 `ToolNames` 必须一致 |
| 加一个子代理工具 | 加进 `SubAgentAgentToolkit.ToolNames` 与 `BuildRegistrations()`（预算桶 `Read`，权限位按动作给） | 只加方法不登记描述符 —— 不会被注册表选中 |
| 给模型派子代理的能力 | `scope.SetSubAgents(SubAgentScope.ForClient(client))`，窄化由子系统按父的实时能力算 | 自己 `new WorkflowAgentScope(tree)` 当孩子 —— 它**不**继承父的账本、UI 上下文与开关，等于给了模型一个能力不受限的第二棵工作流（见 `sub-agents.md` §二、§三） |
| 写一个 pipeline 阶段 | 实现 `IAgentPipelineStage`，自己 `try/catch` | 靠抛异常中断 run。工具路径上它已经被 `TrackedAIFunction` 的 `catch` 变成**工具错误**，模型会以为工具失败（`AgentPipeline.PublishAsync`） |
| 在工具体里 await | 什么都不写（不要加 `ConfigureAwait(false)`） | 加上它 —— 会把 await 之后的工作挪到线程池，而连接校验、`ExecuteNodes` 的第二个节点、执行引擎都在那里跑（`TrackedAIFunction.cs` 的注释） |
| 从后台线程改绑定的集合 | 走 scope 的 `Set*`（内部编组） | 直改 —— `SkillsViewModel.Skills`、`McpStatusViewModel.Servers` 是绑到宿主 UI 的 `ObservableCollection`（`SkillStatusViewModel.cs` 的 `SkillsViewModel.skills`、`McpStatusViewModel.cs` 的 `servers`） |
| 让面板开关生效 | `ApplyToScope` 穿透 | 直接改行的 `IsEnabled` 字段不触发 `OnIsEnabledChanged`（生成器只挂在属性 setter 上） |
| 加一个复合工具 | 不加 —— 每个操作都是单个组件命令步骤 | 加一个「批量做 N 件事」的工具：会**绕过或重复提交** Core 的 undo/redo 栈（`CreateAllTools` 的「No composite/bundled tools」注释） |
| 给 MCP 自服务配审批 | 在 **scope** 上调 `SetConfirmationHandler`（`WorkflowAgentScope.SetConfirmationHandler`），工作流工具与 MCP 共用它 | 在 `McpScope` 上调 —— `SetMcps` 会**无条件顶掉**它（`WorkflowAgentScope.SetMcps` 的注释明说「A handler set directly on the MCP scope is replaced by this」） |
| 让子代理继承技能 / MCP / todo / 运行模式 | 技能与 MCP **默认就继承**（省略参数 = 父的全量）；todo 与运行模式**不继承** —— 它们是宿主在工厂里定的静态形状，不由模型每次 spawn 决定。要给孩子加，就在传给 `SubAgentScope` 的工厂里显式加 | 让子 scope 共享宿主的 `McpScope` —— `SetMcps` 会顶掉宿主设的确认处理器，N 个孩子各挂一次就各覆盖一次；交给孩子的是 `CreateGrantedView` 造的新 `McpScope`（`sub-agents.md` §3.2、§七） |
| 给子代理一把它「看得见」的工具 | 名字从父的能力里来，**并且**孩子自己那一侧真的存在它 —— 交互工具要先 `GrantInteractionTo` 转交宿主的处理器，MCP 工具要能通过视图的键开关 | 只改授权清单。`RequestConfirmation` 在孩子 scope 上没有处理器就**不会被提供**，清单于是列出两把永远调不通的工具（`sub-agents.md` §4.1） |

---

## 三、步骤清单

### A. 加一个工作流工具

1. `Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs`：加一个 `private async Task<string> Xxx(...)`，参数上用 `[Description]` 写清每个参数；失败抛 `AgentToolException(code, message, details?)`，成功返回 `Ok(...)` 或文档化 JSON。
2. 同一个文件，在 `BuildToolRegistrations` 里选一个 `WorkflowToolCategory`，用 `R(Xxx, nameof(Xxx), 权限类别, 预算桶)` 注册描述符与 `AIFunction`。**类别只影响 `ProvideTools(类别)` 的切片**；`Composite` 是保留位。`Layout` 只注册 `ArrangeLayout()`，它直接走 Core `Tree.Arrange(new WorkflowLayoutOptions())`，不要在 toolkit 里另写布局算法或暴露求解器参数。工具名必须是合法 canonical name（`[A-Za-z0-9_-]`，≤64，且不得占用 `mcp__` 前缀）。
3. **若它是只读的**：`RequiredPermissions` 用 `Observe`（或 `Interact`），`BudgetBucket` 用 `Read`（`ResetToolCallLimit` 才用 `None`）；`None` 表示对 Agent 隐藏。
4. **若它改变工作流架构法则**：只把直接影响模型理解编辑操作的法则写进 `WorkflowAgentScope.AppendArchitectureRules`（当前六条）。权限、开关、预算不写进提示词。
5. **若它属于某个能力闸门**：闸门判定在 `WorkflowAgentScope`（`AllowNodeExecution` / `IsGenericCommandAllowed`），注册条件在 `BuildToolRegistrations`（如按 `HasSelectionHandler` / `HasConfirmationHandler` 决定是否注册交互工具）。
6. 文档同步：`skills/veloxdev-drive-workflow-with-ai/references/practices/tools.md` 与 `Src/Extensions/VeloxDev.Extensions.Agent/README.md`（README 里写着工具数量，`Description` 属性里也有）。
7. 测试：`VeloxDev.Extensions.Test` 里按 `ProvideTools().Single(t => t.Name == "…")` 拿工具（`Agent/Workflow/Functions/ToolThreadAffinityTests.cs` 是范式）。`ProvideTools()` 是「公开注册路径」（`WorkflowLifecycleFidelityTests` 的类注释）；工具调用助手现有一份共用的 `WorkflowToolInvoker.Invoke`（同目录）。
8. **若它改几何**（位置 / 尺寸 / 层级）：相对移动用 `MoveCommand(new Offset(...))` 而不是自己算绝对锚点（`node.Anchor` 的 getter 是缩放坍缩值，读回来再写回去必错），改完补 `RefreshSlotAnchors(node)` —— 否则节点卡片动了、线还停在旧端点。**详见 [geometry-tools.md](geometry-tools.md)。**

### B. 给宿主加技能

1. 首选文件来源：`<root>/<name>/SKILL.md` + 可选 `references/`，顶部 YAML frontmatter（`name` kebab-case ≤ 64，`description` ≤ 1024）。
2. 自定义来源实现 `ISkillSource`；需要全文注入时把 `Kind` 设为 `SkillSourceKind.Embedded`。
3. 通过 `SetSkills(root)` / `SetSkills(SkillScope)` 或 graph scope 的 `ISkillSource` 挂接；库本身不携带内置技能资源。

### C. 加一个 pipeline 阶段

1. 选位置：`TextPipeline` 之前（看原始事件）、`SharedTools` 之后（看已经被闸门处理过的）。组合在 `WorkflowAgentScope.Pipeline`。
2. 实现 `IAgentPipelineStage`，或 `pipeline.Use((e, next, ct) => …)`。
3. 要在 UI 线程上改绑定对象就 `await PipelineDispatch.RunAsync(SynchronizationContext.Current, …)`（`Agent/Pipelines/PipelineDispatch.cs`），**不要** fire-and-forget。
4. 想被宿主看见异常就订阅 `StageFailed`。

### D. 加一个 MCP 运行模式 / 打开自服务

见 `mcp.md` §六。要点：枚举、`GetRuntimeDir`、装载分支、`EnsureKnownKeys` 白名单、`AddServer` 的 `[Description]`，这几处。

### E. 宿主接线（照着做的那一份）

`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs` 是完整的一份官方接线，顺序不能换：

1. 建 scope：`tree.AsAgentScope().Set…(…)`，**先**把语言、预算、闸门、子系统都配好。需要文件通道时再
   `SetWorkflowDirectory(existingDir)`；目录即沙箱，模型只给相对路径，`TreeChanged` 上仍要重绑画布；读取上限用
   `SetWorkflowFileMaxBytes`（默认 64 MiB）。
2. `scope.SetTranscript(transcript)` —— **必须在 agent 存在之前**，因为 scope 是从它组合出 stage 链的（`scope.SetTranscript(helper.Transcript)`）。
3. 解析模型（`OpenAIClient` → `AsIChatClient`），随即 `scope.SetSubAgents(SubAgentScope.ForClient(client))`（`SubAgentScope.ForClient(chatClient).SetSubAgentDepth(3)` 与 `scope.SetSubAgents(...)`）。
4. `scope.ProvideProgressiveContextPrompt()` 取架构法则文本，塞进 `ChatOptions.Instructions`。
5. `chatClient.AsAIAgent(new ChatClientAgentOptions { ChatOptions = …, AIContextProviders = scope.CreateContextProviders() })` —— **不传 tools**。
6. `agent.SetPipeline(scope.Pipeline)`。
7. **不要**再手动注册技能/MCP 的管理工具。`AgentHelper.ProvideAgent` 里「The MCP and skill management tools are no longer registered here」那段注释把这条写死了：provider 每轮贡献自己那套，再注册一遍就是每个工具两份。

**第 3 步的文本只是架构法则。** 选中集、输出语言与自定义工具提示由 provider 每轮渲染；权限位/规则、节点执行闸门与调用上限都是纯运行期策略，不进入提示词。技能、MCP、子代理与原生工具提示由各自 provider 每轮渲染。

**`SetSubAgents` 必须排在第 5 步之前**（`WorkflowAgentScope.SetSubAgents`）：子代理 provider 是在 `CreateContextProviders()` 里拼进列表的，之后挂只会得到一份没有它的 provider 列表 —— 子系统本身没坏，但模型一个派发工具都拿不到。`SetSubAgents` 自己会做三件事，宿主不用管：把子系统 `Attach` 到这个 scope（窄化要读父的**实时**能力）、把 scope 的 UI 上下文传下去（`SetSynchronizationContext` 的传播）、用 `SharedTools` 与 `Pipeline` 造 provider —— **所以每个 spawn 都像内置工具一样被计数、被闸门拦、被上报**。子系统本身**不持有聊天客户端**：`SubAgentScope.ForClient(client)` 只是把「孩子跑哪个模型」这件事包成一个工厂，自定义工厂就换模型。

**宿主还要给的两件东西**（demo 这一份都给了）：`SetSubAgentDepth(3)` —— 预算只保证**终止**，`Config.MaxToolCalls = 200` 允许一条 199 层深的链，深度上限才是让它有用的那一个（`sub-agents.md` §二）；以及 `Uninstall` 里的 `DisposeAsync()` —— 在跑的孩子被取消并**等待**：工具调用编组在宿主的 dispatcher 上，拆了树再往上 post 就是往一个不存在的泵里投递（`AgentHelper.Uninstall`）。

---

## 四、联动清单（加一个工具时必须同时看的地方）

| 位置 | 为什么 |
|---|---|
| `WorkflowAgentToolkit.BuildToolRegistrations` 的 `Add(类别, R(…))` | 不登记 ⇒ 工具不存在；描述符的 `Name` 还必须等于 `AIFunction.Name` |
| `WorkflowToolCategory` | 类别只影响切片；新增类别要确认 `All` 覆盖到它 |
| 工具的 `AgentToolDescriptor.BudgetBucket` | 决定读/写预算分档；`None` 只给 `ResetToolCallLimit` |
| `SkillAgentToolkit.BuildRegistrations` / `SubAgentAgentToolkit.BuildRegistrations` / `McpAgentToolkit.BuildRegistrations` | 各自来源的描述符注册；技能与子代理全部 `Read` 桶，MCP 管理读工具 `Read`、写工具与服务器工具 `Write` |
| `AgentToolRegistry.SelectTools` 的开关过滤 | 按描述符 `IgnoreToolSwitch` 与 `IsToolEnabled(descriptor.Name)` 过滤；`ResetToolCallLimit` 豁免 |
| 新工具的 `max*` 参数 | 返回全量列表/日志的工具必须自带分页；全局 `MaxResultChars` 只会把整个结果换成一句提示 |
| 新的 `Set*` 开关（预算、结果上限、token 上限） | 闸门读实时值；`BumpVersion()` 让工具/状态视图刷新，不用于生成提示词叙述 |
| `WorkflowAgentScope.SetWorkflowLoader` / `TreeChanged` | `LoadWorkflow` 换树后宿主必须重绑画布；不订阅事件就还在画旧树。demo 的 `DemoWorkflowLoader(target)` 用 `Populate` 原地读入，所以 demo 不需要重绑 |
| `WorkflowAgentScope.AppendArchitectureRules` | 仅当新工具引入直接改变编辑语义的架构法则时才追加 |
| `skills/veloxdev-drive-workflow-with-ai/references/practices/tools.md`、同目录 `mcp.md`、`SKILL.md` | 公开文档里的工具清单 |
| `Src/Extensions/VeloxDev.Extensions.Agent/README.md` 与 csproj 的 `Description` | 里面有会过期的工具数量 |
| `VeloxDev.Extensions.Test/Agent/**` | `ProvideTools()` 按名取工具；改名会让测试静默找不到（`Single` 会抛，`FirstOrDefault` 不会） |

**`WorkflowAgentToolkit.CreateTools` 与 `CreateAllTools` 的差别**：宿主 UI 要用 `CreateAllTools`（要看得到被关掉的工具），模型要用 `CreateTools`（过滤后）。**两个都存在，任一处选错都会出错。**

---

## 五、死扩展点

| 面 | 位置 | 实际状态 |
|---|---|---|
| `WorkflowAgentScope.BuildDynamicInstructions()` | `BuildDynamicInstructions` | **活的钩子**：渲染选中集、输出语言和自定义工具提示。`WorkflowAgentContextProvider.BuildRender` 是唯一调用它 |
| `WorkflowAgentScope.ProvideAllContexts` | `ProvideAllContexts` 的两个重载 | **仓库内无外部调用者**；是显式全量选项（架构法则 + 框架/客户类型说明），宿主样例走精简的渐进模式 |
| `AgentConfigViewModel.PromptLanguage` | `PromptLanguage` | 影响客户类型说明与注册表键；架构法则恒英文；scope 的 `Config` 订阅变化并同步技能源 |
| `McpScope.SetMcpRoot` | `SetMcpRoot` | 仓库内无调用者；`.evn/mcp` 是唯一用到的根 |
| `AddMcpServer` 的完整路径 | `McpScope` | 只有测试在跑 |
| `AgentDashboardViewModel` | `Agent/Dashboard/AgentDashboardViewModel.cs` | 有测试、**无 UI 消费者**；三个 demo 绑的是 `McpScope.Status` |
| `WorkflowToolCategory.Layout` | `Agent/Workflow/Functions/WorkflowToolCategory.cs` | 已注册单工具 `ArrangeLayout`，使用树 helper 的 solver |
| `WorkflowToolCategory.Composite` | 同上 | 保留位，无工具注册 |
| `SubAgentScope.SetSubAgentDepth` | `Agent/SubAgents/SubAgentScope.cs` 的 `SetSubAgentDepth` | **不是死代码**；宿主应与 `Config.MaxToolCalls` 一起设（见 §三.E） |
