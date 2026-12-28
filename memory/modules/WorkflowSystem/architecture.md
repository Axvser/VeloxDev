# WorkflowSystem 架构

> 模块位置：`Src/Core/VeloxDev.Core/WorkflowSystem/`
> 对外接口：`Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/`（命名空间统一 `VeloxDev.WorkflowSystem`）
> 平台差异见同目录 `adapters/<平台>.md`；扩展做法见 `extension.md`；适配器公共管线见 [pipelines.md](pipelines.md)。

## 一、这个模块是什么、不是什么

**是什么**：节点图编辑器的「模型树 + 编译运行 + 画布几何/虚拟化」三层，**零 UI 依赖**。

**自动布局也在本模块**：`WorkflowSystem/Layout/` 是可注入的布局管道，做**层级对齐**（`HierarchyAlignmentStage`）与**坐标后的分离约束投影**（`TileSeparationStage`），没有断环/分层/排序/正交走线；入口 `node.Arrange(options)`，细节见 [layout.md](layout.md)。

**不解决**：

| 你以为在这里 | 其实在哪 |
|---|---|
| 怎么画节点/连线 | 七家适配器 `Src/Adapters/VeloxDev.*/WorkflowSystem/AttachedBehaviors/` 与 Core 的几何数学 |
| 鼠标命中、拖拽、滚轮 | 适配器的角色行为（`WorkflowNodeDragBehavior` / `WorkflowSlotConnectionBehavior` / `WorkflowSurfaceBehavior` 等；Jalium 同样是附着行为，见 `adapters/jalium.md`） |
| 持久化格式 | 由生成代码定义（`VeloxDev.Serialization`，见 [`Serialization/architecture.md`](../Serialization/architecture.md)）。本模块只保留 .NET 序列化特性钩子：`Anchor` / `Size` 的 `[OnSerializing]` / `[OnSerialized]` / `[OnDeserialized]`（`GUI/GeometryModels/Anchor.cs`、`Size.cs`）；`SlotEnumerator` 的 `[OnDeserializing]` / `[OnDeserialized]`（`SelectorEx/SlotEnumerator.cs`）；`PlanEdge` 的 `[OnDeserialized]`（`CompilerEx/Compile/Model/PlanEdge.cs` 的 `NormalizeRouteKey`）与 `GraphPlan` 的 `[OnDeserialized]`（同名文件，重建私有 `_engineGraph`）。没有自定义 `IVeloxJson*` 接口 |
| 撤销栈的存储 | 栈在 `StandardEx/WorkflowTreeEx.cs` 的 `TreeCache`（见 §3.1）；Core 只定义一对 Redo/Undo 委托 `ActionPair.cs` 的 `ActionPair` |
| 节点「算什么」 | 用户实现 `INodeHelper.ReceiveAsync`（`Interfaces/WorkflowSystem/Components/Helpers/INodeHelper.cs`）。默认返回 `null`，**什么都不往下传**（`Templates/Helpers/NodeHelper.Generic.cs` 的 `ReceiveAsync`） |

**AI 工具面不在本模块内**：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/`（命名空间 `VeloxDev.AI.Workflow`）是本模块的**消费方**；改 Core 的契约会连带打断它。

---

## 二、四组件 + Helper：状态归谁

四个组件接口都继承 `IWorkflowComponent`（`Interfaces/WorkflowSystem/Common/IWorkflowComponent.cs` 的 `IWorkflowComponent`），四个 Helper 接口都继承 `IWorkflowHelper`（`Interfaces/WorkflowSystem/Common/IWorkflowHelper.cs` 的 `IWorkflowHelper`，只有 `Closing/CloseAsync/Closed` 三个钩子）。组件类型是 `I{Tree,Node,Slot,Link}Component`，Helper 是 `I{Tree,Node,Slot,Link}Helper`，默认实现是 `{Tree,Node,Slot,Link}DefaultViewModel`（`Templates/ViewModels/`）。生成器写出的组件/槽生命周期成员是 `EnsureComponentHelper` / `CreateSlotComponent` / `OnSlotComponentAdded` / `OnSlotComponentRemoved`；三个初始化成员是 `InitializeWorkflow` / `InitializeWorkflowCore` / `__veloxWorkflowCoreInitialized`。

**分界线是固定的：组件存状态，Helper 存行为与订阅。**

| 组件 | 组件拥有（可序列化的状态） | Helper 拥有（运行时状态） | 依据 |
|---|---|---|---|
| Tree | `Layout`、`Nodes`、`Links`、`LinksMap`、`VirtualLink` | 撤销/重做栈（`TreeCache`）、`VisibleItems`、`Viewport` | `Interfaces/WorkflowSystem/Components/ITreeComponent.cs` 的 `Layout` / `VirtualLink` / `Nodes` / `Links` / `LinksMap`；`StandardEx/WorkflowTreeEx.cs` 的 `_cache` 与 `TreeCache` |
| Node | `Parent`、`Anchor`、`Size`、`Slots` | `Input` relay、`Providers`（`_scaleTracker` 是组件上的运行期字段） | `Interfaces/WorkflowSystem/Components/INodeComponent.cs` 的 `Parent` / `Anchor` / `Size` / `Slots`；`Templates/ViewModels/NodeDefaultViewModel.cs` 的 `_scaleTracker`；`Templates/Helpers/NodeHelper.Generic.cs` 的 `Providers` |
| Slot | `Parent`、`Channel`、`State`、`Anchor`、`Targets`、`Sources` | 无独立运行时状态（`SlotHelper<T>` 只有事件） | `Interfaces/WorkflowSystem/Components/ISlotComponent.cs` 的 `Targets` / `Sources` / `Parent` / `Channel` / `State` / `Anchor`；`Templates/Helpers/SlotHelper.Generic.cs` 的 `SlotHelper<T>` |
| Link | `Sender`、`Receiver`、`IsVisible` | 无 | `Interfaces/WorkflowSystem/Components/ILinkComponent.cs` 的 `Sender` / `Receiver` / `IsVisible`；`Templates/Helpers/LinkHelper.Generic.cs` 的 `LinkHelper<T>` |

**Helper 是「按实例挂」的，不是全局单例**。`EnsureComponentHelper()` 里 `if (Helper is not <具体类型>) Helper = new <具体类型>()` 是生成器写的（`Src/Generators/VeloxDev.Core.Generator/Writers/WorkflowWriter.cs` 的 `GenerateWorkflowLifecycleBody`）；**手写组件必须自己在构造函数里调 `InitializeWorkflow()`**，见 `Templates/ViewModels/NodeDefaultViewModel.cs` 的 `NodeDefaultViewModel()` 构造函数。

### 唯一写者（single writer）

下面这些状态各自由固定入口写入；绕过那些入口就是 bug：

| 状态 | 唯一写者 | 说明 |
|---|---|---|
| `CanvasLayout.ActualOffset` / `ActualSize` | `CanvasLayout.Update()`（`GUI/GeometryModels/CanvasLayout.cs` 的 `Update`） | 由 `OriginSize` / `PositiveOffset` / `NegativeOffset` / `Scale` 的 partial 变更钩子驱动（`OnOriginSizeChanged` / `OnPositiveOffsetChanged` / `OnNegativeOffsetChanged` / `OnScaleChanged`）。适配器只能写那四个，**不能直接写 Actual\*** |
| `TreeHelper.Viewport` | 适配器（`TreeHelper<T>.OnViewportChanged` 同步虚拟化，`Templates/Helpers/TreeHelper.Generic.cs` 的 `OnViewportChanged`） | 坐标系是**画布局部** |
| `CanvasLayout.ViewportOffset` | 适配器，两个方向各一处：滚动时写回、挂树时读出来恢复 | 坐标系是**画布局部**（`scroll − ActualOffset`，见 `WorkflowSurfaceMath.ViewportOffsetFromScroll` / `ViewportRestoreScroll`）。成对才有意义，见 [extension.md](extension.md) §3.9 第 10 条 |
| `TreeHelper.VisibleItems` | `WorkflowSpatialEx.VirtualizeCore`（`GUI/Virtualization/WorkflowSpatialEx.cs` 的 `VirtualizeCore`） | 任何地方直接改它都会让空间索引与可见集脱钩 |
| `slot.Anchor` | 适配器的 slot-layout 行为，经 `WorkflowLayoutBatch` 合并后测量写入（布局 pass 同帧 `Flush`，其余触发 `Schedule`）；Razor 的 `WorkflowSlotConnectionBehavior` 在起点未测量时经测量流水线补写并记录实测缩放（无流水线时用 `SlotMeasurementAnchor.ApplyMeasuredCanvasCenter`），MAUI 的同一行为在连线开始时用 `WorkflowSurfaceMath.SlotAnchorFromCanvasLocal` 同步起点；两者拖动中只写树指针与候选预览；Razor 的测量批次带 `epoch/frameId/requestId` 走 `SlotLayoutPipelineCore` 认证 | 见 [scheduling.md](scheduling.md) 与 `GUI/Rendering/WorkflowSlotUpdateGate.cs` 的 `WorkflowSlotUpdateGate` 类声明上方的长注释 |
| `VirtualLink` | `StandardSendConnection` / `StandardResetVirtualLink`（`StandardEx/WorkflowTreeEx.cs` 的同名两个方法） | `VirtualLink.Sender/Receiver` 的 Anchor 被直接赋值，不走 setter |
| 连线挂上/摘下树（`LinksMap`、`Links`、两端 `Targets`/`Sources`、`IsVisible`、`UpdateState`） | `WorkflowLinkEx.RemoveLinkFromTree` / `RestoreLinkToTree`（`StandardEx/WorkflowLinkEx.cs`） | 新建连线、批量清理、节点删除、槽删除都只调这两个；调用方只负责批次与 undo 包装 |
| 连接拖拽状态（起点、候选、预览阶段） | `WorkflowInput.For(tree)`（`GUI/Events/WorkflowInput.cs`） | `WorkflowTreeEx.TreeCache` 只留 undo/redo 栈 |
| 一对口能否连接 | `WorkflowTreeEx.EvaluateConnection`（`StandardEx/WorkflowTreeEx.cs`） | 预览、显式查询、落手共用；落手传 `checkSender: false`（发送端能力在拖拽开始时已验） |
| `Anchor` / `Size` 的 `PropertyChanged` | 组件的 setter | `StandardSetAnchor` / `StandardSetLayer` / `StandardMove` / `StandardSetSize` 只赋值，不补发通知 |

### 一个反直觉点：`Anchor` / `Size` 的 getter 返回的是「折叠后的临时对象」

`NodeDefaultViewModel.Anchor` 的 getter 是 `anchor.Collapse(Parent?.Layout?.Scale)`（`Templates/ViewModels/NodeDefaultViewModel.cs` 的 `Anchor` getter），字段里存的是**世界坐标原值**；`StandardSetAnchor` 上方注释明确「in-place mutation of the returned value would write to a discarded copy. All mutations must go through the property setters, which store the ORIGINAL world value.」（`StandardEx/WorkflowNodeEx.cs`）。`node.Anchor.Horizontal = 5;` 对返回值的原地赋值**全部丢失**。`Size` getter 同形（`size.Collapse(Parent?.Layout?.Scale)`），setter 同样直存世界尺寸。`StandardMove` 按同一语义写：`world' = (collapsed + offset) * scale`。读世界值用 `node.GetWorldAnchor()` / `GetWorldSize()`（`Anchor/Size.Expand(scale)`），`Collapse` 与 `Expand` 严格互逆（null/1/0 缩放返回原实例）。

