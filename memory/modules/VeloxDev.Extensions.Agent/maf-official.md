# Agent 扩展 — MAF 官方实现对照

> 判断标准：MAF / Microsoft.Extensions.AI 已经提供的协议或基础设施，不在本库重写。自研只在官方没有等价物或语义不同时保留。

## 已采用官方实现

| 能力 | 官方类型 | 本库用法 |
|---|---|---|
| 中间件槽 | `AIAgentBuilder.Use` / `DelegatingAIAgent` | `AgentPipelineAgent` 与 `UseAgentPipeline` |
| 上下文与工具贡献 | `AIContextProvider` | `WorkflowAgentContextProvider`、技能 / MCP / 子代理 / 用户上下文 provider |
| 上下文压缩 | `CompactionProvider` + `ContextWindowCompactionStrategy` | `WithContextCompaction` / `IAgentContextCompactionPolicy` |
| 运行模式 / todo | `AgentModeProvider`、`TodoProvider` | `WithAgentModes` / `WithTodoTracking` |
| 会话序列化 | `AIAgent.SerializeSessionAsync` / `DeserializeSessionAsync` | `AgentSessionForkExtensions.ForkSessionAsync` |
| Chat 客户端装饰 | `IChatClient` / `DelegatingChatClient` | `AgentInterceptingChatClient` |
| 模型级工具拦截 | `AIAgentBuilder.Use(...)`（function invocation callbacks） | 新增宿主级拦截优先用它；`IAgentToolInterceptor` 仅保留在 `TrackedAIFunction` 的 UI 编组 / 树闸门 / 直接调用路径 |
| 遥测 | `UseAgentTelemetry` | `AgentTelemetryExtensions` 只做接线 |
| 会话状态持久化 | `AgentSessionStore`（含 `InMemoryAgentSessionStore`） | 本库不重写；宿主需要持久化时直接用官方 store |

## 保留自研（官方没有等价物或语义不同）

| 自研 | 为什么不是重复实现 |
|---|---|
| `AgentPipeline` + `IAgentPipelineStage` | 官方中间件是请求 / 响应拦截；这里是一条有序、可观察的细粒度事件链（文本片段、reasoning、工具、usage、turn 边界），供转写和宿主 UI 消费 |
| `AgentTranscript` | 显示模型，不是模型的聊天历史；模型历史仍由 `ChatHistoryProvider` / `ChatClientAgent` 管理 |
| `AgentMessageQueue` | 官方只有 `ToolApprovalAgent` 的审批请求队列；这里排队的是执行中收到的用户消息 |
| `ToolPipeline` / `TrackedAIFunction` | 在官方 `DelegatingAIFunction` 之上加 UI 线程编组、树闸门、预算与事件上报 |
| `SubAgentScope` | 后台派发 / 轮询 / 树共享预算 / 名册，和 MAF 的 workflow / handoff 编排不是同一形状；核心包也不包含 workflows |
| `IAgentPermissionJudge` + 确认 handler | 同步的宿主策略门（Allow/Ask/Deny、模式与规则）；官方 `ToolApprovalAgent` 是面向 `ApprovalRequiredAIFunction` 的异步审批协议，二者可以并存，不应冒充对方 |
| `IAgentMessageStore` | 转发消息的审计 / 历史日志；**不是** `AgentSessionStore`，不保存 agent 会话状态 |

## 命名边界

- `IAgentMessageStore` 从 `IAgentSessionStore` 改名，避免与官方 `AgentSessionStore` 混淆；它仅保存 `AgentSessionMessage`。
- Fork 不自己复制会话字段，统一走 MAF 序列化；新增会话能力时先查官方 `AgentSessionStore`、`ToolApprovalAgent`、`AIContextProvider`、`CompactionProvider` 是否已有实现。
