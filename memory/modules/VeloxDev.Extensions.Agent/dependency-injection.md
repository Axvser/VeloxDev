# VeloxDev.Extensions.Agent — 服务注入

> 代码：`Agent/AgentServiceLookup.cs` 与各 seam 解析点。容器实现在 `Src/Extensions/VeloxDev.Extensions.DependencyInjection`。

## 解析入口

`AgentServiceLookup.For(tree)` 与 `WorkflowBindingResolver.HostOf` 同一条回退：先 `tree as IGraphServiceHost`，未实现时 `tree.GetHelper() as IGraphServiceHost`。未绑定容器的树返回 `null`，所有 seam 退回 scope 的显式配置或默认行为。

只有 **graph scope**（及其链上的 Application）可见；Agent 会话轮次不是 workflow run，不新建 Runtime/Compile scope。Agent 启动的编译运行例外，见下文。

## 各 seam

| seam | scope | 解析时机 | 显式调用优先 |
| --- | --- | --- | --- |
| `IAgentToolProvider` | Graph | 首次建 toolkit / 提示词 / context providers（`EnsureScopedTools`） | `SetTools` / `SetQueryTools` 先于 provider 物化 |
| `IWorkflowTreeValidator` | Graph | 每次 `ValidateWorkflow` | 与 `WorkflowValidation` 静态注册表取并集，静态在前 |
| `IAgentPipelineStage` | Graph | `Pipeline` 首次组装 | 四个内置阶段之后追加 |
| `ISkillSource` | Graph | `SetSkills(...)` 附加技能时 | 显式根目录 / 已建 `SkillScope` 的源先入 |
| `IAgentMediaTranscoder` | Graph（可注册到 Application） | `CreateMediaOptions` | `AgentMediaOptions.Transcoder` 非空则不动 |
| `IAgentPermissionJudge` | Graph | 首次需要 `AgentPermissionPolicy.Evaluate` | 无显式覆盖入口；从 graph scope 解析，抛错按 Deny |
| `AgentConfigViewModel` / `IAgentConfigStore` | Graph | 首次 `scope.Config` / `EffectivePermission` / `CreateAgent`（`AgentConfigResolver.Resolve`） | graph scope 的配置 VM 实例优先；有 graph scope 且未注册 store 时用 `FileAgentConfigStore` |
| `IAgentSelectionHandler` / `IAgentConfirmationHandler` | Graph | 首次检查交互工具是否存在 | `SetSelectionHandler` / `SetConfirmationHandler` 任一重载；显式 `Set*(null)` 移除 |
| `IAgentContextProviderFactory` | Graph | `CreateContextProviders` | 显式 `SetContextProvider` 工厂先执行 |
| `IWorkflowLoader` | Graph（可注册到 Application） | `LoadWorkflow` | `SetWorkflowLoader` |
| `ISubAgentAgentFactory` | Graph | `SetSubAgents()` 无参重载 | `SetSubAgents(SubAgentScope)` |
| `IAgentSessionObserver` / `IAgentSessionInterceptor` / `IAgentMessageStore` / `IAgentAuditSink` | Graph | 首次 `Pipeline` / `Tools` 建 `AgentSessionRouter` | 无显式对应项；拦截器按注册顺序串行 |
| `IAgentSessionAccessor` | Graph | 首次 `Pipeline` / `Tools` 建 router（`CreateContextAsync` 读取） | — |
| `IAgentToolInterceptor` / `IAgentToolResultTransformer` | Graph | 首次 `Pipeline` / `Tools` 建 router（每次 tracked 调用前后使用） | — |
| `IAgentPromptInterceptor` | Graph | 首次 `Pipeline` / `Tools` 建 router（两个 prompt builder 返回前使用） | — |
| `IAgentUserContextProvider` | Graph | `CreateContextProviders`（有 provider 才挂） | — |
| `IAgentChatInterceptor` / `IAgentModelSelector` | Graph | 首次 `Pipeline` / `Tools` 建 router（每次 `IChatClient` 调用使用；需 `SetAgentSession` / `CreateAgent`） | — |
| `IAgentContextCompactionPolicy` | Graph | `CreateContextProviders`（宿主未调 `SetContextCompaction`） | `SetContextCompaction` |
| `IMcpServerProvider` | Graph | `SetMcps` 建 provider 前 | 已传 `McpScope` 的服务器 |
| `ISubAgentObserver` | Graph | 子代理 spawn / 完成 / 失败 / 取消 | — |
| `IAgentSynchronizationContextProvider` | Graph | 首次读 `UIContext` | `SetSynchronizationContext`；未注册时取 `IWorkflowHostContext.HostContext` 或构造期上下文 |
| `IAgentFactory` | Graph | `CreateAgent` | 不调 `CreateAgent` 时不参与 |