**写侧命令收的不是同一个帧**（`Scale ≠ 1` 时显形）：

| 入口 | 收什么帧 | 依据 |
|---|---|---|
| `SetAnchorCommand` | **世界**帧，原样存 | `StandardEx/WorkflowNodeEx.cs` 的 `StandardSetAnchor` |
| `SetSizeCommand` | **世界**帧，原样存 | `StandardEx/WorkflowNodeEx.cs` 的 `StandardSetSize`（`component.Size = new Size(size.Width, size.Height)`） |
| `MoveCommand` | **视图**增量，内部乘 `Scale` | `StandardEx/WorkflowNodeEx.cs` 的 `StandardMove`（`Anchor.Expand`） |

⇒ 把节点的位置**报出去**（Agent 工具面、宿主、外层 API）用 `WorkflowNodeEx.GetWorldAnchor` / `GetWorldSize`（即 `Expand`）回到世界帧；渲染与空间索引留在折叠帧。`WorkflowSurfaceMath` 的 `ToCanvasLocal*` 是 `scroll − ActualOffset` 的画布局部帧，`WorldAtViewportCenter` 返回世界帧。非 1 缩放的读/写往返钉在 `NodeGeometryToolTests`（`MoveNode_LandsWhereADragWould_AtANonUnitScale` 等）与 `AnchorSizeCollapseTests`。

---

## 三、管线

### 3.1 模型树 / 结构变更（含撤销）

```
调用方 → 组件命令（IVeloxCommand）→ 生成的命令体 → Helper.Xxx(...) → StandardEx.StandardXxx(...)
                                                                        ↓
                                                          TreeHelper.Submit(ActionPair)   ← 唯一入栈口
```

- 命令是生成器按约定成员名生成的（`NodeDefaultViewModel.cs` 里手写的 `Move` … `Close` 命令成员是手写版，生成版见 `Writers/WorkflowWriter.cs`）。命令体的形状是 `if (parameter is not X) return; Helper.Y(...)`。
- `IActionPair` 只是 `(Action Redo, Action Undo)`（`ActionPair.cs` 的 `ActionPair`）。
- 栈在 `TreeCache` 里（`ConditionalWeakTable<ITreeComponent, TreeCache>`，`StandardEx/WorkflowTreeEx.cs` 的 `_cache` 与 `TreeCache`），**按 Tree 实例隔离**；`StandardSubmit` 在 Redo 成功后清 redo 再入 undo，Undo/Redo 在闭包成功后换栈，失败原栈不动并上抛异常（见 [undo-specifications.md](../../specifications/undo-specifications.md)）。

### 3.2 连接建立（两阶段协议）

```
SendConnection(senderSlot) → 校验 sender 方向 → 设 VirtualLink 双端 Anchor → ConnectionSender = slot，State = PreviewSender
ReceiveConnection(receiverSlot) → 校验 receiver 方向 → RaiseConnecting（宿主可逐次否决）→ EvaluateConnection（含 ValidateConnection）
                                → 拒同节点 → 收集 sender 清理/同向冲突/receiver 清理 → 单个 ActionPair 移除旧线并连新线（StandardCommitConnection）
```

依据：`StandardEx/WorkflowTreeEx.cs` 的 `StandardSendConnection` / `StandardReceiveConnection`。**注意校验全在 receiver 侧**：`SendConnection` 只查 sender 自己的能力和容量。发送/接收能力、同节点与 `ValidateConnection` 只有一份实现（`EvaluateConnection`），预览与落手共用；`Connecting` 仍只在落手时发。

#### 3.2.1 拖动中的连接预览（候选口与阶段）

```
每次指针移动 → SlotHitTestEx.HitTest(tree, x, y)            ← 七家共用，槽锚点的几何命中（NaN 跳过，最近的赢）
             → tree.StandardSetPreviewReceiver(slot)         ← 唯一写入口；同一个候选直接返回，不重跑校验
                 ├ slot == sender 视为「不在任何候选上」
                 ├ tree.StandardCheckConnection(sender, slot) → ConnectionCheck
                 │     SenderCannotSend / ReceiverCannotReceive / SameNode / RejectedByRule
                 ├ 仅当框架判定有效 → WorkflowInput.PreviewValidating（宿主可 Reject → RejectedByHost）
                 ├ 候选 Slot.State |= PreviewReceiver（无效候选也标）
                 └ WorkflowInput.PreviewState / PreviewCheck → 虚拟连线的 IConnectionPreviewLink.Preview
```

- 状态全部挂在每棵树的 `WorkflowInput.For(tree)`：`ConnectionSender` / `PreviewReceiver` / `PreviewState` / `PreviewCheck` / `PreviewChanged` / `PreviewValidating`。虚拟连线通过可选能力接口 `IConnectionPreviewLink` 拿到 `Preview`（`LinkDefaultViewModel` 实现；真实链接不必实现）。
- **`ConnectionCheck` 是显式查询口**：`var check = tree.StandardCheckConnection(sender, receiver)`，纯函数、无事件、不改状态，可在拖动前批量预判。它和预览共用同一套规则；`Connecting` 不在这套规则里（松手时按次否决）。
- **`PreviewCheck` 是当前候选的结果缓存**：没有候选时为 `null`；无效候选也带原因。`PreviewChanged` 的 args 同时带 `Check`。`PreviewValidating` 只在**框架已判定有效**的新候选上触发（同一候选只触发一次），宿主只能把有效收窄为 `RejectedByHost`，不能把框架的拒绝翻成有效。
- **`StandardRefreshConnectionPreview()` 是异步校验收尾口**：宿主在 `PreviewValidating` 里先 `Reject("checking")`，异步结果回来后调它重跑当前候选；`StandardSetPreviewReceiver` 在候选未变时不重跑 `ValidateConnection`。
- **`StandardUpdateState` 必须保留 `PreviewSender | PreviewReceiver` 两位**：它按 Targets/Sources 重算 `State`，不保留就会把刚设上的预览位当场抹掉。
- **预览不是裁决**：`PreviewState.ValidTarget` 只表示框架规则会接受（且宿主预览检查没拒）；`ITreeEvents.Connecting` 与 `ValidateConnection` 仍是松手时的唯一否决点，拖动期间不抬 `Connecting`。
- **七家都走几何命中而不是路由 `PointerEntered/Exited`**：WPF / Avalonia / Jalium 在 `VirtualLink.IsVisible` 时整段不转发指针移动；Razor 的预览/落手以 DOM 槽位 id 仅作未测量槽位回退，实测锚点优先。`SlotHitTestEx` 用与 `SetPointerCommand` 同一个画布局部（折叠）帧，七家因此同一套。
- **橡皮筋在节点卡之下**：连线层 z-index 为负，拖回本节点时红/绿线会被卡片遮住中段，只露出卡外的一截。

### 3.3 编译 → 运行

**门面只负责收集入口**：`WorkflowEngine.CompileAsync(WorkflowCompileRequest)` 用 `Tree` / `Nodes` / `Node` 三选一选择来源；tree 读 `CompileEntryPointRegistry.SnapshotAsync(tree)` 的 open 表，nodes 批次检查显式批次的 open 状态，单节点直接采用请求里的 `Role`。每个入口解析一次 `IPlanCompiler`（compile scope，缺失时 `IPlanCompilerFactory`，再缺失内置 `CompilerViewModel`）。`InitializeWorkflow` 只登记；`ICompileEntryPoint` 是空标记，默认 closed，`OpenEntryPoint` / `CloseEntryPoint` 显式改状态；`Parent` 变化只把表项迁到新树，不改 open 状态。

```
WorkflowEngine.CompileAsync(WorkflowCompileRequest, ct)     CompilerEx/Facade/WorkflowEngine.cs
  ├ Tree  → SnapshotAsync(open entries)
  ├ Nodes → 批次里 open 的入口
  └ Node  → 单节点 + CompileRole
  ↓ 每个入口
IPlanCompiler.CompileAsync(CompilePlanRequest)              CompilerEx/Compile/CompilerViewModel.Plan.cs
  ├ Role.Root     → BuildPlanTopologyAsync（沿 Targets 前向）
  └ Role.Terminal → BuildAncestorConeAsync（沿 Sources 反向）→ 拓扑限制在锥内
  → IGraphAnalyzer.Analyze(topology, WorkflowCompileOptions) GraphAnalyzer / GraphPlanEmitter
  ↓
CompiledGraph { Plan: GraphPlan, Mode, Capabilities, CompileBindings }
  GraphPlan { Mode, Capabilities, Nodes, NodePlans, Edges, Loops }   CompilerEx/Compile/Model/GraphPlan.cs
  ↓ 每个节点把 NodeCompileInfo { Order, InputNodes } 记进绑定表（graph.TryGetCompileInfo）
WorkflowEngine.RunAsync(...) → RuntimeEngine.RunAsync        CompilerEx/Facade/WorkflowEngine.cs
  → (context as IRuntimeExecutionHost)?.PlanExecutor ?? new GeneralGraphExecutor()
  → IPlanExecutor.ExecuteAsync(plan, context, ct, resumeFrom)   Runtime/Plan/GeneralGraphExecutor.cs
    → DefaultNodeDriver.DriveAsync(node) → IEngineSignalPort.SendAsync(node, ReceiveSignal)
      → 组件 handler，或 NodeHelperSignalAdapter → node.GetHelper().ReceiveAsync(context, ct)
```

