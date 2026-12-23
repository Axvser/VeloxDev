# VeloxDev.Extensions.Agent — 与微软 MAF 最佳实践的对齐

> 依据：MAF 官方文档（`learn.microsoft.com/agent-framework`）+ 本仓库源码逐条核对。架构与扩展路径见 [architecture.md](architecture.md) / [extension.md](extension.md)。
> 外部包版本以 `VeloxDev.Extensions.Agent.csproj` 为准；本模块是 MAF 的消费方，评估的是用法。

---

## 一、已经符合的（改动它们等于倒退）

| 实践 | 现状 | 依据 |
|---|---|---|
| 工具用框架机制声明 | `AIFunctionFactory.Create` + `[Description]` 生成 JSON Schema；无手写 schema、无字符串派发表 | `WorkflowAgentToolkit.BuildToolRegistrations` 的 `R` 局部函数、`AgentObjectToolkit` 的 `AIFunctionFactory.Create` |
| 上下文用 `AIContextProvider` | 全部贡献者都是 MAF 官方抽象 | `WorkflowAgentContextProvider`、`McpAgentContextProvider`、`SkillAgentContextProvider`、`SubAgentAgentContextProvider` |
| 原生能力委托给框架 | todo / agent-modes / compaction 直接挂框架自带 provider | `WorkflowAgentScope` 的「框架自带的能力 provider」区 |
| 中间件在官方槽位 | `AgentPipelineAgent : DelegatingAIAgent`（run 级）+ `TrackedAIFunction : DelegatingAIFunction`（工具级） | `AgentPipelineAgent`、`TrackedAIFunction` |
| MCP 用官方 SDK | 只用 `ModelContextProtocol.Client`，无手写协议 | `McpScope.cs` 的 `using ModelContextProtocol.Client`、`ConnectServerAsync` 里的 `McpClient.CreateAsync` |
| 单源工具（比文档更严） | 工具只从 provider 出，`ChatOptions.Tools` 恒空；框架把两者并集且不按名去重 | `AgentClientExtensions.AsAIAgent` 及 `<remarks>` |
| 资源上限 | `ToolCallLedger` 调用数预算 + token 上限；子代理额度是父的份额 | `ToolCallLedger`、`WorkflowAgentToolkit.CheckInvocation` |
| fail-closed 默认 | 各闸默认关；确认默认 `Deny` | `AgentConfigViewModel.AllowNodeExecution`、`McpScope.ConfirmationResolver`、`AgentConfirmationEventArgs.Result` |
| 实验 API 隔离 | `MAAI001` 只在库内 pragma，不进公开签名 | `WorkflowAgentScope.CreateCompactionProvider`、`AgentTelemetryExtensions.cs` 的源名处 |

**框架版本坐标**：MAF 中 `Microsoft.Agents.AI.Compaction` 命名空间与 `OpenTelemetryAgent.DefaultSourceName` 带 `[Experimental("MAAI001")]`，`TodoProvider` / `AgentModeProvider` / `ChatClientAgent` 稳定。MAF 会把 `ChatResponse.Usage` 聚合进 `AgentResponse.Usage`，由 `SubAgentMetricsTests.TokenUsage_FromTheProvider_ReachesTheRowAndTheSummary` 守卫。

---

## 二、差距与处置

| # | MAF 要求 | 差距 | 当前状态 |
|---|---|---|---|
| 1 | 高风险工具需人工批准 | `RequestConfirmation` 是模型自己调用的工具，不调就没有闸 | 由 `ToolPipeline.Confirm` 权限驱动，见 §三 |
| 2 | 可观测性（OpenTelemetry / GenAI 语义约定） | — | `AgentTelemetryExtensions.UseAgentTelemetry` / `SetAgentTelemetry`，默认 `EnableSensitiveData = false`，见 §四 |
| 3 | 会话与历史用 `ChatHistoryProvider` | 无实现、无 session 序列化；`AgentTranscript` 只是 UI 转录 | 不做，见 §六 |
| 4 | 校验函数入参（allow-list / 长度 / 路径穿越） | 部分已有：`FileSkillSource` 的路径围堵、MCP `Options` 未知键抛错、`AgentPropertyPatcher` + `WorkflowPropertyPatchPolicy` 拒绝直接 patch、registry 拒绝非法/重复工具名 | 工具字符串参数普遍无长度上限 |
| 5 | 资源上限含输入长度与 `MaxOutputTokens` | 只有工具调用数；`SetContextCompaction` 已收 token 数 | 只记文档，不加旋钮（宿主拥有 client） |
| 6 | 不用过时 API | `MCP9007` 不压制 | 走 `AuthorizationCallbackHandler`，见 §五 |
| 7 | 只挂可信 provider；`system` 不得含不可信输入 | —— | 边界分析见 §七 |

---

## 三、工具批准闸（权限的 `Confirm` 钩子）