`WorkflowValidation` 静态注册表保留：模块初始化器的插件不依赖宿主接线；DI 注册的校验器叠加并按引用去重。

## 会话消息层

`AgentSessionRouter` 每 scope 一个，首次 `Pipeline` 或 `Tools` 时解析全部会话 seam。`AgentPipelineAgent` 在每轮 `RunCore*` 用 `CreateContextAsync` 建 `AgentSessionContext`（session id、原生 `AgentSession`、树、accessor metadata、store history），再用 `Push` 放进 AsyncLocal；工具调用通过同一 ExecutionContext 读到它。不为会话新建 DI scope：session 是传给 seam 的值。

- 入站 `ChatMessage`（system/user/assistant/tool）走 `ProcessInboundAsync`：拦截器可改写 `Content` 或返回 null 丢弃，最终交给 inner agent。
- `AgentPipeline.PublishAsync` 经 `SessionRouter.PublishEventAsync` 把 `AgentEvent` 映射成 `AgentSessionMessage`，再走 stages；tool call/result 由 `TrackedAIFunction` 带完整 `ToolInvocation` / `AgentToolResult` 单独上报。
- observer / audit / store 的异常吞掉；interceptor 的事件路径失败开放（保留原消息）；`IAgentToolInterceptor.BeforeAsync/AfterAsync` 抛异常让该次工具调用失败。`IAgentToolResultTransformer` 只走成功路径。
- `IAgentMessageStore.LoadAsync` 在 `CreateContextAsync` 调用，结果放 `AgentSessionContext.History`；`SaveAsync` 对每条最终消息调用。

## 工具提供者的物化

`EnsureScopedTools` 把 `IAgentToolProvider.CreateTools()` 注册成普通 custom-tool 组，使 tracked 包装、预算、共享 `ToolPipeline`、子代理授权过滤与提示词段落全部生效。`PromptContext` 进 `_customToolPrompt`（每轮动态指令渲染），`QueryOnly` 走 `SetQueryTools`（不计写预算）。

- 子代理 scope 不自行解析 provider：父 scope 已物化，`GrantCustomToolsTo` 按授权名单过滤后下发；`isSpawnedChild` 阻止子 scope 再解析一次。
- 物化失败不置位，下一次调用重试；全部成功才置位。

## Agent 启动的运行

`WorkflowAgentToolkit.NewSession` 用 `WorkflowRunContext.Create(scope.Tree)` 建会话，`RuntimeServices` 里的门、观察者、重试、错误汇、补偿、检查点、`RuntimeOptions` 与 `IRuntimeContextConfigurator` 自动进入上下文。

填充顺序：scope 的 `LogWriter`（非空才覆盖）→ `SetSessionConfiguration` → 工具所需项。门：宿主提供 `ManualExecutionGate` 时被采纳为 `run.Gate`，提供其它门时 `PauseCompiledRun` / `ResumeCompiledRun` 报错，未提供时用工具自己的门。`CheckpointStore` 只在 null 时补 scope 默认内存 store，并记入 `_lastCheckpointStore`。`RecordingErrorSink` 与 `DirtyMarkingExecutionObserver` 包住宿主配置。`logFile` 从 `context.LogWriter` 读，DI 提供的 `TextWriterLogWriter` 也能报告路径。