- **计划是唯一编译产物**：`Pnfj` / `SeriesParallel` / `Dag` / `Cyclic` 都发一份 `GraphPlan`；`CompiledGraph.Plan` 是它，`Mode` / `Capabilities` 只是镜像。`GeneralGraphExecutor` 对单入单出的无环链有内部快路径（按 `Order` 逐节点驱动；遇重定向复位或前驱产物缺失交回完整调度器）。
- **扇出是并发的**：一轮就绪批次里各分支异步交错，每分支一个 `BranchRuntimeContext` 门面；`MaxParallelBranches` 限制一批。默认 `ExecutionThreading.Inline` 留在宿主 `SynchronizationContext`；显式 `ThreadPool` 只把节点体交给线程池，见 [runtime-threading.md](runtime-threading.md)。并发取舍、确定性、不能用 `AsyncLocal` 的原因见 [compiler-execution.md](compiler-execution.md)。
- **调度 / 循环区域 / 重定向 / 检查点 / 快照**见 [compiler-execution.md](compiler-execution.md) §十一、§十三、§十四；2PC 见 [transactions.md](transactions.md)。
- **执行引擎只依赖接口**：`RuntimeEngine` 与 `GeneralGraphExecutor` 从 context 读 `IRuntimeServices` 与 `IRuntimeState`；节点面是 `IRuntimeContext` 组合面（`ITaskContext` + 身份/进度/日志/数据流/共享变量/重定向），`RuntimeContext` / `BranchRuntimeContext` 实现并转发，自定义 context 只需实现节点实际读取的组合面。宿主服务经 `IGraphServiceHost` / `IRunServiceHost` / `ICompileServiceHost` 接入；`ContainerTreeHelper` 是 graph scope 的宿主与转发入口，执行面按 run → compile → graph → application 解析，事件面固定 graph scope。
- **编译身份**只有 `Order`（全局驱动序，0 起）与 `InputNodes`（汇合点上游来源，定义在 `CompilerEx/Compile/Contracts/ICompileContext.cs`）；计划外节点没有绑定。节点另收 `NodeCompiled` 观察（`CompileContext` 副本），引擎不回读。
- **Router 的静态/动态由编译期答案决定**：`OnCompileResolveRouteKey` 返回非空 → 写进 `PlanEdge.RouteKey`，只激活匹配的边；返回 `null` → 所有分支为条件边，运行期从载荷重解析。`WorkflowCompileOptions.RouteKeyResolver` 可覆盖。`RouterCompileMode` 只是用户/Agent 面的标签，编译器不读它。
- **Redirect 是运行期契约**：无环计划接受支配失败节点的目标，重置被支配后缀；循环计划接受最内层区域或其祖先，映射到该区域 header 并从第 0 轮重开；其余以 `RedirectUnsupported` 拒绝。上限 `MaxRedirects = 50`；每次接受 `context.Attempt++`。`Warn` 是一行日志，`Error` 与未捕获异常进入失败/重定向路径（见 [compiler-execution.md](compiler-execution.md) §六、§十三）。
- **汇合聚合**：`NodePlan.InputNodes.Count > 1` 时 `DefaultNodeDriver.DriveAsync` 写 `NodeInput.Many(arrivals, declaredCount)`（`Runtime/Model/DefaultNodeDriver.cs`），`Source` 是来源节点引用（`WorkflowReferenceEqualityComparer<T>`）；单输入/链式是 `NodeInput.Single`。`ITaskContext.Input` 只读，引擎经 `IInputSettable` 写；会话载荷走可选 `IRuntimePayloadHost`。
- **统一入口与选项**：`WorkflowCompileRequest` 带 `CompileRole` 与 `WorkflowCompileOptions`；`Role` 只对单 `Node` 有效（`Tree` / `Nodes` 设非 `Root` 抛 `ArgumentException`）。`MaxLoopIterations` 默认 8，`AllowUnboundedCycles` 控制无界环，`MaxAnalyzedNodes` 限制 SP 归约规模，`JoinPolicyResolver` / `LoopPolicyResolver` 覆盖推断。
- **引擎图是计划的派生只读拓扑**：`GraphPlan` 实现 `IEngineGraphPlan`，`OnDeserialized` 重建；非 `GraphPlan` 的外部计划由 `EngineGraphCompiler.Build` 首次构建。节点 id = `Nodes` 下标，其余 id 沿用 `PlanEdge.Id` / `LoopRegion.Id`。不归档、不进检查点（检查点只写字符串键）。`GeneralGraphExecutor` 经 `EngineComponentTable` 按引擎 id 调度。
- **C# 15 索引器糖**集中在 `WorkflowSystem/StandardEx/Indexers/`（命名空间 `VeloxDev.WorkflowSystem.StandardEx`）：`NodeInput[…]`、`GraphPlan[…]`、`CompiledGraph[node]`、`EngineGraph[各类 id]`、`ISharedVariables[string]`、`ITreeComponent[Viewport]` 只是 `TryGet*` / `QueryNodes` 的投影；缺失/歧义抛 `KeyNotFoundException`（EngineGraph 沿用 `ArgumentOutOfRangeException`，树索引器沿用 `ArgumentNullException`）。`EngineGraph` 不提供 `this[int]`。

**UI 可见的写入必须回宿主上下文**：命令体在 `CommandPipeline` 的线程池线程继续执行，`HasCompiledGraphs` / `RuntimeContext` / `IsActive` / `BeginWorkflowRun` 被 WinUI 绑定（WinUI 不替后台 `PropertyChanged` 编组）；demo 的 `ControllerViewModel` 构造时记下 `SynchronizationContext`，把这些写入包回创建线程。执行期间节点在引擎线程写 `LastStatus` 等属性同样可能不刷新平台绑定。

### 3.4 渲染（几何）

```
适配器的 slot-layout 行为 → WorkflowLayoutBatch 合并/指纹 → 测量 → 写 slot.Anchor（画布局部坐标）
节点视图读 node.Anchor / node.Size  ← getter 按 Layout.Scale 折叠（除以 Scale）
连线视图读两端 slot.Anchor → 首行调 link.IsRenderReady()  ← NaN 就 return
```

- **`WorkflowSurfaceMath` 是全模块的坐标数学**（`GUI/Math/WorkflowSurfaceMath.cs` 的 `WorkflowSurfaceMath`）。
- **连线的形状归 Core 算**：`LinkCurve.LinkCurvePoints(link, 起点, 终点, pullMinimum)` 给出四个控制点，`LinkCurve.BuildLinkCubic(...)` 把同一条采样成命中用的 `LinkCurve`；两个函数同源（`GUI/Interaction/LinkCurve.cs`）。控制点沿**每个口自己那条边**的外法线拉，不是写死水平；任一端没有节点就退回房规（起点 +x、终点 −x）。
- **方向只看端点坐标相对于父节点的位置**（`PortOutward(x, y, node)`）：不读 `slot.Anchor`，也不看发送端/端口画在哪条边。前提是端点坐标与 `node.Anchor` / `node.Size` 同系；七家的端点坐标都与 `slot.Anchor` 同系（Jalium 也由 `WorkflowSlotLayoutBehavior` 实测写回 `slot.Anchor`）。
- **NaN = 未测量**。只有 slot 的 anchor 默认 NaN（`Templates/ViewModels/SlotDefaultViewModel.cs` 的 `anchor` 字段；生成器版见 `Writers/WorkflowWriter.cs` 的 `GenerateSlotBody`）；`Anchor` 类构造默认 `0d`（`GUI/GeometryModels/Anchor.cs`）。node 的 anchor 默认 `0` 或 `[DefaultAnchor]`（`GenerateNodeAnchorInitializer`）；`VirtualLink` 双端在重置时回到 NaN（`StandardEx/WorkflowTreeEx.cs` 的 `StandardResetVirtualLink`）。检查在 `GUI/Rendering/WorkflowSlotUpdateGate.cs` 的 `IsLinkRenderReady`，包装在 `GUI/Rendering/WorkflowLinkRenderEx.cs` 的 `IsRenderReady`（额外看 `IsVisible`）。测量写入真实坐标后绑定自动刷新，不需要事件或时间戳；未挂到节点的 slot（`Parent is null`）直接算就绪（`EndpointReady`）。
- **同一套 NaN 约定贯穿空间索引**：bounds 为空/NaN 的条目登记但不进网格（`GUI/Virtualization/SpatialGridHashMap.cs` 的 `Insert`），端点未定位时连线对返回 `Empty` bounds（`NodePairBoundsProvider.cs` 的 `CalculateBounds`）。
- 坐标系：`SlotAnchorFromVisualCenter` = `视觉中心 − ActualOffset`（画布局部），`SlotAnchorFromNode` = 节点锚点 + 局部偏移，`SlotAnchorFromCanvasLocal` 用于已是画布局部坐标的情形（`WorkflowSurfaceMath.cs`）。
- 渲染变换是 `ScaleCollapse` = `(1/scaleX, 1/scaleY, -anchorX, -anchorY)`（`WorkflowSurfaceMath.cs`）。`CanvasLayout.Update()` 在 `Scale < 1` 时把 `ActualSize` 放大 `1/Scale`（`CanvasLayout.cs` 的 `Update`），让折叠后的内容不越出画布。
- **流光**：WPF / Avalonia / WinUI / WinForms 每棵树一个 `WorkflowFlowClock`（`Examples/Workflow/Common/Lib/ViewModels/Workflow/WorkflowFlowClock.cs`），所有 LinkView 共订同一个 30fps 周期；Blazor 的逐帧在 `Examples/Workflow/Blazor/Demo/Demo/Scripts/flow.ts` 的共享 `requestAnimationFrame`（30fps、IntersectionObserver 停掉屏外链接；`wwwroot/flow.js` 是构建产物）。

