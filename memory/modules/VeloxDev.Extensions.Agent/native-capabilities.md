# VeloxDev.Extensions.Agent — 框架原生能力

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/Scope/WorkflowAgentScope.DynamicAndProviders.cs` 的「框架自带的能力 provider」区；包装在 `Agent/Workflow/PermissionGatedContextProvider.cs` 与 `PermissionGatedAIFunction.cs`。
> 宿主接线：`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs`（`SetTodoTracking` / `SetAgentModes`）。
> 测试：`Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/Agent/Workflow/AgentCapabilityProvidersTests.cs`。

**这三条不是本仓库实现的**。它们是 `Microsoft.Agents.AI` 自带的 `AIContextProvider`，本模块只负责挂上去；本文件记挂载时的行为约束。

---

## 一、三条是什么，各贡献什么

| 挂法 | 框架类型 | 模型因此多出来的工具 | 贡献的文本 |
|---|---|---|---|
| `SetTodoTracking()` | `TodoProvider` | `todos_add` / `todos_complete` / `todos_remove` / `todos_get_remaining` / `todos_get_all` | `## Todo Items` 块与一条 message |
| `SetAgentModes(options)` | `AgentModeProvider` | `mode_set` / `mode_get` | `## Agent Mode` 块，逐条列出各模式 instructions |
| `SetContextCompaction(cw, out)` | `Compaction.CompactionProvider` | 无 | 无（只裁剪消息历史） |

工具名由 `AgentCapabilityProvidersTests` 断言。**模式里当场有用的是 `plan`**：先勘察再说明要改什么；宿主接的是 `AgentHelper.AgentModes`。

**压缩需要宿主给两个整数**：模型上下文窗口与单次输出上限。这是部署事实，不是 scope 事实；策略用它们的差当输入预算（`maxContextWindowTokens - maxOutputTokens`），按框架 `ContextWindowCompactionStrategy.DefaultToolEvictionThreshold` / `DefaultTruncationThreshold` 分两阶段处理（先摘要工具结果，再丢最旧的轮次；阈值数值在框架里，树内不复核）。demo 故意没挂它（`AgentHelper.cs` 接线注释），知道自家模型的宿主自己调 `SetContextCompaction`。

---

## 二、`Compaction` 整个命名空间是 `[Experimental]`

`Microsoft.Agents.AI.Compaction` 下的类型带 `[Experimental("MAAI001")]`：`CompactionProvider`、`CompactionStrategy`、各策略、`CompactionTrigger(s)`。

本模块把引用圈在 `WorkflowAgentScope.CreateCompactionProvider` 的 `#pragma warning disable MAAI001` 内：

- 诊断只落在本库编译时，宿主不会因引用 `VeloxDev.Extensions.Agent` 吃到 `MAAI001`。
- `SetContextCompaction(int, int)` 收两个整数，不对外暴露 `CompactionStrategy`。
- `AgentTelemetryExtensions` 读 `OpenTelemetryAgent.DefaultSourceName` 的位置同样就地 pragma；公开签名只出现 `string?`。

`TodoProvider`、`AgentModeProvider`、`ChatClientAgent` 是稳定 API。

---

## 三、刻意不做的三件事

| 没做的事 | 当前做法与后果 |
|---|---|
| 不把原生工具塞进 `WorkflowAgentScope.BuildToolRegistry` | 工具由框架 provider 贡献，保留原 provider 的 session 状态与文本；经 `PermissionGatedContextProvider` 包装成 `PermissionGatedAIFunction`：所需权限按 `PermissionFor`（`todos_get_remaining` / `todos_get_all` / `mode_get` 为 `Observe`，其余 `Configure`），描述符带 `BudgetBucket.None`、`TakesTreeGate=false`、`IgnoreToolSwitch=true`、`IgnoreCategoryFilter=true`，不进入预算、树门与标脏 |
| 不改 `TodoProvider` / `AgentModeProvider` 的 `StateKeys` | 它们的 key 是框架常量；同一个 agent 撞 key 时框架抛异常，即一个 agent 不挂两个待办 provider |
| 不在 `CreateContextProviders()` 之外再 new 一遍 | 同一个 provider 挂两次会重复工具与文本；`SetTodoTracking` / `SetAgentModes` 把实例存在字段（`Todo` / `AgentMode`），`CreateContextProviders()` 用 `PermissionGatedContextProvider` 包装原实例并保留 `StateKeys` |

`SetContextCompaction` 的 state key 是每 scope 一个（`$"{nameof(CompactionProvider)}:{StateDiscriminator}"`），不同 agent 可在同一 session 共存不同压缩策略，按 scope 分开存储。

---

## 四、顺序：压缩排最前，待办与模式在上下文来源之后

`CreateContextProviders()` 的固定顺序：

```
[ Compaction?, self, Skills?, MCP?, SubAgents?, Todo?, AgentMode?, …宿主 SetContextProvider 工厂, …图 scope 工厂, UserContext? ]
```

- `Compaction` 排最前：它重写消息历史，后续切片看到裁剪后的版本。
- `SubAgents` 在 `MCP` 之后、`Todo` 之前：它是上下文（谁在跑），不是行为指令。
- `Todo` / `AgentMode` 在 `Skills` / `MCP` 之后：框架行为脚手架排在上下文来源之后，提示始终「先上下文、后指令」，与宿主调用 `Set*` 先后无关。
- 宿主 `SetContextProvider` 工厂在图 scope 工厂之前；`UserContextAgentProvider` 最后，且只在有 `IAgentUserContextProvider` 时挂。

未挂任何一条时，裸 scope 只含 `[self]`；挂了 Skills / MCP 时依次 `[self, Skills, MCP]`（`AgentCapabilityProvidersTests.SetTodoTracking_IsOptIn`）。

---

## 五、加第四条原生能力时要动的地方

1. `WorkflowAgentScope.DynamicAndProviders.cs` 的「框架自带的能力 provider」区加 `private AIContextProvider? _xxx;` 字段与 `public WorkflowAgentScope SetXxx(...)`，方法内只 new 一次并存字段；组合时用 `PermissionGatedContextProvider` 包装，按工具名在 `PermissionFor` 里补 `RequiredPermissions`。
2. 在 `CreateContextProviders()` 按语义选位置插入（改历史的排最前，纯贡献文本/工具的在 `_mcpProvider` 或 `_todo` / `_agentModeProvider` 附近）。
3. 调 `BumpVersion()`：`Version` 表示 scope 可配置项的总版本。
4. 核它是否 `[Experimental]`：是则把引用圈进 `#pragma warning disable MAAI001`，不要让实验类型出现在公开签名。
5. 测试加在 `AgentCapabilityProvidersTests.cs`：走真 agent + 记录型 `IChatClient`；`AIContextProvider.InvokingContext` 的公开构造函数带 `[Experimental]`，改用测试里的 `OfflineAgent` 入口，避免把 `MAAI001` 引进测试工程。