- **钩子位置**：`ToolPipeline.Confirm`（与 `Refuse` 分开：一个问预算、一个问人），由 `TrackedAIFunction` 在预算闸之后、工具体之前调用；拒绝按 `Refused` 上报并返回错误信封。
- **共享一个开关**：`ToolPipeline` 挂在 scope 上，一次配置覆盖工作流内置工具、宿主自注册工具、技能工具、子代理工具与 MCP 工具，与 `CheckInvocation` 同一条路径。
- **判定语义**：所需权限位来自 `AgentToolDescriptor.RequiredPermissions`；缺失权限位直接拒绝，`Ask` 规则触发确认。MCP 服务器工具是 `Execute`（第三方代码），技能列表/读取是 `Observe`、加载/停用是 `Configure`，子代理工具按动作分 `Observe`/`Execute`。
- **批准粒度**：以工具名为键（`ResolveConfirmationAsync`），宿主答 `AllowOnce`/`Deny`；每次 `Ask` 都重新询问，无会话缓存。比框架按参数的批准粗：宿主回答的是「这个能力能不能用」。
- **不改提示词**：`Confirm` 不产生按轮渲染的文本；权限位/规则切换逐调用生效。
- **与框架的关系**：MAF 的 `ToolApprovalAgent` 是「把批准请求浮给宿主 + 记住标准批准」，闭环要求宿主回 `ToolApprovalResponseContent` 再重入；它无法表达「去问宿主的回调」；默认走本模块自己的闸。宿主若要框架那套（含「不要再次询问」的规则记忆），是独立的一步，尚未实现。

---

## 四、遥测（`UseAgentTelemetry`）

- 形状照 `UseAgentPipeline` / `SetPipeline` 两式（`AgentPipelineExtensions.UseAgentPipeline`、`SetPipeline`），内部走框架的 `UseOpenTelemetry(AIAgentBuilder, string sourceName, Action<OpenTelemetryAgent>)`。
- 源名默认读 `OpenTelemetryAgent.DefaultSourceName`（`[Experimental]` → 就地 pragma，不进公开签名）。
- 两条禁令写进 XML 注释与 README：`EnableSensitiveData` 默认关（开启会把整段对话含工具返回写进 span）；agent 与 chat client 只 instrument 一侧。
- 宿主自己 `AddSource(源名)` 并持有导出器——框架只造 activity，不导出。

---

## 五、MCP OAuth 回调（RFC 9207）

- `ClientOAuthOptions.AuthorizationCallbackHandler` 类型是 `Func<AuthorizationCallbackContext, CancellationToken, Task<AuthorizationResult?>>`；`AuthorizationResult{Code,State,Iss}`、`AuthorizationCallbackContext{AuthorizationUri,RedirectUri}`。两个属性（回调与过时 redirect delegate）互斥，只能设其一。
- 本模块适配：宿主入口 `SetOAuthAuthorizationRedirect` 签名不变（仍返回回调 URL）；`BuildAuthorizationCallbackHandler` + `ReadQueryParameter` 把 `code` / `state` / `iss` 从 URL（或纯 query）解析出来。返回 URL 必须带 `state`，授权服务器发送时还要带 `iss`；缺失会被 SDK 拒绝（`SetOAuthAuthorizationRedirect` 的 `<remarks>` 与 README）。
- `ClientOAuthOptions` 在 `ModelContextProtocol.Core` 包中；查它的 API 读 `ModelContextProtocol.Core.xml` 或用反射加载该包，不靠扫描 `ModelContextProtocol.dll`。

---

## 六、不做（含理由）

| 不做 | 理由 |
|---|---|
| 框架自带批准中间件那条路（`ApprovalRequiredAIFunction` + `ToolApprovalAgent`） | 需要宿主回消息重入的闭环，且要覆盖各工具构造点；现有确认闸已覆盖同一人审缺口 |
| `ChatHistoryProvider` / session 序列化 | 会改变多轮 token 行为，需单独评估；会话反序列化的安全要求（不可信来源等同不可信输入）要一并设计 |
| 工具入参长度/范围校验 | 需先定哪些工具、什么上限，属于新增策略 |
| `HarnessAgent`（`Microsoft.Agents.AI.Harness`） | 自带 agent 循环，与 `AgentPipelineAgent` 冲突；所需部件（todo / mode / compaction / 审批 / 遥测等）在 MAF 中已各自存在 |
| 把 `WorkflowSystem` 换成 MAF 的 Workflows | 名字撞车、语义正交：MAF 的是执行图（executors/edges/checkpoints/`RequestPort`），本库的是可视化编辑器图模型（Tree/Node/Slot/Link + 7 家 GUI 适配器 + undo 栈）。本库的执行面是确定性计划编译器 / `RunCompiledWorkflow`，落在 MAF「能用函数解决就别上 agent」那侧 |
| 打开 .NET 分析器 | `Src/` 多数项目是 `netstandard2.0`/`netcoreapp3.0`/`netframework4.6.1`，分析器默认不开；打开是独立项目 |

---

## 七、MCP / Skill 的不可信输入边界

**MCP inventory 不含第三方撰写的文本**：`McpScope.BuildInventoryBlock` 只输出 `server.Name`（宿主注册键）、`server.State`（可按禁用状态改写）与 `server.ToolCount`（禁用时记 0）；`McpAgentContextProvider.BuildInstructions` 只返回这段清单。

远端工具的名字与描述来自第三方，但走 `AIContext.Tools`（`McpAgentContextProvider.BuildTools`），这是工具元数据通道，不能剥离；缓解措施是服务端必须宿主预注册、`IsGrantedView` 把子代理面收窄成只读。

技能广告 `BuildAdvertisement` 送进 system 的 name / description 来自磁盘 frontmatter；相对技能根目录按 `AppContext.BaseDirectory` 解析（部署目录由部署者撰写，`SkillScope.SetSkillRoot`），且有路径围堵；技能正文（不可信载荷）经 `load_skill` 以 `tool` 角色结果到达——角色不改：`AIContext.Messages` 会成为对话历史的永久新增，版本缓存渲染避免每轮重发。MCP 贡献文本保持事实清单，不加说服性或来源标注段落。