### 3.5 虚拟化

```
TreeHelper.Install → tree.EnableMap(CellSize, VisibleItems)       Templates/Helpers/TreeHelper.Generic.cs 的 Install
                   → SetVirtualizePrefetch(PrefetchRange) → 空间网格建立 + 预取范围
TreeHelper.Viewport 写入 / 小地图 RequestVirtualizePrefetch / 画布平移 PrepareVirtualizePanPrefetch → Virtualize(Viewport)，调用线程同步执行   GUI/Virtualization/WorkflowSpatialEx.cs 的 Virtualize
TreeHelper.MarkDirty() → 10fps Tick tick（tick 线程只判脏）     Templates/Helpers/TreeHelper.Generic.cs 的 MarkDirty / Update
                   → 送宿主上下文 → Virtualize(Viewport) → VisibleItems 更新
                   → BroadcastVisibleItemLayout()（对每个可见节点重发 Anchor/Size）
```

- **标脏来自命令行**：`NodeHelper<T>` 的 `SetAnchor` / `SetSize` / `Move` 改完模型就调 `Component?.Parent?.GetHelper().MarkDirty()`（生成的 `MoveCommand` / `SetAnchorCommand` / `SetSizeCommand` 走这三个）；直接写 `node.Anchor` 不标脏。
- **只有带参数构造开虚拟化**：`TreeHelper(cellSize)`（静态预取范围 0，默认关闭）与 `TreeHelper(cellSize, prefetchRange)`；默认网格 `DefaultCellSize = 200`、`DefaultPrefetchRange = 0`，无参构造仍 `useVirtualization = false`（`Templates/Helpers/TreeHelper.Generic.cs` 的 `TreeHelper()` 与带参构造）。「图每次都全渲染」十有八九是用了无参构造。
- **预取是虚拟化查询的一部分**：`VirtualizeCore` 查询 = 每个区域先加 `SetVirtualizeInset`（标尺带）再加静态预取范围（默认 0 关闭；四边）；平移/小地图目标不依赖静态范围，仍按目标区域单独扩大查询；`RequestVirtualizePrefetch(tree, base, target)` 把当前视口与预取目标作为**分开**的查询区域分别查询后合并（不把两者之间的空隙整个拉进查询），小地图拖拽每次指针移动调用、释放时 `ClearVirtualizePrefetch` 清目标；画布平移在提交新视口前调用 `PrepareVirtualizePanPrefetch`，由 `WorkflowSurfaceMath.PanPrefetchViewport(current, previous)` 把当前视口沿移动轴平移半视口作为目标，`VirtualizationPrefetchState.SetTarget` 只更新元数据、下一次 `Virtualize` 带上——WinUI 画布平移同步 `VirtualizeAtScroll`，其余适配器经 `UpdateVisibleRegion` / 同步 `Viewport` 写入，平移结束、捕获丢失或卸载时清理目标。元数据是不可变 `VirtualizationPrefetchSnapshot`；`VirtualizationPrefetchState` 用 `Volatile`/`Interlocked` 的 dirty 与 processing 旗标合并请求，处理中到达的最新元数据在当前趟后补一趟；`PrefetchStates` 随 `ClearMap` 清理。
- **跨线程 `Virtualize` 保留最新值**：同一线程嵌套直接返回（外层趟赢）；别的线程只写 `VirtualizeState.Pending`，持有者跑完当前趟后补一趟；`ClearMap` 移除该状态。
- **tick 线程不碰可见集**：helper 在 `Install` 时记下 `SynchronizationContext.Current`，脏了就把 `Virtualize + BroadcastVisibleItemLayout` 整趟 post 回该上下文，用 `uiPassQueued` 合并背压。每次 `Install` 递增 `installVersion` 并重置 `uiPassQueued`，`Uninstall` 清掉自动捕获的上下文；旧线程里迟到的回投因版本不符被丢掉。每代安装状态 `TreeVirtualizationPassState` 与构造函数缓存的 `SendOrPostCallback` 让脏趟投递不建闭包、逐趟零分配（`TreeHelperTickTests`）。无上下文宿主在 tick 线程内联执行（Debug 下提示一次 `WarnMissingHostContextOnce`）；宿主在非 UI 线程装 helper 时用 `new TreeHelper<T>(cellSize).SetSynchronizationContext(ctx)`，显式值（含 null）跨安装保留。
- **两张索引**：节点网格 `_nodeMap` 与节点对（连线）网格 `_nodePairMap`（`WorkflowSpatialManager.cs`）。连线在两端未索引时进 `_pendingLinks`，节点插入后 `RetryPendingLinks()` 补挂。
- 每趟虚拟化走 `CollectAgentBounds` / `CollectNodeProviders` / `TryGetLink`（`WorkflowSpatialManager`），结果填进 `Scratch`（`VirtualizationScratch`）的复用缓冲；`QueryNodes` 供 Agent 视口查询。扩张 `expansionDepth: 1`，把刚好在视口外但连线穿过视口的端点捞出。
- **可见集顺序与缓冲复用无关**：`VirtualizationScratch` 的 `VisibleNodes` / `DesiredSet` 用引用比较器，`Clear` 后按同样插入序重填。
- `SpatialGridHashMap.CollectInto` 是 `Query` 的非迭代器同序遍历；两者共用 `_queryScratch`，同一次调用内不要交叉再发起查询。
- **查询之前索引必须补齐**：`SpatialGridHashMap.Query` 先跑 `EnsureIndexed()`：补上重入守卫延后的 `ResyncGrid`，并给边界为空的条目（视图未测量、登记了但不在任何格子里）再读一次 `Bounds`，变成有限值就补进网格。不补的后果是永久性的——那类条目任何查询都碰不到，移动视口救不回来。`WorkflowSpatialManager.CollectAgentBounds` 也在查询前补一次 `RetryPendingLinks()`。
- 重入守卫、bounds 空/脏态、resync：`GUI/Virtualization/SpatialGridHashMap.cs` 的 `_unindexed` / `_boundsDirty` / `OnItemPropertyChanged` / `EnsureIndexed` / `ResyncGrid`；`WorkflowSpatialEx.cs` 的 `VirtualizeStates` / `Insets` / `PrefetchStates` 表。
- `SpatialGridHashMap.InvalidateBounds` 只置脏位，`Bounds` 读取时才重算并集；连续移动/缩放 N 项只在读取时做一次并集计算。回归：`SpatialGridHashMapTests.Bounds_AfterItemMoves_Updates`。
- 多选组拖动 `Examples/Workflow/Common/Lib/ViewModels/Workflow/NodeSelectionViewModel.cs` 从 `WorkflowSelection` 读成员，按下组框时建一次 `NodeGroup`，拖动期间复用并直接读它的当前边界刷新选择框，松手或选区变化时清空缓存；组拖动经 `NodeMoveGesture` 在结束/取消时提交一步，并向 `WorkflowInput.RequestOverflow` 发越界信号。
- 热路径几何读写走 `WorkflowNodeEx.ReadWorldAnchor`/`ReadViewGeometry`：`NodeDefaultViewModel` 直接暴露已存世界字段，`NodeBoundsProvider`、`NodeGroup.Bounds/Move`、`StandardMove`/`ComputePlacement` 与 `GetWorldAnchor/GetWorldSize` 在非单位 Scale 下不创建 `Collapse`/`Expand` 临时 `Anchor`/`Size`。回归：`NodeGroupTests.Move_AndBounds_AtNonUnitScale_StayWithinPerNodeAllocationBudget`、`NodeSelection_GroupFrameDrag_ReusesTheGroupAcrossFlushes`。
- 视口修正 `RulerBand` → `SetVirtualizeInset`（`WorkflowSpatialEx.cs` 的 `SetVirtualizeInset`）：只影响 `Virtualize` 内部的查询膨胀，不动权威的 `Viewport`。
- **视图系统**：契约在 `Interfaces/WorkflowSystem/ViewHosting/`，通用流程在 `WorkflowSystem/ViewHosting/`（`ViewHostCore` / `ViewPoolCore` / `ViewSourcePipelineCore`）；WPF / Avalonia / WinUI / MAUI / Jalium / WinForms 各自实现各层并由 `ViewSourcePipeline` 闭合，入口是 `ViewPool` 附着属性。Razor 是 renderer-native 例外。见 [view-hosting.md](view-hosting.md)。

### 3.6 交互（命中测试与标准输入）

**① 手势在适配器**：命中谁、拖动还是连线，判断在 Behavior 里，判断完调组件的 `IVeloxCommand`（如 `node.MoveCommand` / `slot.SendConnectionCommand`）→ `StandardEx` → 改模型 → 属性通知 → 视图重绘。

**② 输入归 Core，是一套标准输入**：

```
连线视图画完 → link.PublishCurve(曲线, 自己)      // 视图是形状的所有者，也是事件的 Source
适配器把原生指针/按键翻译成标准输入 → WorkflowInput.For(tree).Route(args)
    → 按 args.Target 展开祖先链（link→tree / slot→node→tree / node→tree / 空白→tree）
    → 每级取 IInputEvents.Input 派发（目标先、祖先后）
    → 指针换了目标时先给留下那个发 Exited、给新那个发 Entered
    → Core 默认不动模型：KeyDown 只路由（可选 Escape 预设见下），删不删由定了 KeyDown 的宿主决定
```

