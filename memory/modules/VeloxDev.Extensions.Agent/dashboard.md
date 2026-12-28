# VeloxDev.Extensions.Agent — Dashboard（宿主面板投影）

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Dashboard/`。
> 测试：`Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/Agent/Dashboard/`。

---

## 一、仓库内没有 UI 消费者

`AgentDashboardViewModel` 的引用只在自身测试里。各平台 demo 不用它，直接绑 `McpScope.Status`（`McpStatusViewModel`）建 MCP 面板（如 Avalonia `Examples/Workflow/Avalonia/Demo/Views/Workflow/WorkflowView.axaml.cs` 的 `InitializeMcp`、Blazor `Examples/Workflow/Blazor/Demo/Demo/Components/Pages/Workflow.razor.cs` 的 `McpStatus`、Jalium `Examples/Workflow/Jalium/Demo/MainWindow.cs` 的 `RenderMcpStatus`）。

`Agent/Dashboard/` 把系统工具 / 技能工具 / MCP 服务器 / MCP 工具 / 技能统一成可开关的行；改这里不影响 demo 显示。

---

## 二、行是投影，不是第二真相源

`AgentMemberViewModel` 的约束：

- `IsEnabled` 写入穿透到拥有它的 scope（`ApplyToScope`）；scope 起源的变化经 `SetFromScope` 回灌，回灌不回响。
- 不能直写 scope 自己发布的绑定标志（`SkillStatusViewModel.IsEnabled`、`McpStatusViewModel.IsEnabled`）：会绕过 scope 的 `Version` 自增，按 `Version` 缓存的 prompt provider 继续送宿主以为已关掉的文本。
- `_applying` 只需一个标志：写入同步，scope 吞掉同值写，没有第二次跳跃窗口。

派生属性：`IsOff`、`IsReachable = IsEnabled && Note.Length == 0`（`Note` 是 `GateNote`）、`HasBeenCalled`、`ActivityText`（未调用 / N 次）。

---

## 三、两层「重新装载」选择相反

| 调用点 | 方法 | 理由 |
|---|---|---|
| 服务器行 `McpServerMemberViewModel.ReloadAsync` | `AddAsync` | `LoadAsync` 重置整个状态列表，会抽走别的服务器行 |
| 面板 `AgentDashboardViewModel.ReloadAllServersAsync` | `LoadAsync` | 聚合动作的目的就是重建整组，并重新 track 每行状态 |

服务器行的两个操作代价不同（`McpServerMemberViewModel` 类注释）：

- 复选框 → `SetServerEnabled`：只把工具从模型工具集摘掉，连接保持，即时可逆。
- `UnloadAsync` / `ReloadAsync`：拆掉进程/传输，重连再付代价。

`CanUnload` / `CanReload` 是前置条件。

---

## 四、实现细节

| 细节 | 位置 | 约束 |
|---|---|---|
| 工具行读 `GetServerTools`（未过滤）而非 `LoadedTools` | `McpServerMemberViewModel.RebuildTools` | 被关掉的服务器仍显示宿主能重新打开的工具；保留已有行，避免状态刷新丢掉刚翻的开关 |
| 工具行有自己的开关，服务器行只改 `Note` | `McpToolMemberViewModel.DescribeServerState` | 关工具比关服务器窄；服务器关闭时工具行标注「所在服务器被宿主关闭」 |
| `HasError` 与 `IsFailedState` 分开 | `McpServerMemberViewModel` | 错误消息可挂在仍连着的服务器上；存活/错误汇总数互斥状态 |
| 折叠箭头是存储属性而非计算属性；行用按钮开合 | `expandGlyph` / `ToggleExpand` | 存储属性带自身初始状态与通知；`Expander` 头里的交互子元素会与头 toggle 抢事件 |
| `Rebuild()` 用 `CreateAllTools()` | `AgentDashboardViewModel.RebuildSystemTools` | 面板要列出被关掉的工具，才能关回去 |
| `OnToolCalled` 整个包在 `try/catch` | `OnToolCalled` | 它跑在 `TrackedAIFunction` 的 `try` 内，抛异常会被变成模型的工具失败 |
| `Post` 在已是 UI 上下文时同步执行 | `Post` | 省一次排队 |
| `QueueRebuild` 合并 | `QueueRebuild` | 一串 `Changed` 只花一次重建 |
| `McpStatusText` 数互斥状态 | `McpStatusText` | 数「有错误消息」会让一个服务器进两个桶 |
| `SubAgents` 直接放子系统行对象 | `RebuildSubAgents` | 与 `SubAgentTreeViewModel` 共用同一批可绑定的 `SubAgentStatusViewModel`；镜像 `SubAgents.Children` 并订阅 `SubAgentScope.Changed`，随 `_scope.SubAgents` 替换重新挂钩 |

**`AllMembers()` 顺序是契约**：SystemTools → SkillTools → 每个 MCP 服务器（行 + 它的工具）→ Skills。`RecordCall` 按名字（`OrdinalIgnoreCase`）在此序列取第一个匹配；两个来源的同名工具，计数落在先出现者。

**重建 RPC 失败处理**：Dashboard 与 SubAgentTree 的 `_rebuildQueued` 在 `Post` 抛异常时复位并写 `Debug`，避免闩锁导致面板/树停止刷新（`DispatchFailureTests.AFailedDashboardRebuildPost_DoesNotLatchTheQueuedFlag`、`SubAgentTreeDispatchFailureTests.AFailedTreeRebuildPost_DoesNotLatchTheQueuedFlag`）。`McpServerMemberViewModel.UnloadAsync` 的 `Tools.Clear()` / `LoadedToolCount` 经 `McpScope.RunOnUIAsync` 回 UI 上下文（`UnloadingAServer_ClearsItsToolRowsOnTheUiContext`）。

**集合替换而非就地清理**：`AgentDashboardViewModel` 的 SystemTools / SkillTools / Skills / McpServers / SubAgents 每次重建赋新 `ObservableCollection`（`[VeloxProperty]` setter 发通知）；`SubAgentTreeViewModel` 重建也返回新集合、复用节点实例，`ScopeRoot.Children` 与每个 `node.Children` 替换实例；`SubAgentTreeNodeViewModel.Children` 是 internal setter 并通知 `Children` / `HasChildren`，`Roots` 变化另行广播。持有旧枚举器的消费者不被打断（`ARebuild_DoesNotBreakAnOpen{SystemTools,Skills,Roots,Children}Enumerator`）。

---

## 五、扩展点

**加一种可开关的成员**

1. 继承 `AgentMemberViewModel`，实现 `ApplyToScope(bool)`。
2. 若要接 scope 起源变化，加 `Sync(...)` 并调 `SetFromScope(...)`（照 `McpServerMemberViewModel.Sync`）。
3. 不直写 scope 已暴露的绑定标志（见 §二）。
4. 在 `AgentDashboardViewModel` 里加 `ObservableCollection<…>`、`RebuildXxx()`、在 `AllMembers()` 按匹配优先级插入序列、在 `Dispose` 退订。

**捷径（能编译，但是错的）**

| 捷径 | 后果 |
|---|---|
| 在行里直写 `SkillStatusViewModel.IsEnabled` / `McpStatusViewModel.IsEnabled` | `Version` 不自增，缓存 prompt 继续送已关掉的内容 |
| 在 `SetFromScope` 里回写 scope | 死循环；`_applying` 只挡一跳 |
| 让 `OnToolCalled` 里可能抛异常的代码裸奔 | 跑在 `TrackedAIFunction` 的 try 内，异常变成模型的工具失败 |
| 用 `CreateTools()` 建面板工具行 | 被关掉的工具不出现，无法关回去 |
| 在服务器行用 `LoadAsync` 重连 | 重置整个状态列表，抽掉别的服务器行 |
| 忘了在 `Dispose` 退订 | 面板活过 scope，`Changed` / `ToolCalled` 继续打进来 |
