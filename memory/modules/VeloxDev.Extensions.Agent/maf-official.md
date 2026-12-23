# Agent 扩展 — MAF 官方实现对照

> 判断标准：MAF / Microsoft.Extensions.AI 已提供的协议或基础设施，不在本库重写；自研只在官方没有等价物或语义不同时保留。

## 已采用官方实现

| 能力 | 官方类型 | 本库用法 |
|---|---|---|
| 中间件槽 | `AIAgentBuilder.Use` / `DelegatingAIAgent` | `AgentPipelineAgent` 与 `UseAgentPipeline` |
| 上下文与工具贡献 | `AIContextProvider` | `WorkflowAgentContextProvider`、技能 / MCP / 子代理 / 用户上下文 provider |
| 上下文压缩 | `CompactionProvider` + `ContextWindowCompactionStrategy` | `SetContextCompaction` / `IAgentContextCompactionPolicy` |
| 运行模式 / todo | `AgentModeProvider`、`TodoProvider` | `SetAgentModes` / `SetTodoTracking` |
| 会话序列化 | `AIAgent.SerializeSessionAsync` / `DeserializeSessionAsync` | `AgentSessionForkExtensions.ForkSessionAsync` |
| Chat 客户端装饰 | `IChatClient` / `DelegatingChatClient` | `AgentInterceptingChatClient` |
| 模型级工具拦截 | `AIAgentBuilder.Use(...)`（function invocation callbacks） | 宿主级拦截优先用它；`IAgentToolInterceptor` 保留在 `TrackedAIFunction` 的 UI 编组 / 树闸门 / 直接调用路径 |
| 遥测 | `UseAgentTelemetry` | `AgentTelemetryExtensions` 只做接线 |
| 会话状态持久化 | `AgentSessionStore`（含 `InMemoryAgentSessionStore`） | 不重写；宿主需要持久化时直接用官方 store |

## 保留自研

| 自研 | 与官方的边界 |
|---|---|
| `AgentPipeline` + `IAgentPipelineStage` | 官方中间件是请求 / 响应拦截；这里是有序、可观察的细粒度事件链（文本片段、reasoning、工具、usage、turn 边界），供转写与宿主 UI 消费 |
| `AgentTranscript` | 显示模型，不是聊天历史；模型历史由 `ChatHistoryProvider` / `ChatClientAgent` 管理 |
| `AgentMessageQueue` | 官方只有 `ToolApprovalAgent` 的审批请求队列；这里排队的是执行中收到的用户消息 |
| `ToolPipeline` / `TrackedAIFunction` | 在官方 `DelegatingAIFunction` 之上加 UI 线程编组、树闸门、预算与事件上报 |
| `SubAgentScope` | 后台派发 / 轮询 / 树共享预算 / 名册，与 MAF 的 workflow / handoff 编排形状不同；核心包不含 workflows |
| `IAgentPermissionJudge` + 确认 handler | 同步宿主策略门（Allow/Ask/Deny、权限位与规则）；官方 `ToolApprovalAgent` 是面向 `ApprovalRequiredAIFunction` 的异步审批协议，二者并存，不冒充对方 |
| `IAgentMessageStore` | 转发消息的审计 / 历史日志；不是 `AgentSessionStore`，不保存 agent 会话状态 |

## 工具循环预算

本库默认 `MaxToolIterationsPerRequest = 128`（`AgentConfigViewModel`），可由宿主抬高；`CreateAgent` 只在宿主没有自带 `FunctionInvokingChatClient` 时构造这个循环，自带循环的宿主自己负责。判据：`AgentSessionInjectionTests.MaxToolIterations_DefaultsTo128AndCanBeRaised`。

## provider 兼容层不进库

单一 provider 的降级输出在 demo 侧修：DeepSeek 把 DSML 工具调用写进正文时，`Examples/Workflow/Common/Lib/DependencyInjection/DsmlToolCallRepairChatClient.cs` 套在 `SetAgentSession` 的 provider 里面；主代理与子代理的工厂都套这一层。它在入站历史里给没有结果的 `tool_calls` 补一条失败 tool 消息（DeepSeek 对孤儿调用返回 HTTP 400）。`TextContent` 与 `TextReasoningContent` 都扫；外层 `calls` 未闭合时仍交出其中完整的 `invoke`。未知工具名不丢，交给 MAF 生成 not-found 结果并让模型继续，丢掉会让这一轮静默结束。库只保留通用的 `AgentInterceptingChatClient`。

## 命名边界

- `IAgentMessageStore` 只保存 `AgentSessionMessage`，与官方 `AgentSessionStore` 不同。
- Fork 统一走 MAF 序列化，不自己复制会话字段。