- 输入类型在 `GUI/Events/Input/`（命名空间 `VeloxDev.WorkflowSystem.Input`）：`PointerEventArgs` 子类、`KeyEventArgs`、`MouseButton`、`InputModifiers`、`InputKey`（未知键报 `Unknown` + `RawKeyCode`）。适配器用 `WfInput` / `Wf` / `PlatformInput` 别名（见 [input-alias-specifications.md](../../specifications/input-alias-specifications.md)）；每个适配器的 `WorkflowSystem/Input/<Platform>InputMapper.cs` 是构造 args 并调用 `Route` 的唯一地方。
- `WorkflowInput.For(tree)`（`GUI/Events/WorkflowInput.cs`）每树一个实例（`ConditionalWeakTable`），持有 `HitRadius` / `IsSuspended` / `PointerTarget` / `HoveredLink` / `Scroller` / `Navigator` / 预览状态与宿主指针捕获。`IInputEvents.Input`（`InputRelay`）由四组 Helper 实现；订阅 `((IInputEvents)link.GetHelper()).Input.PointerEntered += …`。
- `Position` 是画布局部坐标，`Position.Layer` 取来源视图图层；指针本身没有图层，`SetPointerCommand` / 虚拟连线终点取起点那一端的图层（`StandardSetPointer`）。
- **命中归适配器判**：从来源视图的 `DataContext`（标记平台）、`ViewModel`/`Tag`（WinForms）或 `PointerInputPacket.TargetId` / `PointerHitResult.TargetId`（Razor 的 `data-veloxdev-node-id` / `-slot-id`）认出节点/插槽，认不到才回退 `LinkHitTestEx.HitTestVisibleLinks`。命中判据是视图**已发布的曲线**（`PublishCurve` 的运行期几何），不是锚点测没测到；`PublishCurve(null)` 撤回。命中面只是画出来的描边，半径 `LinkHitTestEx.DefaultHitRadius`（6）；被卡片遮住的中段不应答，端口例外。曲线不序列化。
- **悬停目标与离树**：`WorkflowInput` 订阅 `ITreeHelper.LinkRemoved`/`NodeRemoved`，当前 `PointerTarget` 是被删组件（或该节点下的插槽）时清空并补发 `PointerExited`；被删 Link 的视图高亮因立即退出，Undo/Redo 恢复同一实例不会复活悬停/选中高亮。被删组件持有键盘焦点时桌面适配器把焦点收回表面根（WPF/Avalonia/WinUI/WinForms），WPF/Avalonia 全局面板快捷键挂在窗口 / `TopLevel` 而非表面子树，删元素后 Ctrl+Z/Delete 等不再需要先点画布。
- **组选交互层**：活动手势经 `WorkflowInput.BeginPointerGesture()` / `EndPointerGesture()`（`IsPointerGestureActive`）独占指针，浮层不得在活动手势期间按来源丢弃 move/up；帧矩形用透明 blocker 在非选中内容之上、选中节点/插槽之下，帧边框最上，帧下非选中节点/控件/连线全屏蔽，帧外内容正常命中；帧体拖动整组、右键组菜单、双击等同空白双击清组选。
- **组选通道**：`WorkflowSelection.For(tree)` 是每树唯一节点选择状态（成员为仍挂树的节点引用，Link 不是成员，1 个节点也是组选态）；通道自己订阅 `Nodes` 集合/属性与节点 `Parent`/`Deleted` 做成员对账，订阅布局 Scale 与选中节点 Anchor/Size 触发 `BoundsChanged`，并抛出 `Changed`/`BoundsChanged`/`MemberRemoved`。Agent 注意力聚焦（`WorkflowAgentSelection`）与 GUI 组选共用这一条；组选框显示门槛 ≥2。
- **Escape 预设**：`WorkflowInput.EnableEscapePreset()` 由适配器与 `Core.WebAssembly` 接入；键经 `Route` 且未被 `PreventDefault`/非重复时，先调用 `PushCancelScope(Func<bool>)` 栈顶活动步骤的取消闭包（组选 marquee/组拖动、Core 连接拖线、宿主菜单/工具拖拽），无步骤被取消才清空 `WorkflowSelection.For(tree)`。取消不做回滚，底层有净变化时按一步入撤销。
- **溢出检测区域**：`ISurfaceOverflowRegionDetector.Detect(context, target)` 返回 `SurfaceOverflowRegion`（每轴 `[-1,1]` 有符号驱动）；`WorkflowInput.OverflowRegionDetector` / `OverflowHandler` 未显式赋值时先从树的 graph scope 解析对应服务（provider 变化重解析）；无显式值且 scope 无服务时回退 `DefaultSurfaceOverflowRegionDetector`（检测区域是可见视口之外，元素越出边缘后按越出深度在 `EdgeRatio`=0.1 × 视口跨度内把驱动从 0 渐增到 1）/ `DefaultSurfaceOverflowHandler`；显式属性优先。`WorkflowInput.ResetOverflowDrive` 清平滑状态，`Route(PointerEventArgs)` 在按压/释放时清活动请求。
- **越界管道**：`WorkflowInput.RequestOverflow(SurfaceOverflowContext[, ISurfaceOverflowHandler])`；上下文含装箱 `Context`、当前/预期视口与 `[Flags] SurfaceOverflowActions`；目标 `SurfaceOverflowTarget` 给 Tree/Layout/Scroller/Surface/ScrollHost/Input；默认处理器用检测器驱动并做 `DriveSmoothing`=0.25 指数平滑，每信号滚动增量 = 驱动 × 视口跨度 × `MaxScrollStepRatio`=0.02，驱动为 0 的轴不滚不扩；`ExpandCanvas` 先于滚动把目标扩到可达（该侧增长 `max(差额, ProportionalExtendStep)`，`DefaultPanExtendRatio`=0.15 × 轴基础范围，循环调用 `ScrollHost.ExpandCanvas()` 重读范围直到两轴可达），然后 `Scroll` 一次写入目标；`RequestOverflow` 默认路径激活 `TickManager` 的 `SurfaceOverflow` FixedUpdate ticker（16ms）持续检测/驱动，直到 `ClearOverflowRequest`（Route 按压/释放自动清，ticker 经捕获的宿主 SynchronizationContext 回投）；`AdvanceOverflow` 手动一步，`Changed` 时抛 `OverflowStepped`；`ResetOverflowDrive` 只清平滑；`UpdateOverflowExpectedViewport` 只替换活动预期视口不推进步进，组选在 `OverflowStepped` 里按视口局部位移同步移动节点并更新预期视口，保持屏幕位置在区域内被持续外拉；自定义处理器走带 handler 重载（同步单次），自定义区域策略走检测器接口。C# 侧当前由组选拖动发起（预期视口取含 padding 的选择框），TS 完整 Demo 的组/节点拖动也经 `surface.overflow` 发同一信号。滚动下界默认 0，坐标可为负的宿主实现可选 `ISurfaceScrollHostRange` 提供最小偏移；默认处理器把所有平台的溢出滚动目标按 1 单位网格对齐（宿主可用可选 `ISurfaceScrollHostOffsetGrid` 覆盖步长，≤0 为连续），并让 `SurfaceOverflowResult.Viewport` 使用同一量化值，避免滚动与节点渲染分别取整造成跟随滚动时亚像素抖动。
- 一次动作一个 `WorkflowEventHandle` 沿链共用：`PreventDefault` 阻止框架这一手（Delete 即拒绝删除），`StopPropagation` 阻止祖先，二者都不设则照旧。`IsSuspended` 在菜单开合时置位，期间指针跟踪不动（`Exited` 也认）。按键的 target 取路由维护的指针目标，树级快捷键在空白画布或节点上都到得了树。

- 宿主可用 `CapturePointer(owner, scope)` 认领匹配的指针事件：捕获期间 `Route` 跳过目标组件与进入/离开合成，事件以 `Target == null` 只落到树上，原悬停目标补发一次退出并清空 `PointerTarget`；`ReleasePointerCapture(owner)` 归还，归还不匹配时返回 `false`。`TryRouteCaptured` 在 `Route` 开头拦截。
- 节点的多选背景板用同一个捕获：框可见时框内目标不是选中节点/选中插槽就把事件收到树（背景板下的非选中元素不可交互）；七家适配器把源在 `MinimapOverlay` 内的指针事件跳过路由，小地图按压/拖动不改变选择。
- **模型层事件**经能力接口暴露：`INodeEvents`（`Moving/Moved`、`Resizing/Resized`、`Deleting/Deleted`）、`ISlotEvents`（`ChannelChanging/Changed`）、`ITreeEvents`（`Connecting/Connected`）；`Xxx…ing` 在动手前可被 `PreventDefault` 拒绝，`Xxx…ed` 携带同一句柄。能力接口不并入 `INodeHelper`。`Connecting` 与 `ValidateConnection` 复合（任一说不就不连）。
- **图层**：交给宿主的完整落位（如 `NodeMoveEventArgs.From/To`）必须带来源图层，不用 `new Anchor(x, y, 0)`。
- **右键菜单**：Core 没有菜单事件；适配器从自己的 `PointerPressed(Right, link)` 弹出并记账 `IsSuspended`，菜单随线的删除关闭靠已有的 `tree.GetHelper().LinkRemoved`（七家各订一次）。
- **悬停外观**归宿主/demo：订那条线自己的 `Input.PointerEntered` / `PointerExited`；Core 无 `ILinkHighlight`。
- **滚轮**：平台滚动容器不许滚画布，适配器拦下、路由再裁决；无人 `PreventDefault` 时执行平台同一步长的默认竖滚（WPF 一格 48 = 3 行 × 16；Avalonia 一格 50）。订阅方置 `PreventDefault` 后经 `WorkflowInput.Scroller`（`IWorkflowSurfaceScroller`，收滚轮增量）决定往哪滚；Shift+滚轮横滚是宿主订阅（读事件自带的 `Modifiers`），七家 Trimmed 与 Full Demo 同一段逻辑。`DeltaY` 正 = 远离用户，`DeltaX` 正 = 向右（`ScrollBy` 同号）；demo 的 `Shift+竖滚` 需自行取反。WPF/Jalium 事件无横轴分量，Avalonia 默认滚 `ScrollBy(0, …)`；Razor 在 JS 用 `wheelPixels` 归一步长，并在调用 `RequestWheelScroll` 时把 `deltaY` 取反为「远离用户为正」（`deltaX` 不取反）；C# `RequestWheelScroll` 返回 `WorkflowWheelScrollResult`（含默认滚动帧），主机 Shift+滚轮经 `Scroller.ScrollBy` 接管。
- **绝对定位**：`node/slot/link.Locate()`（`WorkflowNavigationEx`）只按模型换算画布局部点（节点矩形中心 / 父节点矩形中心 / 两端节点矩形中心中点），经 `WorkflowInput.Navigator.CenterOn` 滚动，不改缩放；目标越界时按差额延展画布（`WorkflowSurfaceMath.ClampScrollOffset`）。没有表面时返回 `false`。
- 节点/Tree/Slot/Link 命令分别在 `INodeComponent` / `ITreeComponent` / `ISlotComponent` / `ILinkComponent`；所有组件都有 `CloseCommand`。