`CompiledRun` 持有 `WorkflowRunContext`：同步运行用 `using`；后台运行在 `GetCompiledRunStatus` 退休、`ClearFinishedRuns` 或 `WorkflowAgentScope.DisposeAsync` 时释放。`WorkflowAgentToolkit` 因此有 `Dispose` 与 `DisposeAsync`。

## full demo

`Examples/Workflow/Common/Lib` 把 graph scope 放在 `TreeViewModel` 自己身上（`TreeViewModel.Services.cs`）。`TreeViewModel` 用 `[WorkflowBuilder.Tree<AgentHelper>]` 直接安装带虚拟化的 Helper；不依赖 locator 在启动时替换默认的 `ContainerTreeHelper`（无参构造虚拟化关闭，首帧会留下空 `VisibleItems`）。

`DemoWorkflowServices` 在 Graph 注册 validator、skill source、tool provider、loader、sub-agent factory、`AgentConfigViewModel`（`MaxToolCalls = 200`, `AllowNodeExecution = true`, 通用命令 `ReceiveCommand`）、`IAgentConfigStore`（`FileAgentConfigStore`），以及演示用的 session accessor / observer / tool interceptor / chat interceptor / sub-agent observer；在 Application 注册 media transcoder；在 Runtime 注册 execution observer。`AgentHelper` 保留 UI 的 selection/confirmation handler 与 chat client，并用 `scope.CreateAgent(...)` 建主 Agent（`DemoSubAgentAgentFactory` 同样调 `scope.CreateAgent`）；demo 不注册 `IAgentFactory`，`CreateAgent` 走默认 `AsAIAgent` 路径。`WorkflowDemoSession.ConfigureAgentSession` 把运行作用域已有的 observer 包进会话自己的行，不覆盖。

**`TreeViewModel` 必须先 `Bind` graph scope，再 `InitializeWorkflow`。** 树直接安装 AgentHelper 后，`Install` 里的 `ProvideAgent` 会立即建 Agent 与 `AgentSessionRouter`；绑定晚一步，router 的 observer/interceptor 表为空，`DemoSessionObserver` 收不到消息，对话面板空白。

**demo 对话面板由 `DemoSessionObserver` 喂**：`AgentHelper` 不调 `scope.SetTranscript`，把 `AgentSessionMessage` 映射成 `AgentTranscript` 条目（TurnStarted→AddUser、AssistantText/Reasoning→1024 字符合批 Append、ToolResult→AddToolCall、TurnCompleted/Faulted→CloseOpen/AddError），经 `AgentHelper.Post` 投递到 UI 线程。`DemoSessionObserver` 跳过 `session.Scope.IsSpawnedChild` 的子代理会话与 `session.Tree.GetHelper()` 不是 `AgentHelper` 的消息；换 helper 时清待发缓冲。平台面板绑 `Transcript`，内容来自 DI 会话路径；不要再加回 `SetTranscript`。

## 坑

- **绑定必须在第一次建 toolkit / 提示词 / Pipeline 之前。** 这些产物各自缓存一次解析结果；之后 `tree.Services(provider)` 不会补齐。
- **演示树先换 Helper。** `TreeViewModel` 等生成树不是 `IGraphServiceHost`，`tree.Services(provider)` 要求 `tree.GetHelper()` 是 `ContainerTreeHelper`；`TreeDefaultViewModel` 自己是 host。
- **配置对象可由 graph scope 注入。** `AgentConfigViewModel` 保存权限、规则、语言、预算、节点执行、通用命令与工具开关；DI 服务可通过构造函数取得。`IAgentConfigStore.Load()` 在配置首次解析时调用，配置变更触发 `Save()`；默认 `FileAgentConfigStore` 写应用根目录 `veloxdev/workflow/config.agent.json`。交互 handler 的显式 `SetSelectionHandler(null)` / `SetConfirmationHandler(null)` 表示移除。
- **子代理复用自己的解析。** `GrantInteractionTo` 只复制显式 handler；DI handler 与 judge 由子 scope 在同一个 graph scope 上自己取，不在父 scope 缓存后下传。
- **没有容器就没有 Agent 侧 DI。** 未绑定树的 scope 全部退回 fluent 配置；不给 `AgentServiceLookup` 加进程级兜底。
