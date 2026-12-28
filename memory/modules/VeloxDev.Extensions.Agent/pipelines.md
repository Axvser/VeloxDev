# VeloxDev.Extensions.Agent — 事件管线与 transcript

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Pipelines/`（`Transcript/` 下 `AgentTranscript.cs`、`AgentTranscriptEntry.cs`、`AgentTranscriptRole.cs`、`AgentMarkdownOptions.cs`）+ `Agent/TrackedAIFunction.cs`。

---

## 一、三层边界

| 层 | 拥有什么 | 不拥有什么 |
|---|---|---|
| MAF agent 中间件（`AgentPipelineAgent`，`DelegatingAIAgent`） | 一次 run 何时发生、返回什么；坐在框架 middleware 槽位，把 run 拆成事件发布 | 工具调用事件（由 `TrackedAIFunction` 发） |
| `AgentPipeline`（`AgentPipeline.cs`） | 有序 stage 链 + 失败隔离；本库自己的层 | 不驱动 run；stage 只观察，经 `next` 决定下游看到什么 |
| `TrackedAIFunction`（`TrackedAIFunction.cs`） | 工具调用侧的事件源；在 `DelegatingAIFunction` 槽位，与 agent 中间件互补 | 不拥有 pipeline，只往上面 publish |

**事件汇合点**：`AgentPipelineAgent`（run 级：turn / 文本 / 推理 / 媒体 / usage）与 `TrackedAIFunction`（工具级）。`AgentPipeline.PublishAsync` 先把事件交给 `SessionRouter.PublishEventAsync`（会话转发，异常吞掉），再走 stages；`StageFailed` 暴露被隔离的异常。

**token 用量有两条来路**：非流式 `AgentTurnCompleted.Usage`（`response.Usage`）与流式 `UsageContent` → `AgentUsageReported`。`TokenUsageStage` 同时收两条；只接前一条，流式回合的用量不计入。

---

## 二、阶段抛异常不能拖垮 run

工具调用的 publish 发生在 `TrackedAIFunction` 的 `try` 内；它的 `catch` 会把异常变成工具标准错误信封 `{"status":"error","code":"unexpected",…}`，模型会以为工具失败。`AgentPipeline.InvokeAsync` 因此对每个 stage 单独 `try/catch`：失败跳过链的剩余部分并走 `StageFailed`。

写 stage 时不要指望异常传出去，也不要指望「不调 `next`」等于 run 失败（那只对下游 stage 生效）。

---

## 三、索引传递，不是闭包游标

`InvokeAsync(index, …)` 让一个 stage 再 `PublishAsync` 第二个事件时不会推进外层链。`Use(…)` 追加到 `_stages`，`next` 是 `next => InvokeAsync(index + 1, next, ct)`。

stage 内再 `PublishAsync` 是独立整链遍历；要改写给下游传就调 `next(改写后的事件)`；要丢弃就不调。

---

## 四、`AgentTranscript` 的规则

`AgentTranscript.cs` 的类注释：

| 规则 | 违反时的形态 |
|---|---|
| 片段只在开着的、同角色的条目上继续（`Append`）；中间出现工具调用、推理块、用户就关掉它，答案在新条目续写 | 只在「最后一条仍是 assistant」时追加 ⇒ 工具调用之后所有片段进侧边日志、从不渲染 |
| 工具调用是条目，不是分隔符 | 把工具调用当分隔符追加空文本 ⇒ 一列空白分隔线 |

实现处：`Append(role, fragment)`。`IsStreaming` 为 `Assistant or Reasoning`（`AgentTranscriptEntry.IsStreaming`）。每次调用复制整条答案（`Text += fragment`），`TextPipeline` 按 1024 字符批量喂（§五）。不是线程安全的：一个 stage 喂它，在那一个被编组到的线程上。

**宿主侧消费**（`Examples/Workflow/Common/Lib/ViewModels/Workflow/TreeViewModel.cs`，七家共用）：内容增长走 1000 ms 节流（`RenderInterval` / `QueueConversationRender`）；新开条目立刻整篇重渲（`OnTranscriptEntriesChanged`），`AgentTranscriptTests.ConversationMarkdown_WrapsReasoningInAChatPanel` 守卫；`AgentLog` 由 `UpdateAgentLogLine` 按条目同步（只换变化的那一行，找不到才整篇重建）。

**Avalonia 面板的增量消费**（`Examples/Workflow/Avalonia/Demo/Views/Workflow/ConversationMarkdownStream.cs`）：直接读 `Entries`，正文用 `MarkdownView.AppendStreamAsync`，推理与工具调用用 `UpsertStepAsync` / `AppendStepAsync` 按 `entry-{序号}` 原地改。承重点：

- 操作先入队、由 `MarkdownView.OnReady` 起泵；构造时先调一次 `RenderMarkdownAsync(string.Empty)`，`MarkdownView` 在第一次整篇渲染时才创建 WebView。
- `Settle()` 的依据是 `WorkflowView.OnSendToAgent` 用 `AskCommand.ExecuteAndWaitAsync` 等这一轮结束；`AgentTranscript.CloseOpen` 没有通知，以推理块结尾的回合要由发起方给信号。
- 工具载荷按 4000 字符截断、按正文最长反引号串加长围栏，与 `AgentTranscript` 的 chat 面板同口径。

**`AgentLog` 只有一个写者：转录投影。** 错误走转录：`TreeViewModel.AppendAgentError(message)` → `AgentTranscript.AddError`，两条渲染路径各加前缀（行内 `[Error] …`、markdown `**错误：**`），传裸消息。`AppendAgentLog` 不碰 `AgentLog`，只喂 `AgentMessages`；`AgentMessages` 是按角色渲染的宿主可绑定列表（`Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/Examples/AgentTranscriptTests.cs`）。MAUI 的发送失败提示调 `AppendAgentError`。

**`AgentMessages` 走默认值激活**：`AgentMessageViewModel` 没有无参构造，归档按构造参数默认值构造并回填 `Text` / `IsExpanded`；get-only 的 `Role` / `ToolName` / `ToolStatus` / `Detail` 不写也不回填，加载后是默认值。`AgentLog` 与 `ConversationMarkdown` 仍完整；守卫 `Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/Serialization/DemoTreeRoundTripTests.cs` 的 `AgentMessages_LoadWithWritableValuesAndKeepConstructorDefaults`。

**它不是会话状态**：只是有序的角色 + 文本记录。会话是 MAF 的 `AgentSession`。宿主样例读它做三件事 —— `ToMarkdown(AgentMarkdownOptions?)`、`ToPlainTextLines()`、从 `Entries` 拿结构化条目（`Examples/Workflow/Common/Lib/ViewModels/Workflow/TreeViewModel.cs` 的 `ToMarkdown` / `ToPlainTextLines`）。`ToJson()` / `Restore()` 持久化的是显示记录（角色 / 文本 / 时间戳 / 工具名 / 详情 / 结局），恢复它不恢复模型记忆。

### 推理的渲染形状（`AgentMarkdownOptions.cs`）

推理默认走围栏代码块；`ChatFences` 打开时改走 `chat` 折叠面板。所有成员都有默认值，`null` 即出厂形状：

| 成员 | 默认 | 语义 |
|---|---|---|
| `ReasoningFence` | `"thinking"` | 围栏 info string。空串 = 关掉围栏，退回 `**思考：**\n\n{text}`；`ChatFences` 打开时不生效 |
| `ReasoningHeading` | `"**思考：**"` | 围栏之上、之外的标签；`null` = 无标签；`ChatFences` 打开时由面板标签替代 |
| `ChatFences` | `false` | 推理与工具调用改用 `chat[label][state]` 折叠面板（AvalonMarkdown 12 方言）。开着的推理用 `thinking`，关掉后统一用 `done`（不用 `thinking,static`）；工具按结局用 `done` / `error`，无结局的用 `tool,static` |
| `ToolDetailLimit` | `4000` | 每个工具面板携带的载荷上限（字符），`0` = 不限；截断处写明原长度 |

实现细节：

- 围栏长度按正文最长的连续反引号串 + 1（`FenceLength`），下限 3；`chat` 面板正文含工具载荷围栏，外层同样加长。
- info string 剔除反引号（`FenceInfo`）；面板标签剔除反引号并替换 `[` / `]`（`ChatLabel`），`chat` 围栏按 `]` 切分组。
- 工具结局徽标取 `AgentToolOutcome`：`Succeeded` → `done`；`Failed` / `Refused` / `Cancelled` → `error`；标签 `工具 {ToolName} · {Outcome}`。
- `ToMarkdown` 默认把连续工具调用攒成一块（`**工具调用：**` 列表）；`ChatFences` 打开时每个工具一格折叠面板。推理当前开着时标签「思考中」/ `thinking`，关闭后「思考」/ `done`。

**`ToPlainTextLines()` 一行不动，不给对称 options**：它的「一个条目一行」是契约（`AgentTranscript.ToPlainTextLines` 文档注释），宿主按 `Count` + `SequenceEqual` 同步、再按前缀解析回角色；推理是 `[Thinking] …` 行。

---

## 五、编组：`Post` + await，不是 fire-and-forget

`PipelineDispatch.RunAsync(SynchronizationContext?, Action)` 会 await 这次 post：片段按序落地，测试无需真调度器。

**片段攒批**：`TextPipeline` 持有开着的条目尾巴，`FlushThreshold = 1024` 字符；首个片段直写，之后满阈值或遇边界（换角色、新回合、工具调用、回合结束）再写。边界处先落地再处理：工具调用会在下游关掉开着的条目。`WorkflowAgentScope.Pipeline` 里 `TextPipeline` 必须排第一。`TextPipeline` 在没有转录时丢弃缓冲，不攒。

`PipelineDispatch.RunOnContextAsync` 同样 `Post` + await（不能阻塞式 `Send`，工具体可能在 UI 线程上，会死锁）。对比：`Agent/Skills/SkillScope.cs` 的 `RunOnUI` 用阻塞 `Send`（技能刷新是纯 UI 侧操作，不在工具体内）。`TrackedAIFunction` 与 `PermissionGatedAIFunction` 都用 `RunOnContextAsync`。

**同步上下文解析是延迟的**：`ToolPipeline.MarshalTo` 是 `Func<SynchronizationContext?>`（`WorkflowAgentToolkit.Tools` 传入 `() => _scope.UIContext`），宿主在 toolkit 建好之后调 `SetSynchronizationContext` 仍生效。未显式设置时，首次解析依次取 `IAgentSynchronizationContextProvider`、`IWorkflowHostContext.HostContext`、`WorkflowAgentScope` 构造时的 `SynchronizationContext.Current`；`SetSynchronizationContext(null)` 关闭自动解析。

---

## 六、扩展点：加一个 stage

**官方做法**

1. 实现 `IAgentPipelineStage`（`AgentPipeline.cs`），或 `DelegateAgentPipelineStage` / `Use(handler)`。
2. `pipeline.Use(stage)` 追加，顺序即执行顺序。
3. 挂在 scope 的 pipeline 上：`WorkflowAgentScope.Pipeline` 首次读时组装并缓存：`TextPipeline → SharedTools → CreateAccountingStage() → TokenUsageStage → 图 scope IAgentPipelineStage`；宿主 `Use` 追加的阶段留在尾部。换树时 `ReplaceStages` 只替换头部树绑定阶段。想接在最后，用 `SetPipeline(this AIAgent, …)` 或 `UseAgentPipeline(AIAgentBuilder, …)`。

**捷径（能编译，但是错的）**

| 捷径 | 后果 |
|---|---|
| 在 stage 里抛异常来中断 run | 异常被 `InvokeAsync` 吞成 `StageFailed`；工具路径上已被外层 `catch` 变成工具错误 |
| 在 stage 里 `await Task.Run(...)` 或 `ConfigureAwait(false)` 后改 transcript | 片段落到线程池线程；`AgentTranscript` 不是线程安全，`ObservableCollection` 被跨线程改 |
| 自己 `new ToolPipeline(...)` 给子系统用 | 另一本预算账本；共享同一个 `WorkflowAgentToolkit.Tools` 才是官方做法 |
| 想抑制某个事件却只在 stage 里 `return` | 不调 `next` 只对下游生效；`StageFailed` 与上游观察者仍看得见 |
| 往 pipeline 里塞「工具过滤」 | 工具过滤在 `CreateTools` 的 `.Where(IsToolEnabled)` 与 `CheckInvocation`；stage 层过滤绕过预算记账与脏标记 |

---

## 七、调用面

- `Agent/Pipelines/` 的文件由 `WorkflowAgentScope.Pipeline` 与 demo 的 `TreeViewModel` 使用：`TextPipeline`、`ToolPipeline`、`AgentPipelineAgent`、`TokenUsageStage` 由 `Pipeline` 组装；`AgentTranscript` 由 demo `TreeViewModel` 消费。
- `AgentMarkdownOptions` 与 `AgentTranscript` 分属 `Transcript/AgentMarkdownOptions.cs` 与 `Transcript/AgentTranscript.cs`。生产消费者是 `Examples/Workflow/Common/Lib/ViewModels/Workflow/TreeViewModel.cs` 的 `ConversationMarkdownOptions`（`ChatFences = true`），其字符串进 `ConversationMarkdown` 标量；Avalonia 面板读 `Entries`，不读该标量。形状回归在 `Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/Agent/Pipelines/AgentTranscriptTests.cs`。
- **事件种类里没有交互事件**：`RequestSelection` / `RequestConfirmation` 走工具返回 + 宿主 handler，不走事件管线；UI 订阅 `WorkflowAgentScope.ToolCalled` 或工具自身回调。