### 3.7 自动布局（分离投影）

```
WorkflowLayoutProblemBuilder.Build(tree, options)      ← 唯一读模型的一步（世界坐标快照）
  → WorkflowLayoutProblem { Nodes, Edges, Sources }    ← 阶段与 cost 不碰 Sources
  → WorkflowLayoutPipeline.Solve(problem, options, ctx)
      ├ IWorkflowLayoutPlanner.CreateStages(...)       ← 默认 [HierarchyAlignmentStage, TileSeparationStage]
      ├ WorkflowLayoutState { X/Y/Rank/Order/Route* }  ← 阶段共享的可写数组
      ├ 收尾把 pinned 节点的位置抄回快照
      └ DefaultWorkflowLayoutCost.Measure
  → WorkflowLayoutSolution { Placements, Cost, Diagnostics }
  → WorkflowLayoutApplier.Apply(problem, solution)     ← 调用线程；一个 IActionPair，一次 MarkDirty
  → WorkflowLayoutEx.Arrange(tree, options)             ← 经 tree.GetHelper() 的 IWorkflowLayoutHost
  → WorkflowLayoutEx.Arrange(node, options)             ← Parent → tree → helper.LayoutSolver（Demo / Agent 的节点入口）
```

- 阶段只读快照、写 `state` 数组；不读模型、视图或 `Problem.Sources`。快照跳过世界几何非有限的节点及其边，原始下标记在 `SkippedIndices`，`Sources` 与过滤后的节点逐位对齐。
- 默认两段：`HierarchyAlignmentStage` 按「最深父节点 + 1」定层并写规范位置（扇出组 / 扇入合流点 / 单子边）；`TileSeparationStage` 只做冲突投影（中心格分带 → 带内 `RangeMax` 线段树 → 垂向/水平扫描，按 `MaxSweeps` 重复，不夹取），跨带的正面积重叠由 tile 索引的全局修复兜底。
- 代价只读 solved 数组（交叉用 solved 中心线，不读已发布曲线）；`MeasureCost` 默认关闭，`CostMeasured=false` 时 0 表示「没有量」。
- applier 核对节点当前 anchor/layer/父树仍等于快照；不一致的跳过并计入 `SkippedCount`。没有移动时不 `Submit`。
- `StartNode` 把可动集限于沿 `Traversal`、`MaxDepth` 可达的节点，其余有限节点为 pinned 障碍；起点默认固定（`PinStartNode`）；`StartNode` 必须在树内且几何有限，否则 builder 抛 `ArgumentException`。
- `PositionTolerance`：`0` 为严格规范位置（对齐段总写计算位置，分离段只修硬违规）；大于 `0` 时组/节点在容差内且保持间距就不动；硬违规永远修，pinned 永不移动。
- Agent 面：`WorkflowAgentToolkit` 在 `WorkflowToolCategory.Layout` 下只注册 `ArrangeLayout()`，直接调用 `Tree.Arrange(new WorkflowLayoutOptions())`，使用树 helper 上注册的 solver。
- 命名空间是 `VeloxDev.WorkflowSystem` 而不是 `.Layout`（会遮蔽 MAUI 的 `Layout` 类型）；完整细节与坑见 [layout.md](layout.md)。

### 3.8 引擎信号（编译/运行时与组件的唯一通道）

契约在 `Interfaces/WorkflowSystem/Signals/`，按角色分 `Core/`、`Handlers/`、`Results/`、`Sources/`、`Observations/`、`Diagnostics/`：

- `IEngineSignalHandler.HandleEngineSignalAsync` 是组件端唯一入口。生成器为 `[WorkflowBuilder.Node]` 根节点生成 `public virtual`，派生节点生成 `public override`（先 `base` 再自己的 partial）；partial 是私有的可选实现。
- `IEngineSignalPort` 是管线唯一的信号缝：`SendAsync<TResult>(node, IEngineSignal<TResult>, context, ct)` 返回 `EngineSignalResponse<TResult>`，`SendObservationAsync` 定向投递观察；默认实现 `DefaultEngineSignalPort`。
- helper 不实现 `IEngineSignalHandler`：组件不是 handler 或返回 `NotHandled` 时，端口用 `NodeHelperSignalAdapter` 包住 `node.GetHelper()`，转到 `INodeFreeMode` 的自由模式入口（`NodeHelper<T>` 默认全部返回 `null`，观察为空操作）。`null` 还原成 `NotHandled`；`Receive` 例外，恒接 `ReceiveAsync` 并恒以 handled 返回。
- `IEngineSignalPublisher` 是组件→引擎的 source 通道；自驱动用 `NoOpEngineSignalPublisher`。
- `AsyncSignalResult<T>` 承载同步值 `Value` 或异步 `PendingTask`；公共契约只用 `Task`，`ValueTask` 只在现代 TFM 的 `From` 重载。
- 结果型信号：`ProvideRouterContext`、`CompileResolveRouteKey`、`CompileValidateEdge`、`Receive`、`RuntimeResolveRouteKey`、`RuntimeValidateEdge`、`ResolveRedirect`、`ProvideJoinPolicy`、`ProvideLoopPolicy`。
- 观察 kind 在 `PipelineObservationKind`。组件只收定向 kind（`NodeCompiled`、`Node*` 生命周期、`BranchStarted` / `BranchCompleted`、`Dag*`、`RedirectAccepted` 等），其余只进 `IPipelineObservationSink`；`PipelineObservationOptions` 控制高频数据/日志/状态的 opt-in。
- source 信号：`CompileDiagnostic`、`RuntimeReport`、`RedirectRequested`、`NodeStatusReport`、`NodeProgressReport`；由编译器/执行器的 publisher 处理，不回发其他组件。
- 编译入口：`ICompileEntryPoint` 空标记；`OpenEntryPoint` / `CloseEntryPoint` 改 open 表；默认 closed；`Parent` 变化保持状态。
- DI：`IEngineSignalPort` 默认注册在 `AddVeloxDev`；`IPipelineObservationSink` 可多注册（Graph scope），编译/运行都解析；graph-owned `IEnumerable` 由 graph scope 自己解析。

---

## 四、不变量

违反下面任何一条，通常**不报错**，只是静默行为错。

1. **一次变更只能入栈一次。** 每个改模型的动作必须恰好经过一个 `Submit`。`SetSelector` 内部自己提交了一个 undo pair（`SelectorEx/SlotEnumerator.cs` 的 `SetSelector` 里那次 `tree.GetHelper().Submit(...)`），再包一层 `Submit` 就是两层栈项、Ctrl+Z 语义崩坏。`SetEnumSlotCollection` 的文档也写明不要外包 `Submit`。
2. **`Move` / `SetAnchor` / `SetSize` 的直接调用不入栈**（`StandardEx/WorkflowNodeEx.cs` 的 `StandardSetAnchor` / `StandardSetSize` / `StandardMove`）；指针拖动由 `StandardEx/NodeMoveGesture.cs`（单节点：各适配器 `WorkflowNodeDragBehavior`）或共享 `NodeSelectionViewModel`（组拖动）在手势结束/取消/卸载时比较最终世界锚点并提交一个 `ActionPair`，零位移不提交。程序化调用仍需调用方自己 `Submit` 或订 `Moving/Moved`。
3. **`Anchor` / `Size` 的 getter 是折叠值**（见 §二）。修改走 setter，setter 存世界原值。
   对外的读数也必须是世界值：`ListNodes` / `GetNodeDetail` 等把节点几何报给宿主/模型的地方乘回 `Layout.Scale`（见 [`AI/architecture.md`](../AI/architecture.md) §七·七）。
4. **`WorkflowGuard.Fail` 在 Release 里是彻底的空操作**。它是 `[Conditional("DEBUG")]`（`WorkflowGuard.cs` 的 `Fail`），连同消息参数一起被编译掉：`StandardSetChannel` 在 slot 没挂到树上时 `return`（`StandardEx/WorkflowSlotEx.cs` 的 `StandardSetChannel` 开头 `if (component.Parent?.Parent is null)` 那一支）——Debug 抛异常，Release 静默不做事。它不是运行时防御。
5. **slot 的 `Anchor` 默认 NaN 表示未测量**（`Anchor` 类自身默认 `0`），连线在任一端点 NaN 时不得渲染（`WorkflowSlotUpdateGate.cs` 的 `IsLinkRenderReady`）。
6. **`EnableMap` 必须先于 `Virtualize`。** `VirtualizeCore` 找不到空间映射抛 `ArgumentNullException`（`WorkflowSpatialEx.cs` 的 `VirtualizeCore` 里那处 `throw new ArgumentNullException(...)`）；`EnableMap` 的返回码是 `-1`（cellSize ≤ 0）/ `0`（已启用）/ `1`（成功）（`WorkflowSpatialEx.cs` 的 `EnableMap<T>`），`Uninstall` 里用 `ClearMap()` 的返回值 `== 5` 做 `Debug.WriteLine` 兜底（`Templates/Helpers/TreeHelper.Generic.cs` 的 `Uninstall`）。`EnableMap` 的两次表登记同进同退（失败回滚 manager）；`ClearMap` 同时移除 `Insets` 与 `VirtualizeStates` 条目，重新启用不会继承旧 inset。未启用虚拟化的 Helper 在 `OnViewportChanged` / `Virtualize` 直接返回。
7. **`EnsureNegativeCover` 的调用时机是硬约束**：必须在写完新 `Scale` 之后、读 `ActualOffset`/`ActualSize` 之前（`GUI/Math/WorkflowSurfaceMath.cs` 的 `EnsureNegativeCover` 及其上方注释）。增长单调。
8. **`ClampScrollOffset` 在正/负边缘行为不对称**（`WorkflowSurfaceMath.cs` 的 `ClampScrollOffset`）：正边缘直接返回 `max`、只把 extent 拉长；负边缘在 `extendRatio > 0` 时抬高 `NegativeOffset` 并返回增长后的量，让调用方的前向滚动抵消这次平移。
9. **`SlotEnumerator` 的 slot 属性必须写成 `[VeloxProperty] public partial T X { get; set; }`。** 生成器按 `_camelCase` 合成后备字段并在 `InitializeWorkflowCore` 里引用它，手写一个别的名字的字段会让生成的初始化代码失效（`Src/Generators/VeloxDev.Core.Generator/Writers/WorkflowWriter.cs` 的 `GetNodeInitMembers` 合成后备字段、`GenerateInitializeWorkflowBody` 在 `InitializeWorkflowCore` 里引用；生成规则见 `skills/veloxdev-create-workflow/references/practices/model.md`）。
10. **`InitializeWorkflowCore` 注册 slot 时绕过 `CreateSlotCommand`**（那时 `node.Parent == null`）。手写这条路会踩到 `WorkflowNodeEx.StandardCreateSlot` 的幂等守卫（`if (component.Slots.Any(s => ReferenceEquals(s, slot))) return;`），迟到派发会被静默吞掉，也无法推进 undo 项。
11. **`Channel` 的自动清理只发生在 `One*` 通道上**。`ShouldCleanupConnections` 只看 `OneTarget`/`OneSource`/`OneBoth` 位（`StandardEx/WorkflowTreeEx.cs` 的 `ShouldCleanupConnections`），`Multiple*` 从不删任何东西；「顺带清理反方向」门控在 `HasFlag(OneBoth)`，`MultipleBoth` 不触发。
12. **两种 Slot 实现的默认 Channel 不一致**：生成器造的 slot 体默认 `MultipleBoth`（`Writers/WorkflowWriter.cs` 的 `GenerateSlotBody`），而 `SlotDefaultViewModel` 默认 `OneBoth`（`Templates/ViewModels/SlotDefaultViewModel.cs` 的 `channel` 字段）。
13. **自动布局只在 applier 里写模型，一次 `Apply` 只入栈一次。** 阶段只读快照、写 `WorkflowLayoutState`；`WorkflowLayoutApplier.Apply` 把全部移动包成一个 `IActionPair` 交给 `tree.GetHelper().Submit(...)`，结束后只 `MarkDirty()` 一次。pinned 节点既不写也不入栈；没有移动时不提交（不造空 undo 项）。模型在 Solve 之后被改过、或节点已离开树的，跳过不覆盖，计入 `WorkflowLayoutResult.SkippedCount`。详见 [layout.md](layout.md) §五。
14. **`VirtualLink` 是可写属性，可能为 null，端点也可能为空。** `StandardEx/WorkflowTreeEx.cs` 的 `StandardSendConnection`、`StandardSetPointer`、`StandardResetVirtualLink` 在解引用前验形（`VirtualLink` 与 `Sender`/`Receiver` 都非空）；反序列化出的树可以把它写成 null。适配器侧同样用 `VirtualLink is { IsVisible: true }` 防守。
15. **连线只能经 `SendConnection`/`ReceiveConnection` 落到树上。** 直接 `tree.Links.Add(link)` 只填 `Links`，`LinksMap`、两端 `Targets`/`Sources` 仍为空；`ILinkComponent.DeleteCommand` → `WorkflowLinkEx.StandardDelete` 在 `LinksMap` 里查不到这条线就静默返回，删除永远不生效，撤销栈里也没有它。示例场景的种子连线用 `tree.GetHelper().SendConnection(sender)` + `ReceiveConnection(receiver)`（`Examples/Workflow/Common/Lib/ViewModels/Workflow/WorkflowDemoSession.cs` 的 `Connect`）；`Examples/Workflow/WinForms Trimmed/Demo/Views/Workflow/SampleTree.cs` 在种子节点后调 `ClearHistory()`，把启动内容留成撤销基线。

---

## 五、分层与依赖方向

```
Interfaces/WorkflowSystem/    纯契约，零实现
        ↑
WorkflowSystem/                实现（Templates 默认实现、StandardEx 扩展方法、CompilerEx、GUI、Layout）
        ↑
VeloxDev.Extensions.Agent/Agent/ 消费方（AI 工具面），命名空间 VeloxDev.AI.Workflow
        ↑
Src/Adapters/VeloxDev.*/       七家 GUI 适配器
```

- **Core 不引用任何 UI 程序集**（`Src/Core/VeloxDev.Core/VeloxDev.Core.csproj`）。方向单向：适配器 → Core。
- **适配器之间不互相引用**，也没有共享适配器基类 —— 七家各写各的 `WorkflowSystem/AttachedBehaviors/`（文件清单见 `Src/Adapters/VeloxDev.*/WorkflowSystem/AttachedBehaviors/`）。
- **`VeloxDev.Extensions.Agent` 在 Release 走 NuGet 包、Debug 走 ProjectReference**（`VeloxDev.Extensions.Agent.csproj` 的 ItemGroup），`VeloxDev.Core` 自己同理。生成器（`Src/Generators/VeloxDev.Core.Generator/`）是 analyzer，**不随 ProjectReference 传递**，每个用生成器特性的项目都要各自重复那一对引用。
- **`StandardEx/` 是扩展方法而非接口成员**：`StandardXxx(this I<Kind>Component, ...)`。这意味着「默认行为」和「契约」是分开的 —— 接口干净，行为可以整体换掉。Helper 的虚方法（如 `NodeHelper<T>.ReceiveAsync`）再转调 `Component.StandardXxx`。改行为时先分清你要改的是**接口**（影响所有实现）、**StandardEx**（影响所有用 Standard 的实现）还是**Helper 虚方法**（影响继承该 Helper 的实现）。

---

## 六、入口表：我要改 X，先打开哪个文件

| 我想改 | 打开 |
|---|---|
| 节点收到数据时算什么 | `Templates/Helpers/NodeHelper.Generic.cs` 的 `ReceiveAsync`（`Interfaces/WorkflowSystem/Components/Helpers/INodeHelper.cs` 的 `ReceiveAsync` 是契约）。默认返回 `null` = 静默不往下传 |
| 一条边能不能连 | `Templates/Helpers/TreeHelper.Generic.cs` 的 `ValidateConnection`（`TreeHelper<T>.ValidateConnection`，默认 `true`）。协议见 §3.2 |
| 用户拖出的连线用什么类型 | `TreeHelper<T>.CreateLink`（`Templates/Helpers/TreeHelper.Generic.cs` 的 `CreateLink`，默认 `LinkDefaultViewModel`） |
| 拖拽中的预览连线用什么类型 | `TreeHelper<T>.CreateVirtualLink`（同文件，默认 `LinkDefaultViewModel` + 两个 `SlotDefaultViewModel`；容器树经 `ITreeScopeHandler.CreateVirtualLink`）；`TreeHelper.Install` 每次安装都重设 `tree.VirtualLink`，容器树在 graph root 变化时重建 |
| 连接的容量/自动清理规则 | `Interfaces/WorkflowSystem/Enums/SlotChannel.cs` 的 `SlotChannel` + `StandardEx/WorkflowTreeEx.cs` 的 `ShouldCleanupConnections` |
| slot 的状态位怎么算 | `StandardEx/WorkflowSlotEx.cs` 的 `StandardUpdateState`（由 `Targets.Count`/`Sources.Count` 推导） |
| 改通道时旧连接怎么清 | `StandardEx/WorkflowSlotEx.cs` 的 `StandardSetChannel`（按**新**通道缺少的方向位收集旧连接；无断线不入栈，有断线与通道变更合成一个 `ActionPair`） |
| 图怎么被编成计划 | `CompilerEx/Compile/CompilerViewModel.Plan.cs`（入口与发射）与 `CompilerViewModel.Reverse.cs`（逆向锥） |
| 运行期怎么走 | `WorkflowEngine.RunAsync`（或 `RuntimeEngine.RunAsync`）→ `IPlanExecutor`（`GeneralGraphExecutor`）→ `DefaultNodeDriver.DriveAsync`；`WorkflowEngine` 持有无状态 `RuntimeEngine`，宿主无需自己 new |
| 重定向 / 重试语义 | `CompilerEx/Runtime/Plan/GeneralGraphExecutor.cs` 的 `ApplyRedirectAsync`；入口信号 `Interfaces/WorkflowSystem/Signals/Results/ResolveRedirectSignal.cs` |
| 暂停 / 观察 / 重试 / 结构化错误 / 补偿 / 宿主重定向 / 检查点 | 六个可选能力加检查点都是 `RuntimeContext` 的具体类成员，引擎在 `DefaultNodeDriver.DriveAsync`、`GeneralGraphExecutor` 与 `RuntimeEngine` 的收尾里读；前五个见 [compiler-execution.md](compiler-execution.md) §十，宿主重定向见 §六，检查点见 §十一 |
| 外部副作用要 2PC / 崩溃后按决定恢复 | 节点里 `WorkflowTransaction.Enlist(resource)`；store 与 `TransactionOptions` 同时注册到 run scope 才创建协调器；已提交但未写检查点的产物由 `RecoverAsync` 补成 `Published=false` 记录。状态机见 [transactions.md](transactions.md) |
| 把一次运行或整张图存成可还原的文档 | `WorkflowSnapshotEx.CaptureEngine(graph, checkpoint)` / `CaptureFull(tree, graph, checkpoint)`，`Serialize` / `Deserialize` / `Restore(factory)`；`IComponentFactory` 按归档类型键激活，`DefaultComponentFactory` 由 `WorkflowApp.GraphServices` 注册。见 [compiler-execution.md](compiler-execution.md) §十四 |
| 节点体要不要真并行 | `WorkflowEngine.RunAsync(..., options: new WorkflowRunOptions { Threading = ExecutionThreading.ThreadPool })`；默认 Inline。见 [runtime-threading.md](runtime-threading.md) |
| 汇合点的输入怎么聚合 | `CompilerEx/Runtime/Model/RuntimeContext.cs` 的 `CollectGroupedInputs`；结构 `Interfaces/WorkflowSystem/Execution/NodeInput.cs` 的 `NodeInput` |
| 画布坐标换算 | `GUI/Math/WorkflowSurfaceMath.cs`（全模块的坐标数学） |
| 节点自动布局 / 分离投影 | `WorkflowSystem/Layout/TileSeparationStage.cs`、`WorkflowSystem/Layout/WorkflowLayoutPipeline.cs`；展开见 [layout.md](layout.md) |
| 布局阶段 / 策略 / 代价的注入面 | `Interfaces/WorkflowSystem/Layout/` 的 `IWorkflowLayoutStage.cs`、`IWorkflowLayoutPositionPolicy.cs`、`IWorkflowLayoutCost.cs`、`IWorkflowLayoutPlanner.cs`、`IWorkflowLayoutApplier.cs` |
| 缩放时画布怎么长 | `GUI/GeometryModels/CanvasLayout.cs` 的 `Update()` |
| 缩放后保存/加载丢东西 | `GUI/GeometryModels/Anchor.cs` 的 `OnSerializing` / `OnSerialized` / `OnDeserialized` 三个钩子（`Size.cs` 同构） |
| 什么进可见集 | `GUI/Virtualization/WorkflowSpatialEx.cs` 的 `VirtualizeCore`；暂存与补挂 `WorkflowSpatialManager.cs` 的 `InsertLink` / `RetryPendingLinks` |
| 可见集怎么变成视图 | 契约 `Interfaces/WorkflowSystem/ViewHosting/`；通用流程 `WorkflowSystem/ViewHosting/`（`ViewPoolCore` / `ViewSourcePipelineCore`）；六家适配器各自的 `WorkflowSystem/ViewHosting/`，入口为 `ViewPool`；Razor 例外见 [view-hosting.md](view-hosting.md) |
| 网格索引的数据结构 | `GUI/Virtualization/SpatialGridHashMap.cs`（注意 `OnItemPropertyChanged` 里 `_reindexing` 上方那段注释：重入时改 `Dictionary` 会毁内部状态） |
| 可见集变化后怎么让视图刷新 | `Templates/Helpers/TreeHelper.Generic.cs` 的 `BroadcastVisibleItemLayout()`（对每个可见节点重发 `Anchor`/`Size`） |
| 撤销/重做栈 | `StandardEx/WorkflowTreeEx.cs`（`StandardRedo`/`StandardSubmit`/`StandardUndo`/`StandardClearHistory`） |
| slot 数量可变的节点（选择器） | `SelectorEx/SlotEnumerator.cs`、`SelectorEx/ConditionalSlot.Generic.cs`、`SelectorEx/IConditionalSlot.cs`、`Interfaces/WorkflowSystem/Providers/IConditionalSlotProvider.cs`（泛型 + 非泛型，见下） |
| 网格装饰器 / 小地图的 Core 契约 | `Interfaces/WorkflowSystem/Surface/IWorkflowGridDecorator.cs`、`IWorkflowMinimapOverlay.cs`、`MinimapDrawContext.cs` |

---

## 六点五、选择器有两个「视野」：泛型一个，非泛型一个

`SlotEnumerator<TSlot>` 与 `ConditionalSlot<TSlot>` 是泛型；只拿到 `object` 的调用方（如 `WorkflowAgentToolkit`）通过非泛型接口打开它们，避免反射读 `Items`/`Slot`/`TrySelect` 的裁剪问题。两对接口并存，泛型类**显式实现**非泛型那个：

| 泛型 | 非泛型 | 擦掉的是什么 |
|---|---|---|
| `IConditionalSlotProvider<TSlot>` | `IConditionalSlotProvider`（`Interfaces/WorkflowSystem/Providers/IConditionalSlotProvider.cs`） | `TSlot`：留 `Parent` / `SelectorTypeName` / `SelectorType` / `Slots` / `TrySelect(object, out ISlotComponent?)` / `SetSelector(object?)` |
| `ConditionalSlot<TSlot>` | `IConditionalSlot`（`SelectorEx/IConditionalSlot.cs`） | `TSlot`：留 `Name` / `Value` / `Slot`（`ISlotComponent`） |

**三处必须显式实现**（不能改隐式）：`Slots`（属性类型不协变）、`IConditionalSlot.Slot`（提升出来的 `Slot` 是 `TSlot`，接口要 `ISlotComponent`）、`IConditionalSlotProvider.TrySelect`（`out` 参数类型不参与重载解析）。其余 `Parent` / `SelectorTypeName` / `SelectorType` / `CurrentValue` / `SetSelector` 类型一致，隐式实现即可。非泛型的 `Slots` 是投影不是副本：`Items` 直接赋给协变的 `IReadOnlyList<out T>`。

`WorkflowAgentToolkit` 的 `GetProperty("Items")` / `GetProperty("Slot")` / `GetMethod("TrySelect")` / `GetMethod("SetSelector")` 是一次转型；`GetEnumSlotByValue` 按标签匹配条目（`item.Value.ToString()`，忽略大小写）。

### `SetSelector` 的记住状态：枚举按类型名缓存，**provider 不缓存**

`_typeStates` 按**选择器类型名**存 `SelectorState`（槽位 + 布线），切回某类型时连同布线复原；这对枚举成立。对 `ISlotProvider` 按类型名缓存是错的：provider 是**值**，同类不同实例可以给出不同端口表；命中上一次快照会让 `newItems` 丢掉而 `SetSelector` 照常报成功。`SetSelector` 因此有 `isProviderSelector` 分支，provider 一律 `isFresh = true`。Agent 的 `SetEnumSlotCollection` 走的正是这条路，同一个节点第二次改端口会不起作用（另一半原因是没有 `[Archivable]` 的 provider，见 [AI 架构](../AI/architecture.md) §七·五）。锚点：`SlotEnumeratorTests.ReSettingAProviderSelector_RebuildsTheSlots`、`SetEnumSlotCollectionTests.ReshapingThePortsASecondTime_AppliesTheNewSet`。

### 重建时的连线复原要管**两边**

`SetSelector` 重建分支时把新分支接回旧分支的邻居：**输出**枚举的分支挂 `Targets`，**输入**枚举的分支挂 `Sources`；漏一边，重建一个输入端口集会把喂给它的连线连同旧槽一起丢掉而调用照常报成功。配对规则：类型变了按**序号**；类型没变按**名字**（同一 provider 的端口表被改，序号配对会把连线悄悄挪到另一个口）。名字在旧集合里找不到的就是新端口，不接任何线。锚点：`SlotEnumeratorTests.RebuildingAProvidersSlots_KeepsTheLinksThatFeedThem` / `RebuildingAProvidersSlots_PairsBranchesByName_NotByPosition`、`SetEnumSlotCollectionTests.GrowingThePythonNodesPorts_KeepsTheLinksThatFeedThem`。

## 七、`CompilerViewModel` 的两个已知硬约束

1. **Terminal 角色的锥必须无环。** 环上的祖先锥没有在目标处收束的有限前向分解，编译以 `UnsupportedCompileRole` 拒绝（`CompilerEx/Compile/CompilerViewModel.Plan.cs` 的 `diagnostics.Add`）。
2. **Terminal 锥里的路由只保留通向目标的边。** Router 分支的存在性由 `CompileValidateEdge` 信号过门（`CompilerViewModel.Reverse.cs` 的 `BuildAncestorConeAsync` 里的 `ValidateEdgeAsync`）：**被拒的边不算祖先依赖**。运行期若路由实际选了兄弟分支，目标不会被驱动，`TargetReached` 保持 `false`。

## 八、Surface 聚合

`IWorkflowSurface` 是 `IWorkflowSurfaceScroller` / `IWorkflowSurfaceNavigator` / `ISurfaceMetricsSource` / `ISurfaceViewportRestoreHost` 的继承组合；组合接口与 `WorkflowSurfaceComposition` 集中在 `Interfaces/WorkflowSystem/Surface/Composition/`。七家适配器构造该包装并注册到 `WorkflowInput.Surface`；角色接口仍 public，第三方适配器可自行实现。

## 九、Binding lifecycle

每个生成组件实现 `IWorkflowBindingHost`（`Hosting/Binding/IWorkflowBindingHost.cs`），持有自己的 `IGraphBinding`（具体类 `GraphBinding`，同一目录）。`SetGraphHost(host)` 递增 generation 并记下 phase（`Bound` / `Detached` / `Unbound`，`GraphBindingPhase`）；`IsCurrent(generation)` 让旧的异步绑定丢弃自己。组件在 `Parent` / `Sender` / `Receiver` 变化时经 `WorkflowBindingResolver.Resolve(this)` 重新解析宿主并调用 `SetGraphHost`。容器 Helper 订阅 `BindingResolved` 并在宿主出现/变化时重新解析 locator、behavior、Application fallback；Tree 的 VirtualLink 在自身 graph host 可用后绑定。显式 `<THelper>` / `SetHelper` 不进入该状态机。生成器把 `IWorkflowBindingHost` 实现与 `OnGraphBindingChanged` partial 写进组件（`Writers/WorkflowWriter.cs`）。
