# WorkflowSystem 架构

> 模块位置：`Src/Core/VeloxDev.Core/WorkflowSystem/`
> 对外接口：`Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/`（命名空间统一 `VeloxDev.WorkflowSystem`）
> 平台差异见同目录 `adapters/<平台>.md`；扩展做法见 `extension.md`；适配器的公共管线见 [pipelines.md](pipelines.md)。

## 文件布局

一个 `.cs` 只放一个顶层类型；泛型用 `Xxx.Generic.cs`，非泛型用 `Xxx.cs`。`WorkflowSystem/Hosting/` 按职责分 `Binding/`、`Scopes/`、`Handlers/{Delegates,Lifecycle,Tree,Node,Slot,Link,Input,Base}/`、`Behaviors/`；容器 Helper 在 `Templates/Helpers/Container/`；Helper 契约接口在 `Interfaces/WorkflowSystem/Components/Helpers/`；布局类型分 `Layout/Contracts/` 与 `Layout/Model/`。同一命名空间下的文件移动不需要改 `using`。

---

## 一、这个模块是什么、不是什么

**是什么**：节点图编辑器的「模型树 + 编译运行 + 画布几何/虚拟化」三层，**零 UI 依赖**（`Src/Core/VeloxDev.Core/VeloxDev.Core.csproj`）—— net461 的 `ValueTuple` 由 `System.ValueTuple` 包补，`HashCode` 由 `Compat/HashCode.cs` 提供，不引 `Microsoft.Bcl.HashCode`（另有生成器包与项目引用，见 §五）。

**自动布局也在本模块**：`WorkflowSystem/Layout/` 是可注入的布局管道，实现**层级对齐**（`HierarchyAlignmentStage`：扇出组、扇入合流点、单子边）与**坐标后的分离约束投影**（`TileSeparationStage`），没有断环/分层/排序/正交走线；宿主入口是节点扩展 `node.Arrange(options)`（从 Parent 找到树、再走该树 helper 上注册的 `IWorkflowLayoutSolver`），细节、扩展路径和坑见 [layout.md](layout.md)。

**不解决**：

| 你以为在这里 | 其实在哪 |
|---|---|
| 怎么画节点/连线 | 七家适配器 `Src/Adapters/VeloxDev.*/WorkflowSystem/AttachedBehaviors/`，Core 只给坐标数学 |
| 鼠标命中、拖拽、滚轮 | 适配器的七个角色行为（`WorkflowNodeDragBehavior` / `WorkflowSlotConnectionBehavior` / `WorkflowSurfaceBehavior` 等；Jalium 同样是附着行为，见 `adapters/jalium.md`） |
| 持久化格式 | **由生成代码定义**（`VeloxDev.Serialization`，通用面入口 `ViewModelSerializer`（`Src/Core/VeloxDev.Core/Serialization/ViewModelSerializer.cs`），见 [`Serialization/architecture.md`](../Serialization/architecture.md)）。本模块只保留**序列化钩子**，且用的仍是 **.NET 序列化特性**（`System.Runtime.Serialization`，不是自定义接口）：`Anchor` / `Size` 的 `[OnSerializing]` / `[OnSerialized]` / `[OnDeserialized]`（`GUI/GeometryModels/Anchor.cs` 的 `OnSerializing` / `OnSerialized` / `OnDeserialized`，`Size.cs` 同名三个），`SlotEnumerator` 的 `[OnDeserializing]` / `[OnDeserialized]`（`SelectorEx/SlotEnumerator.cs` 的同名两个方法），`PlanEdge` 的 `[OnDeserialized]`（`CompilerEx/Compile/Model/PlanEdge.cs` 的 `NormalizeRouteKey`）与 `GraphPlan` 的 `[OnDeserialized]`（同名文件，重建 `_engineGraph`）。全仓源码里没有 `IVeloxJsonSerializing` / `IVeloxJsonSerialized` / `IVeloxJsonDeserialized` 这类接口 |
| 撤销栈的存储 | 栈在 `StandardEx/WorkflowTreeEx.cs` 的 `TreeCache`（见 §3.1）；Core 只定义一对 Redo/Undo 委托 `ActionPair.cs` 的 `ActionPair` |
| 节点「算什么」 | 用户实现 `INodeHelper.ReceiveAsync`（`Interfaces/WorkflowSystem/Components/Helpers/INodeHelper.cs` 的 `ReceiveAsync`）。默认实现返回 `null`，**什么都不往下传**（`Templates/Helpers/NodeHelper.Generic.cs` 的 `ReceiveAsync`） |

**AI 工具面不在本模块内**：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/`（命名空间 `VeloxDev.AI.Workflow`）是本模块的**消费方**，不是组成部分；它引用 `VeloxDev.Core`（`Src/Extensions/VeloxDev.Extensions.Agent/VeloxDev.Extensions.Agent.csproj` 的 ProjectReference/PackageReference 对）。改 Core 的契约会连带打断它。

---

## 二、四组件 + Helper：状态归谁

四个组件接口都继承 `IWorkflowComponent`（`Interfaces/WorkflowSystem/Common/IWorkflowComponent.cs` 的 `IWorkflowComponent`），四个 Helper 接口都继承 `IWorkflowHelper`（`Interfaces/WorkflowSystem/Common/IWorkflowHelper.cs` 的 `IWorkflowHelper`，只有 `Closing/CloseAsync/Closed` 三个钩子）。组件类型是 `I{Tree,Node,Slot,Link}Component`，Helper 是 `I{Tree,Node,Slot,Link}Helper`，默认实现是 `{Tree,Node,Slot,Link}DefaultComponent`。生成器写出的组件/槽生命周期成员是 `EnsureComponentHelper` / `CreateSlotComponent` / `OnSlotComponentAdded` / `OnSlotComponentRemoved`；三个初始化成员是 `InitializeWorkflow` / `InitializeWorkflowCore` / `__veloxWorkflowCoreInitialized`。

**分界线是固定的：组件存状态，Helper 存行为与订阅。**

| 组件 | 组件拥有（可序列化的状态） | Helper 拥有（运行时状态） | 依据 |
|---|---|---|---|
| Tree | `Layout`、`Nodes`、`Links`、`LinksMap`、`VirtualLink` | 撤销/重做栈（`TreeCache`）、`VisibleItems`、`Viewport` | `Interfaces/WorkflowSystem/Components/ITreeComponent.cs` 的 `Layout` / `VirtualLink` / `Nodes` / `Links` / `LinksMap`；`StandardEx/WorkflowTreeEx.cs` 的 `_cache` 与 `TreeCache` |
| Node | `Parent`、`Anchor`、`Size`、`Slots` | `Input` relay、`Providers`（`_scaleTracker` 是组件上的运行期字段） | `Interfaces/WorkflowSystem/Components/INodeComponent.cs` 的 `Parent` / `Anchor` / `Size` / `Slots`；`Templates/ViewModels/NodeDefaultViewModel.cs` 的 `_scaleTracker`；`Templates/Helpers/NodeHelper.Generic.cs` 的 `Providers` |
| Slot | `Parent`、`Channel`、`State`、`Anchor`、`Targets`、`Sources` | 无独立运行时状态（`SlotHelper<T>` 只有事件） | `Interfaces/WorkflowSystem/Components/ISlotComponent.cs` 的 `Targets` / `Sources` / `Parent` / `Channel` / `State` / `Anchor`；`Templates/Helpers/SlotHelper.Generic.cs` 的 `SlotHelper<T>` |
| Link | `Sender`、`Receiver`、`IsVisible` | 无 | `Interfaces/WorkflowSystem/Components/ILinkComponent.cs` 的 `Sender` / `Receiver` / `IsVisible`；`Templates/Helpers/LinkHelper.Generic.cs` 的 `LinkHelper<T>` |

**Helper 是「按实例挂」的，不是全局单例**。`EnsureComponentHelper()` 里 `if (Helper is not <具体类型>) Helper = new <具体类型>()` 是生成器写的（`Src/Generators/VeloxDev.Core.Generator/Writers/WorkflowWriter.cs` 的 `GenerateWorkflowLifecycleBody`），所以**手写组件必须自己在构造函数里调 `InitializeWorkflow()`**，见 `Templates/ViewModels/NodeDefaultViewModel.cs` 的 `NodeDefaultViewModel()` 构造函数。

### 唯一写者（single writer）

下面这些状态各自由固定入口写入；绕过那些入口就是 bug：

| 状态 | 唯一写者 | 说明 |
|---|---|---|
| `CanvasLayout.ActualOffset` / `ActualSize` | `CanvasLayout.Update()`（`GUI/GeometryModels/CanvasLayout.cs` 的 `Update`） | 由 `OriginSize` / `PositiveOffset` / `NegativeOffset` / `Scale` 的 partial 变更钩子驱动（`OnOriginSizeChanged` / `OnPositiveOffsetChanged` / `OnNegativeOffsetChanged` / `OnScaleChanged`）。适配器只能写那四个，**不能直接写 Actual\*** |
| `TreeHelper.Viewport` | 适配器（`TreeHelper<T>.OnViewportChanged` 同步虚拟化，`Templates/Helpers/TreeHelper.Generic.cs` 的 `OnViewportChanged`） | 坐标系是**画布局部** |
| `CanvasLayout.ViewportOffset` | 适配器，两个方向各一处：滚动时写回、挂树时读出来恢复 | 坐标系是**世界**（与 `ActualOffset` 差一个平移，见 `WorkflowSurfaceMath.ViewportOffsetFromScroll` / `ViewportRestoreScroll`）。成对才有意义，见 [extension.md](extension.md) §3.9 第 10 条 |
| `TreeHelper.VisibleItems` | `WorkflowSpatialEx.VirtualizeCore`（`GUI/Virtualization/WorkflowSpatialEx.cs` 的 `VirtualizeCore`） | 任何地方直接改它都会让空间索引与可见集脱钩 |
| `slot.Anchor` | 适配器的 slot-layout 行为，经 `WorkflowLayoutBatch` 合并后测量写入（布局 pass 同帧 `Flush`，其余触发 `Schedule`）；MAUI / Razor 的 `WorkflowSlotConnectionBehavior` 在连线开始与拖动中另写起点 / 候选锚点 | 见 [scheduling.md](scheduling.md) 与 `GUI/Rendering/WorkflowSlotUpdateGate.cs` 的 `WorkflowSlotUpdateGate` 类声明上方的长注释 |
| `VirtualLink` | `StandardSendConnection` / `StandardResetVirtualLink`（`StandardEx/WorkflowTreeEx.cs` 的同名两个方法） | `VirtualLink.Sender/Receiver` 的 Anchor 被直接赋值，不走 setter |
| 连线挂上/摘下树（`LinksMap`、`Links`、两端 `Targets`/`Sources`、`IsVisible`、`UpdateState`） | `WorkflowLinkEx.RemoveLinkFromTree` / `RestoreLinkToTree`（`StandardEx/WorkflowLinkEx.cs`） | 新建连线、批量清理、节点删除、槽删除都只调这两个；调用方只负责批次与 undo 包装 |
| 连接拖拽状态（起点、候选、预览阶段） | `WorkflowInput.For(tree)`（`GUI/Events/WorkflowInput.cs`） | `WorkflowTreeEx.TreeCache` 只留 undo/redo 栈 |
| 一对口能否连接 | `WorkflowTreeEx.EvaluateConnection`（`StandardEx/WorkflowTreeEx.cs`） | 预览、显式查询、落手共用；落手传 `checkSender: false`（发送端能力在拖拽开始时已验） |
| `Anchor` / `Size` 的 `PropertyChanged` | 组件的 setter | `StandardSetAnchor` / `StandardSetLayer` / `StandardMove` / `StandardSetSize` 只赋值，不补发通知 |

### 一个反直觉点：`Anchor` / `Size` 的 getter 返回的是「折叠后的临时对象」

`NodeDefaultViewModel.Anchor` 的 getter 是 `anchor.Collapse(Parent?.Layout?.Scale)`（`Templates/ViewModels/NodeDefaultViewModel.cs` 的 `Anchor` getter），字段里存的是**世界坐标原值**。源码注释写得很明确：

> `Src/Core/VeloxDev.Core/WorkflowSystem/StandardEx/WorkflowNodeEx.cs`（`StandardSetAnchor` 上方）——「The Anchor/Size getters collapse toward the world origin by Layout.Scale (value / scale), so in-place mutation of the returned value would write to a discarded copy. All mutations must go through the property setters, which store the ORIGINAL world value.」

所以 `node.Anchor.Horizontal = 5;` 或者 `node.Anchor + someOffset` 里对 `node.Anchor` 的属性赋值**全部丢失**。`StandardMove` 也是按这个语义写的：`world' = (collapsed + offset) * scale`（`StandardEx/WorkflowNodeEx.cs` 的 `StandardMove`）。读世界值用 `node.GetWorldAnchor()` / `GetWorldSize()`（`WorkflowNodeEx`），它们是 `Anchor/Size.Expand(scale)` 的节点级入口；`Collapse` 与 `Expand` 是严格互逆的一对（null/1/0 缩放返回原实例）。

**写侧两个命令收的不是同一个帧**（`Anchor` 这个名字下同时存在两帧，读错只在 `Scale ≠ 1` 时显形）：

| 入口 | 收什么帧 | 依据 |
|---|---|---|
| `SetAnchorCommand` | **世界**帧，原样存 | `StandardEx/WorkflowNodeEx.cs` 的 `StandardSetAnchor` |
| `MoveCommand` | **视图**增量，内部乘 `Scale` | `StandardEx/WorkflowNodeEx.cs` 的 `StandardMove`（`Anchor.Expand`） |

⇒ 把节点的位置**报出去**（Agent 工具面、宿主、外层 API）要乘 `Scale` 回到世界帧（`WorkflowNodeEx.GetWorldAnchor` / `GetWorldSize`，即 `Anchor/Size.Expand`；`Collapse` 是它的逆）；渲染与空间索引则**留在折叠帧**，两者不要互相"修正"。`WorkflowSurfaceMath` 的 `ToCanvasLocal*` 是 `scroll − ActualOffset` 的画布局部帧（不是存储的世界值），`WorldAtViewportCenter` 才返回世界帧。非 1 缩放的读/写往返由 `VeloxDev.Extensions.Test` 的 `NodeGeometryToolTests` 的 `MoveNode_LandsWhereADragWould_AtANonUnitScale` / `QueryTools_ReportTheWorldPosition_ThePlacementToolsTake` / `SetNodePosition_ReadsBackThroughGetNodeDetail_AtANonUnitScale` 这几条钉住 —— `AnchorSizeCollapseTests` 钉 `Collapse`/`Expand` 这两个纯变换与节点扩展，不覆盖命令与序列化。

---

## 三、五条管线

### 3.1 模型树 / 结构变更（含撤销）

```
调用方 → 组件命令（IVeloxCommand）→ 生成的命令体 → Helper.Xxx(...) → StandardEx.StandardXxx(...)
                                                                        ↓
                                                          TreeHelper.Submit(ActionPair)   ← 唯一入栈口
```

- 命令是生成器按约定成员名生成的（`NodeDefaultViewModel.cs` 里手写的 `Move` … `Close` 命令成员是手写版，生成版见 `Writers/WorkflowWriter.cs`）。命令体的形状是 `if (parameter is not X) return; Helper.Y(...)`。
- `IActionPair` 只是 `(Action Redo, Action Undo)`（`ActionPair.cs` 的 `ActionPair`）。
- 栈在 `TreeCache` 里（`ConditionalWeakTable<ITreeComponent, TreeCache>`，`StandardEx/WorkflowTreeEx.cs` 的 `_cache` 与 `TreeCache`），**按 Tree 实例隔离**。

### 3.2 连接建立（两阶段协议）

```
SendConnection(senderSlot) → 校验 sender 方向 → 按 sender 的 channel 清理旧连接
                           → 设 VirtualLink 双端 Anchor → ConnectionSender = slot，State = PreviewSender
ReceiveConnection(receiverSlot) → 校验 receiver 方向 → RaiseConnecting（宿主可逐次否决）→ EvaluateConnection（含 ValidateConnection）
                                → 拒同节点 → 清同向冲突 → 按 receiver channel 清旧 → StandardCreateNewConnection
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
- **`StandardRefreshConnectionPreview()` 是异步校验收尾口**：宿主在 `PreviewValidating` 里先 `Reject("checking")`，异步结果回来后调它重跑当前候选。`StandardSetPreviewReceiver` 在候选未变时不会重跑 `ValidateConnection`，所以频繁拖动不会每帧调用户的规则。
- **`StandardUpdateState` 必须保留 `PreviewSender | PreviewReceiver` 两位**：它按 Targets/Sources 重算 `State`，不保留就会把刚设上的预览位当场抹掉。
- **预览不是裁决**：`PreviewState.ValidTarget` 只表示框架规则会接受（且宿主预览检查没拒）；`ITreeEvents.Connecting` 与 `ValidateConnection` 仍是松手时的唯一否决点，拖动期间不抬 `Connecting`。
- **七家都走几何命中而不是路由 `PointerEntered/Exited`**：WPF / Avalonia / Jalium 在 `VirtualLink.IsVisible` 时整段不转发指针移动，WinUI / WinForms / MAUI / Razor 的目标解析口径不一。`SlotHitTestEx` 用与 `SetPointerCommand` 同一个世界坐标帧，七家因此同一套。
- **橡皮筋在节点卡之下**：连线层 z-index 为负，拖回本节点时红/绿线会被卡片遮住中段，只露出卡外的一截。

### 3.3 编译 → 运行

**门面只负责收集入口**：`WorkflowEngine.CompileAsync(WorkflowCompileRequest)` 用 `Tree` / `Nodes` / `Node` 三选一选择来源；tree 读 `CompileEntryPointRegistry.SnapshotAsync(tree)` 的 open 表，nodes 批次检查显式批次的 open 状态，单节点直接采用请求里的 `Role`。每个入口解析一次 `IPlanCompiler`（compile scope，缺失时 `IPlanCompilerFactory`，再缺失内置 `CompilerViewModel`）。`InitializeWorkflow` 只登记；`ICompileEntryPoint` 是空标记，默认 closed，`OpenEntryPoint` / `CloseEntryPoint` 显式改状态；`Parent` 变化只把表项迁到新树，**不改变 open 状态**，也不求值用户代码。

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
  ↓ 产出
CompiledGraph { Plan: GraphPlan, Mode, Capabilities, CompileBindings }
  GraphPlan { Mode, Capabilities, Nodes, NodePlans, Edges, Loops }   CompilerEx/Compile/Model/GraphPlan.cs
  ↓ 每个节点把 NodeCompileInfo { Order, InputNodes } 记进图自带的绑定表
    graph.TryGetCompileInfo(node)                          CompiledGraph.cs 的 CompileBindings / TryGetCompileInfo
    （节点另收 `NodeCompiled` 观察，携带 CompileContext 副本；引擎不回读）
  ↓
WorkflowEngine.RunAsync(graph, IRuntimeContext, ct)        CompilerEx/Facade/WorkflowEngine.cs 的 RunAsync；内部转发 RuntimeEngine
  → ((RuntimeContext)context).PlanExecutor ?? new GeneralGraphExecutor()
  → IPlanExecutor.ExecuteAsync(plan, context, ct, resumeFrom)   Runtime/Plan/GeneralGraphExecutor.cs
    → DefaultNodeDriver.DriveAsync(node) → IEngineSignalPort.SendAsync(node, ReceiveSignal)
      → 组件 handler，或 NodeHelperSignalAdapter → node.GetHelper().ReceiveAsync(context, ct)
```

**计划是唯一编译产物**：没有段树，也没有“PNFJ 快路径 / 通用路径”两条运行时。`Pnfj`、`SeriesParallel`、`Dag`、`Cyclic` 都发一份 `GraphPlan`；`CompiledGraph.Plan` 是它，`Mode` / `Capabilities` 只是镜像。`GeneralGraphExecutor` 对“单入单出的无环链”有一条内部快路径：按 `Order` 逐节点驱动；遇到重定向复位或前驱产物缺失就交回完整调度器，行为不变。

**扇出是并发的**：一轮就绪批次里，各分支以异步交错执行，每分支一个 `BranchRuntimeContext` 门面；`MaxParallelBranches` 限制一批。默认 `ExecutionThreading.Inline` 不离开宿主的 `SynchronizationContext`；显式选择 `ExecutionThreading.ThreadPool` 时，只有节点体经 `ThreadPoolScheduler` 跑在线程池上，其余接缝回到捕获的宿主上下文，见 [runtime-threading.md](runtime-threading.md)。**并发的取舍、确定性政策、以及「为什么不能用 `AsyncLocal`」——见 [compiler-execution.md](compiler-execution.md)。**

**运行期还有两条 opt-in 契约**：节点可把外部副作用登记进 2PC（`WorkflowTransaction.Enlist` + `IEnlistableResource`；`Committing` 是持久决定点，恢复补投已提交但未写检查点的产物，见 [transactions.md](transactions.md)）；宿主可用 `WorkflowSnapshotEx` 拍下计划/检查点（Engine scope）或整棵树（Full scope），还原只经归档类型键创建组件，不写 `EngineGraph` 也不写 helper 状态，见 [compiler-execution.md](compiler-execution.md) §十五。

**执行引擎只依赖接口**：`RuntimeEngine` 与 `GeneralGraphExecutor` 从 context 读取 `IRuntimeServices`（gate / observer / retry / error sink / compensation / checkpoint / fan-out / host redirect / logs / timeouts / join & loop 策略）与 `IRuntimeState`（绑定表、当前节点、完成列表、checkpoint 快照、序列与幂等键写侧）。节点面是 `IRuntimeContext` 的组合面：`ITaskContext`（`Input`/`Attempt`/`CurrentOrder`/`Status`）+ `IRunIdentity` + `IRunProgress` + `IRunLog` + `IDataflowContext` + `ISharedVariables` + `IRedirectState`。`RuntimeContext` 与 `BranchRuntimeContext` 实现并转发；自定义 context 只需实现节点实际读取的组合面。宿主服务通过 `IGraphServiceHost` / `IRunServiceHost` / `ICompileServiceHost` 接入；`ContainerTreeHelper` 是 graph scope 的宿主与转发入口，执行面按 run → compile → graph → application 解析，事件面固定 graph scope。`BranchRuntimeContext` 也实现 `IRunServiceHost`。

编译身份只有两个：`Order`（计划的全局驱动序，0 起）与 `InputNodes`（汇合点的上游来源）；定义在 `CompilerEx/Compile/Contracts/ICompileContext.cs`。计划外的节点没有绑定，不存在 `-1` 停止标记。

**Router 的静态/动态由编译期答案决定**：`OnCompileResolveRouteKey` 返回非空 → 该 key 写进 `PlanEdge.RouteKey`，只激活匹配的边；返回 `null` → 所有分支保留为条件边，执行器运行期从会话载荷重解析（`RuntimeResolveRouteKey`）。`WorkflowCompileOptions.RouteKeyResolver` 可覆盖这次查询。`RouterCompileMode` 枚举（`CompilerEx/Compile/Contracts/RouterCompileMode.cs`）**只是给用户代码/Agent 面用的标签，编译器从不读它**。

**Redirect 是运行期契约，不是环**：无环计划接受一个支配失败节点的目标，重置被支配的后缀；循环计划接受失败节点最内层区域或其祖先区域，映射到该区域 header 并从第 0 轮重开；兄弟、后代、跨循环边界的目标以 `RedirectUnsupported` 拒绝。上限 `MaxRedirects = 50`；每次接受都递增 `context.Attempt`（pass epoch），产物按 `Attempt` 戳过滤。节点通过生成的 `OnResolveRedirect` partial 或手写 handler 回答；`Warn` 是一行日志（运行继续、值照传），`Error` 与未捕获异常进入失败/重定向路径（见 [compiler-execution.md](compiler-execution.md)）.

**UI 可见的写入必须回宿主上下文**：命令体在 `CommandPipeline` 的线程池线程继续执行（锁后 `ConfigureAwait(false)`），而 `HasCompiledGraphs` / `RuntimeContext` / `IsActive` / `BeginWorkflowRun` 都被 WinUI 绑定；WinUI 不替后台 `PropertyChanged` 编组，WPF 容忍。demo 的 `ControllerViewModel` 在构造时记下 `SynchronizationContext`，把这些写入包回创建线程；headless 无上下文时原地执行。执行期间节点自己的 `LastStatus` 等属性若在引擎线程写，平台绑定同样可能不刷新。

**汇合聚合**：`NodePlan.InputNodes.Count > 1` 时，`DefaultNodeDriver.DriveAsync` 把 `NodeInput.Many(arrivals, declaredCount: inputs.Count)` 写进 `context.Input`（`Runtime/Model/DefaultNodeDriver.cs`）；每个 `InputArrival` 由 `RuntimeContext.CollectGroupedInputs` 的结果构造，`Source` = 来源 Node 的**引用身份**（比较器是 `WorkflowReferenceEqualityComparer<INodeComponent>`，`GUI/Virtualization/WorkflowSpatialEx.cs` 末尾的 `WorkflowReferenceEqualityComparer<T>`）。单输入/链式是 `NodeInput.Single`，声明多输入时即使只有一个到达也不折叠成单输入形状；`InputNodes` 为 `null` 时无汇合。

**输入只读，写入是引擎接缝**：`ITaskContext.Input` 只有 getter；引擎与执行器经 `IInputSettable`（`Interfaces/WorkflowSystem/Execution/IInputSettable.cs`）写入，自定义 `IRuntimeContext` 要实现它才会被驱动。会话载荷走可选契约 `IRuntimePayloadHost`（`Seed` / `Result`）：引擎从它读入口值、每次驱动后写回；`RuntimeContext` 与 `BranchRuntimeContext` 都实现它，自定义会话不实现就得不到载荷（不会隐式转型具体类）。

**统一入口与选项**：`WorkflowCompileRequest` 带 `CompileRole` 与 `WorkflowCompileOptions`；请求模式只有 `Options.RequestedMode` 一个载体，route/configure 也在选项上。`Role` 只对单 `Node` 请求有效；`Tree` / `Nodes` 设非 `Root` 以 `ArgumentException` 拒绝。`WorkflowCompileOptions.MaxLoopIterations` 默认 `8`，供未声明自己上限的循环区域使用（`LoopPolicyOptions.MaxIterations = 0` 即用它）；`AllowUnboundedCycles` 控制无界环是报错还是放行；`MaxAnalyzedNodes` 限制 SP 归约规模；`JoinPolicyResolver` / `LoopPolicyResolver` 覆盖编译期推断。`CompiledGraph.Mode` / `Capabilities` 记录被接受的图类，`TryGetNodePlan(node)` 读节点级计划。

| 模式 | 编译器 | 执行器 | 关键产物 |
|---|---|---|---|
| 任意模式（`Pnfj` / `SeriesParallel` / `Dag` / `Cyclic`） | `IPlanCompiler`（`CompilerViewModel` 显式实现）+ `IGraphAnalyzer` + `GraphPlanEmitter` | `IPlanExecutor` / `GeneralGraphExecutor` | `GraphPlan`（规范拓扑序节点、`PlanEdge`、`NodePlan`、`LoopRegion`） |

- 形状检测在 `IGraphAnalyzer`（默认 `GraphAnalyzer`：SCC → PNFJ → SP → DAG）；SP 是二端子归约（`SeriesParallelReducer.Reduce`：虚拟源/汇、并联折叠、1/1 内部节点串联收缩），归约树经 `GraphAnalysis.SeriesParallelReduction` 暴露，PNFJ 图也带树。请求 `Pnfj` 的非 PNFJ 图带具体越界边报错，不静默丢边。编译身份写进 `CompiledGraph.CompileBindings`（`Order` + `InputNodes`）。
- 调度、per-edge 缓冲、join/激活、嵌套循环区域、token 上限、redirect 与检查点 v3 的语义见 [compiler-execution.md](compiler-execution.md) §十四。循环计划的重定向只在目标区域是失败节点最内层区域或其祖先时接受；恢复按 `(NodeKey, RegionPath, Iteration, PassEpoch)` 跳过已完成的驱动。DI 只复用现有 Application/Graph/Compile/Runtime 四个 scope，不新增 `WorkflowScopeKind`。
- **引擎图是计划的派生只读拓扑**：`GraphPlan` 实现 `IEngineGraphPlan`，编译后由 `GraphPlanEmitter` 挂上，`OnDeserialized` 重建，非 `GraphPlan` 的外部计划由 `EngineGraphCompiler.Build` 首次使用时构建。节点 id = `Nodes` 下标，`EngineNode.Order` 取 `NodePlan.Order`，边/区域 id 沿用 `PlanEdge.Id` / `LoopRegion.Id`，槽 id 先按边首次出现再按节点槽分配；每个集合是 `ReadOnlyCollection<T>` 包私有数组，公开面不含组件或 `ObservableCollection`。它不归档、不进检查点（`GraphPlan` 的私有 `_engineGraph` 不是 `[VeloxProperty]`），检查点仍只写字符串键。`GeneralGraphExecutor` 从它调度：`EngineComponentTable` 建一次组件/键/适配视图数组，运行期状态（激活、边缓冲、区域、entry、redirect、补偿）全部按引擎 id 索引，组件只在驱动与信号处按 id 查表。
- **C# 15 索引器糖（`LangVersion=15.0`）**：全部集中在 `WorkflowSystem/StandardEx/Indexers/`，扩展类命名空间统一为 `VeloxDev.WorkflowSystem.StandardEx`。`NodeInput[INodeComponent]` / `NodeInput[int]`、`GraphPlan[INodeComponent]` / `GraphPlan[string]`、`CompiledGraph[INodeComponent]`、`EngineGraph[EngineNodeId|EngineEdgeId|EngineSlotId|EngineLoopRegionId]`、`ISharedVariables[string]`（get/set）与 `ITreeComponent[Viewport]` 都只是同一批 `TryGet*` / `*Of` / `QueryNodes` 的取值投影；`TryGet*` 仍是无异常的唯一契约，索引器在缺失或歧义时抛 `KeyNotFoundException`（EngineGraph 索引器沿用原方法的 `ArgumentOutOfRangeException`，树索引器沿用 `QueryNodes` 的 `ArgumentNullException`）。`EngineGraph` 不提供 `this[int]` —— 节点/边/槽/区域 id 各成一个空间，必须用对应包装类型。`ITreeComponent[Viewport]` 物化为只读集合；空 viewport 返回空，空间索引未启用时原样抛 `QueryNodes` 的异常。

### 3.4 渲染（几何）

```
适配器的 slot-layout 行为 → WorkflowLayoutBatch 合并/指纹 → 测量 → 写 slot.Anchor（世界坐标）
节点视图读 node.Anchor / node.Size  ← getter 按 Layout.Scale 折叠（除以 Scale）
连线视图读两端 slot.Anchor → 首行调 link.IsRenderReady()  ← NaN 就 return
```

- **`WorkflowSurfaceMath` 是全模块的坐标数学**（`GUI/Math/WorkflowSurfaceMath.cs` 的 `WorkflowSurfaceMath`）。
- **连线的形状归 Core 算，视图不重复推导**：`LinkCurve.LinkCurvePoints(link, 起点, 终点, pullMinimum)` 给出要画的四个控制点，`LinkCurve.BuildLinkCubic(...)` 把同一条采样成命中用的 `LinkCurve` —— 两个函数同源，所以「画出来的」与「能点中的」不可能不一致（`GUI/Interaction/LinkCurve.cs` 的 `LinkCurvePoints` / `BuildLinkCubic`）。控制点沿**每个口自己那条边**的外法线拉，不是写死水平（`LinkPortCurveTests.cs` 的 `LinkCurvePoints_NeverFoldsIntoItsOwnNode` 钉的就是这条）。**任一端没有节点就整条退回房规**（起点 +x、终点 −x）—— 拖拽预览的两端都是占位插槽、没有边可读，而两端都不拉会把橡皮筋拉成直线。
- **方向只看两个端点各自相对于父节点的实际位置**（`PortOutward(x, y, node)`，即 `LinkCurve.PortOutward(double, double, INodeComponent?)`）：不读 `slot.Anchor`，也不看谁是发送端、端口画在哪条边 —— 调用方传进来的坐标就是判据。**前提是那两个坐标与 `node.Anchor` / `node.Size` 同系**：坐标是**别的**系时，调用方必须先把它们搬过去再调。七家的端点坐标都与 `slot.Anchor` 同系（Jalium 也由 `WorkflowSlotLayoutBehavior` 实测写回 `slot.Anchor`），不用改公式。
- **NaN = 未测量**这个约定是渲染就绪门的全部内容。注意**只有 slot 的 anchor 默认 NaN**：`Anchor` 类本身的构造默认是 `0d`（`GUI/GeometryModels/Anchor.cs` 的 `Anchor(double left = 0d, double top = 0d, int layer = 0)`），是 slot 的字段给了 NaN —— 生成器版 `Writers/WorkflowWriter.cs` 的 `GenerateSlotBody`（注释：「Slot anchor defaults to NaN (no value): links don't render until both anchors are measured by the GUI」），默认实现版 `Templates/ViewModels/SlotDefaultViewModel.cs` 的 `anchor` 字段。node 的 anchor 默认 `0` 或 `[DefaultAnchor]`（`Writers/WorkflowWriter.cs` 的 `GenerateNodeAnchorInitializer`），`VirtualLink` 双端在重置时**故意**回到 NaN 而不是原点（`StandardEx/WorkflowTreeEx.cs` 的 `StandardResetVirtualLink`）。检查在 `GUI/Rendering/WorkflowSlotUpdateGate.cs` 的 `IsLinkRenderReady`，包装在 `GUI/Rendering/WorkflowLinkRenderEx.cs` 的 `IsRenderReady`（额外看 `IsVisible`）。**不需要任何事件订阅或时间戳** —— 测量写入真实坐标后绑定自动刷新。未挂到节点的 slot（`Parent is null`，如拖拽预览）直接算就绪（`WorkflowSlotUpdateGate.cs` 的 `EndpointReady`）。
- **同一套 NaN 约定还贯穿空间索引**：bounds 为空/NaN 的条目会被登记用于变更跟踪但**不进网格**（`GUI/Virtualization/SpatialGridHashMap.cs` 的 `Insert` 里 `if (!b.IsEmpty) IndexItem(...) else _unindexed.Add(item)`），端点未定位时连线对返回 `Empty` bounds（`GUI/Virtualization/NodePairBoundsProvider.cs` 的 `CalculateBounds` 里 `if (bA.IsEmpty || bB.IsEmpty) return Viewport.Empty;`），所以未测量的节点不会以 NaN 坐标进索引。
- 坐标系约定：`SlotAnchorFromVisualCenter` = `视觉中心 − ActualOffset`（即画布局部），`SlotAnchorFromNode` = 节点锚点 + 局部偏移，`SlotAnchorFromCanvasLocal` 用于已经是画布局部坐标的情形。三个都在 `GUI/Math/WorkflowSurfaceMath.cs` 的 `SlotAnchorFromVisualCenter` / `SlotAnchorFromNode` / `SlotAnchorFromCanvasLocal`。
- 渲染变换是 `ScaleCollapse` = `(1/scaleX, 1/scaleY, -anchorX, -anchorY)`（`WorkflowSurfaceMath.cs` 的 `ScaleCollapse`）。`CanvasLayout.Update()` 在 `Scale < 1` 时把 `ActualSize` 放大 `1/Scale`（`CanvasLayout.cs` 的 `Update`），否则折叠后的内容会越出画布。
- **流光的每帧成本按平台不同**：WPF / Avalonia / WinUI / WinForms 每棵树一个 `WorkflowFlowClock`（`Examples/Workflow/Common/Lib`），所有 LinkView 共订同一个 30fps 周期（WinForms 的驱动由 demo 的 `LinkView` 静态构造函数注册）。Jalium 是表面级 30fps，MAUI 的 overlay 30fps，Blazor 的逐帧在 `wwwroot/flow.js` 的共享 `requestAnimationFrame`（30fps、IntersectionObserver 关掉屏外链接）。各家的缓存与绘制做法见 `adapters/<平台>.md` 与 demo 源码。

### 3.5 虚拟化

```
TreeHelper.Install → tree.EnableMap(CellSize, VisibleItems)       Templates/Helpers/TreeHelper.Generic.cs 的 Install
                   → WorkflowSpatialManager 建立空间网格            GUI/Virtualization/WorkflowSpatialManager.cs 的构造函数
TreeHelper.Viewport 写入 → Virtualize(Viewport)，调用线程同步执行   GUI/Virtualization/WorkflowSpatialEx.cs 的 Virtualize
TreeHelper.MarkDirty() → 10fps Tickable tick（tick 线程只判脏）     Templates/Helpers/TreeHelper.Generic.cs 的 MarkDirty / Update
                   → 送宿主上下文 → Virtualize(Viewport) → VisibleItems 更新
                   → BroadcastVisibleItemLayout()（对每个可见节点重发 Anchor/Size）
```

- **标脏来自命令行，不是直接写属性**：`NodeHelper<T>` 的 `SetAnchor` / `SetSize` / `Move` 改完模型就调 `Component?.Parent?.GetHelper().MarkDirty()`（生成的 `MoveCommand` / `SetAnchorCommand` / `SetSizeCommand` 走的正是这三个）；直接写 `node.Anchor` 不标脏。拖动/缩放的每个命令都让可见集在下一个 10fps tick 重建一趟。
- **跨线程 `Virtualize` 保留最新值**：同一线程的嵌套调用仍直接返回（外层趟赢）；别的线程的调用只把 viewport 写进 `VirtualizeState.Pending`，持有者跑完当前趟后再补一趟，`ClearMap` 移除该状态。判别测试 `SpatialVirtualizationVisibleSetTests.AConcurrentNewerViewport_IsNotDropped`。
- **tick 线程不碰可见集**：装了虚拟化的 helper 在 `Install` 时记下 `SynchronizationContext.Current`（安装线程就是宿主 UI 线程），脏了就把 `Virtualize + BroadcastVisibleItemLayout` 整趟 post 回该上下文，并用 `uiPassQueued` 合并 —— UI 忙时只留一趟。**上下文跟着安装走**：每次 `Install` 都重新取并递增 `installVersion`，投递时把版本带走；`Uninstall` 清掉自动捕获的值、递增 `installVersion` 并重置 `uiPassQueued`。换一个 UI 线程重装会改绑到新线程；上一次安装遗留的排队不会锁死新安装；旧 UI 线程里迟到的回投因版本不符被丢掉。没有上下文的宿主（服务端、控制台、无头测试）在 tick 线程内联执行；Debug 构建下只提示一次（`WarnMissingHostContextOnce`），行为不变。宿主在非 UI 线程装 helper 时用 `new TreeHelper<T>(cellSize).SetSynchronizationContext(ctx)` 显式给（`Templates/Helpers/TreeHelper.Generic.cs` 的 `SetSynchronizationContext`）；不给则这一趟落在 tick 线程；显式值（含显式 null）跨安装保留。**依据**：`VisibleItems` 绑在 UI 上，tick 线程直接改会与 Core 的 `ViewPool` 同步 Remove 分支并发，实测症状是连线随机消失。回归测试 `TreeHelperTickTests.TheDirtyPassTouchesTheVisibleSetOnTheThreadThatInstalledTheHelper`（把 helper 显式设成 null 上下文即红）。

- **只有 `TreeHelper(double cellSize)` 这个构造开虚拟化**，无参构造把 `useVirtualization = false`（`Templates/Helpers/TreeHelper.Generic.cs` 的 `TreeHelper()` 与 `TreeHelper(double cellSize)` 两个构造函数）。「图每次都全渲染」十有八九是用了无参构造。
- 索引有两张：节点网格 `_nodeMap` 与节点对（连线）网格 `_nodePairMap`（`WorkflowSpatialManager.cs` 的同名两个字段）。连线在两端都还没被索引时进 `_pendingLinks` 暂存，节点插入后 `RetryPendingLinks()` 补挂（`_pendingLinks` / `RetryPendingLinks`）。
- 虚拟化每趟走 `CollectAgentBounds` / `CollectNodeProviders` / `TryGetLink`（`WorkflowSpatialManager`），结果填进 `WorkflowSpatialManager.Scratch`（`VirtualizationScratch`）的复用缓冲；`QueryNodes` 仍供 Agent 面的视口查询使用。扩张仍是 `expansionDepth: 1`，把「刚好在视口外但连线要穿过视口」的端点也捞出来。
- **可见集顺序与缓冲复用无关**：`VirtualizationScratch` 的 `VisibleNodes` / `DesiredSet` 用引用比较器，`Clear` 后按同样插入序重填，`HashSet` 枚举序即插入序。`Src/Test/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/SpatialVirtualizationVisibleSetTests.cs` 钉住同一视口往返后的内容与顺序，以及 inset 只放大查询矩形。
- `SpatialGridHashMap.CollectInto` 是 `Query` 的非迭代器同序遍历；两者共用 `_queryScratch`，同一次调用内不要交叉再发起查询。
- **查询之前索引必须补齐。** `SpatialGridHashMap.Query` 先跑一次 `EnsureIndexed()`：① 把重入守卫延后的那次 `ResyncGrid` 补上（延后的重算没有自触发循环，要等下一次 bounds 变化才轮到它）；② 给**边界为空**的条目（视图还没测量 ⇒ 登记了但**不在任何格子里**）再读一次 `Bounds`，变成真的就补进网格。不补的后果是**永久性**的：那类条目任何查询都碰不到 ⇒ **视口怎么移都救不回来**（用户实测：Agent 对话进行中节点/连线概率消失，重入 Viewport 无效）。判别测试 `SpatialIndexFreshnessTests.AnItemMeasuredSilently_IsFoundByTheNextQuery`（把 `EnsureIndexed()` 注释掉即红）。同族的 `WorkflowSpatialManager.CollectAgentBounds`（每趟虚拟化的入口）也在查询前补一次 `RetryPendingLinks()` —— 若那条暂存只由 `NodeAdded` 触发，此后没有新节点就永远挂着。
- 重入守卫、bounds 空/脏态、resync：`GUI/Virtualization/SpatialGridHashMap.cs` 的 `_unindexed` / `_boundsDirty` / `OnItemPropertyChanged` / `EnsureIndexed` / `ResyncGrid`，以及 `WorkflowSpatialEx.cs` 的 `Virtualizing` / `Insets` 两张 `ConditionalWeakTable`/字典重入表。
- 视口修正 `RulerBand` → `SetVirtualizeInset`（`WorkflowSpatialEx.cs` 的 `SetVirtualizeInset`）：只影响 `Virtualize` 内部的查询膨胀，**不动权威的 `Viewport`**。
- **视图系统**：契约在 `Interfaces/WorkflowSystem/ViewHosting/`（工厂 / 容器 / 摆位 / 调度 / 诊断 + 池策略 / 层级策略 / 连线层 / 测量），通用流程在 `WorkflowSystem/ViewHosting/`（`ViewHostCore` / `ViewPoolCore` / `ViewSourcePipelineCore`）；WPF / Avalonia / WinUI / MAUI / Jalium / WinForms 各自在 `WorkflowSystem/ViewHosting/` 逐层实现，由适配器的 `ViewSourcePipeline` 闭合，入口是 `ViewPool` 附着属性。Razor 是 renderer-native 例外（Blazor renderer 自己做实例化/diff）。契约、不变量与新增平台步骤见 [view-hosting.md](view-hosting.md)。

### 3.6 交互（命中测试）

分两层，别把第二层当成第一层：

**① 手势那层没有 Core 代码** —— 命中谁、拖动还是连线，判断在适配器的 Behavior 里，判断完调组件的 `IVeloxCommand`：

```
适配器 Behavior 的 pointer 事件 → 决定命中谁 → 调组件的 IVeloxCommand（如 node.MoveCommand / slot.SendConnectionCommand）
                                → StandardEx → 改模型状态 → 属性变更通知 → 视图重绘
```

**② 输入归 Core，是一套标准输入**。链路是：

```
连线视图画完 → link.PublishCurve(曲线, 自己)      // 视图是形状的所有者，也是事件的 Source
适配器把原生指针/按键翻译成标准输入 → WorkflowInput.For(tree).Route(args)
    → 按 args.Target 展开祖先链（link→tree / slot→node→tree / node→tree / 空白→tree）
    → 每级取 IInputEvents.Input 派发（目标先、祖先后）
    → 指针换了目标时先给留下那个发 Exited、给新那个发 Entered
    → Core 自己不做任何动作：KeyDown 只路由，删不删由定了 KeyDown 的宿主决定
```

- **API 形状抄 Avalonia**（`GUI/Events/Input/`，命名空间 `VeloxDev.WorkflowSystem.Input`）：`PointerEventArgs` 的几个具体子类（Entered/Exited/Moved/Pressed/Released/Wheel）、`KeyEventArgs`（Down/Up）、`MouseButton`（`None/Left/Right/Middle/XButton1/XButton2`）、`InputModifiers`、`InputKey`（务实子集，其余报 `Unknown` + `RawKeyCode`）。这些名字不带 `Workflow` 前缀（`InputKey`，`PointerPressedEventArgs` / `KeyEventArgs` / `MouseButton` …）。**输入家族单独成一个命名空间**，适配器命名空间 `VeloxDev.WorkflowSystem.AttachedBehaviors` 与它平级：裸名按 `using` 解析，同时引入两套词汇时是明确的 `CS0104`。`WorkflowInput` / `WorkflowEventHandle` / `Anchor` / `ITreeComponent` 与按组件定制的事件族仍在父命名空间。

- **平台层怎么引用这一族名字 = 规范，不在这里**：适配器与 item template 用 `WfInput`（输入家族）/ `Wf`（父命名空间）/ `PlatformInput`（平台）三个别名、处处带前缀。每个适配器的 `WorkflowSystem/Input/<Platform>InputMapper.cs` 是唯一租借池、构造 args、调用 `Route` 的地方；Behavior 只留原生事件、命中判定、手势与句柄读取。demo 加 `using VeloxDev.WorkflowSystem.Input;` 后保持裸名，只在真冲突（`CS0104`）处留别名。清单、判据（按用途不按名字）、核查命令与自查表都在 [memory/specifications/input-alias-specifications.md](../../specifications/input-alias-specifications.md)。
- **位置是 `Anchor`，`Position.Layer` 取来源视图所在图层**。但**指针本身没有图层**：`SetPointerCommand` / 虚拟连线端点取起点那一端的图层。
- **能力接口 + 一个 relay**：`IInputEvents { InputRelay Input; }`，四组 Helper（`TreeHelper<T>`/`NodeHelper<T>`/`SlotHelper<T>`/`LinkHelper<T>`）都实现。宿主订阅：`((IInputEvents)link.GetHelper()).Input.PointerEntered += …`。
- **命中归适配器判**：适配器回答的是「指针底下是谁」，**节点与插槽也是答案的一部分** —— 从来源视觉的 `DataContext`（五家标记平台的视图都把它挂在视图上）、控件的 `ViewModel`/`Tag`（WinForms）、JS 回的 `data-veloxdev-node-id` / `-slot-id`（Razor）认出组件模型，认不到才回退 `LinkHitTestEx.HitTestVisibleLinks`（它就是那条共享的曲线判定，Core 不新增 node/slot 命中）。链里 `slot → node → tree` 因此才走得通 —— 只认连线时 `Target` 永远是「连线或空白」。

**一次动作只发一次，订阅者先跑**：Core 本身没有默认动作可说「之前」。`WorkflowEventHandle` 的两个标志决定框架那一手：`PreventDefault` = 框架这一手不执行（Delete 就是「这条不许删」）、`StopPropagation` = 到此为止、祖先一个都收不到。两个标志都不设时框架照常执行。

- 句柄**一次路由一个**：整条链共用，所以祖先能读到目标那级做了什么决定。
- `IsSuspended` 在 Core（`WorkflowInput`）：菜单开着时指针跟踪不动 —— **`Exited` 也要认**。

**右键菜单**：Core 没有 `ContextMenuRequested` 这一族。**适配器从自己的 `PointerPressed(Right, link)` 里弹**，宿主想否决就在链上更靠前的一级（连线自己）订同一个事件并置 `PreventDefault` —— 顺序由「目标先于祖先」保证，与订阅先后无关。开合由适配器自己记账（置 `WorkflowInput.IsSuspended`）。**「菜单不能比它指着的那条线活得久」由 `tree.GetHelper().LinkRemoved` 实现**（树既有的事件，Delete/Undo/Agent 改树都会发）：七家各订一次，WinForms 落在基类、Jalium 与标记五家落在 `WorkflowSurfaceBehavior`。

**光标下的连线视图不归 Core 点亮**：悬停外观是**宿主/demo** 的事 —— 订那条线自己的 `Input.PointerEntered` / `PointerExited` 即可，互斥不需要记账（路由已经保证「离开的先收 Exited、进入的后收 Entered」）。Core 里没有 `ILinkHighlight`、也没有 `AutoHighlight`。

**模型层（节点/插槽/树的动作为准）的事件挂在各自的 Helper 上**，经**能力接口**暴露：

```
INodeEvents : Moving/Moved · Resizing/Resized · Deleting/Deleted
ISlotEvents : ChannelChanging/Changed
ITreeEvents : Connecting/Connected
```

- 与连线那套**同一形状**：`Xxx…ing` 在框架动手**之前**（`WorkflowEventHandle.PreventDefault` = 这一次不发生）、`Xxx…ed` 在之后，两相共用一个句柄。
- 由 `StandardEx` 在改动模型之前/之后问一下 Helper（`RaiseMoving` / `RaiseMoved` …）—— 与 `ValidateConnection` 同一条路子：**框架问 Helper，Helper 问宿主**。
- 能力接口而**不是** `INodeHelper`：往那个接口加成员会打断每一个实现者（`ILinkHitTestable.cs` 的 remarks 是这条规矩的出处）。宿主订阅要转型：`((INodeEvents)node.GetHelper()).Moving += …`。
- `Connecting` 与 `ValidateConnection` **复合**：事件否决 或 校验器为假 ⇒ 不连。

**凡是交给宿主的组件落位（`Anchor`），都是完整落位 —— 图层跟着走。** 最典型是 `NodeMoveEventArgs.From/To`：宿主若拿 `To` 自己落位、或存 `From` 撤销，不能把图层抹成 0。指针位置没有图层（例外）；指针成为虚拟连线终点时，图层由 `StandardSetPointer` 统一取起点那一端。

要点：

- **输入只有一个位置**：`WorkflowInput.For(tree)`（`GUI/Events/WorkflowInput.cs`），一棵树一个实例、`ConditionalWeakTable` 缓存。适配器只**转发**，宿主与组件视图都从组件的 Helper 上订 —— 没有「每个表面各持一个」这种说法。它同时是 `HitRadius` / `IsSuspended` / `PointerTarget` / `HoveredLink` 的持有者。
- **命中判据是「已发布的曲线」**，不是「锚点测没测到」。视图画不出来时用 `PublishCurve(null)` 撤回，所以「没有曲线」就等于「那里没有东西」。命中要对着视图**画出来的**那条曲线（`PublishCurve` 发布的运行期几何），锚点测没测到是另一回事。
- **命中面只是画出来的那道描边**，不是整块画布：曲线就是视图画的那条，半径 `LinkHitTestEx.DefaultHitRadius`（6）。
- **曲线是运行期几何，永远不序列化**（别把它挂上任何归档序列化路径：不给它 `[Archivable]`，也不让它成为某个被收录成员的声明类型）。

⇒ 「加一个新的连线交互动作」（比如双击重命名）就是订标准输入：适配器把那次指针事件路由进来，宿主在组件上订它 —— **不用改 Core**；**手势**（平移、拖动、连线、缩放）仍是适配器的事，但**四个手势都读这一笔按下的句柄**：订阅者置 `PreventDefault`，框架那一手就不执行 —— 与菜单、Delete 是同一条契约。各家把句柄交到手势手上的路径不同（隧道相 / 组件自己转发 / JS 先问再动手），见 [extension.md](extension.md) 的「否决某一次自带手势」那一行与 `adapters/<平台>.md`。**普通滚轮整笔归适配器**：平台的滚动容器**一次都不许滚画布** —— 适配器自己拦下、路由、再按裁决决定这一笔的归属：订阅方置 `PreventDefault` 就是「这一次不滚」，由他经 `WorkflowInput.Scroller`（`IWorkflowSurfaceScroller`，中立滚动请求，收的是**滚轮增量**不是像素）决定往哪滚；没人碰就由适配器执行**默认竖滚**，步长复刻平台自己那一手（WPF 实测一格 48 = `WheelScrollLines` 3 × 16；Avalonia 一格 50）。Ctrl+滚轮（缩放）仍是这四个手势之一，走另一支（挂在滚动容器的预览相上，与本支不重叠）。
⇒ **平台原生的 Shift+滚轮横滚被这一条有意取代**（Avalonia 实测其 `ScrollViewer` 本来就会横滚，一格 50；WinUI 与浏览器同理，WPF 不会）：默认恒为垂直，横不横**由宿主的订阅决定**。所以「默认滚动是垂直、按住 Shift 横滚」是宿主十来行的事，七家的 demo 是同一段代码。宿主读**滚轮事件自带的 `Modifiers`**（适配器在构造 `PointerWheelEventArgs` 时从平台键盘状态填好），它**不依赖键盘焦点** —— 七个 Trimmed demo 都这么写，未点击画布时 Shift+滚轮也直接横滚（七家实测见 `adapters/avalonia.md`）。
**绝对定位是另一条中立能力**：适配器在 `WorkflowInput.Navigator`（`IWorkflowSurfaceNavigator`）上注册 `CenterOn(localX, localY)`，`WorkflowNavigationEx` 的 `node/slot/link.Locate()` 只负责把元素换算成画布局部点（节点自身矩形中心 / 插槽父节点矩形中心 / 连线两端节点矩形中心的中点）——全部取自模型，不依赖插槽锚点或已发布曲线，滚动由适配器用 `WorkflowSurfaceMath.CenterScroll` 完成；只平移、不改缩放，没有表面时返回 `false`。**目标越界时按差额延展画布**（`ClampScrollOffset`、`extendRatio: 0`，再 ApplyLayout/UpdateLayout 后重算目标）：WPF / Avalonia / WinUI / MAUI / Razor 已对齐，Jalium 的 `NavigateToCanvasLocal` 走 Grow，WinForms 由平移处理。**与缩放无关**：节点/尺寸 getter 已按 `Scale` 坍缩，`CenterScroll` 再加 `ActualOffset`，所以 0.5× / 2× 下用的是同一个公式；前提是画布 extent 已按 `Layout.ActualSize` 更新（模板绑定它）。

**滚轮增量的符号是契约的一部分**：`DeltaY` 正 = 远离用户，`DeltaX` 正 = **向右** —— 两者都是**平台自己的约定**（`WM_MOUSEHWHEEL`、浏览器 `deltaX`）。`IWorkflowSurfaceScroller.ScrollBy` 收同号：正的 X 把画面移向**右边的**内容。⇒ **两轴的正不是同一个物理方向**，所以「把竖滚的增量塞进横轴来改轴」（demo 的 `Shift+竖滚` 就这么做的）**必须自己取反**，否则方向会反 —— 七家共享的 `dx = -(deltaX/Notch)*step` 正是为此存在，却也因此让**真横向滚轮**倒着走（`hwheel` 动词可量到）。
⚠ 横轴在这三家**到不了换算行**：**WPF 与 Jalium 的滚轮事件本身没有横轴分量**（`MouseWheelEventArgs` 只有 `Delta`）；**Avalonia 的事件带着 `e.Delta.X`，但默认滚那一支调的是 `ScrollBy(0d, …)`**（默认就是竖滚，宿主若要横滚得自己调）。Razor 有**两处**取反（JS 边界 × C#），翻一处会把那家弄反。
同理，按键被路由不等于被拦：面只在 `Delete` 上拦（那是它自己那一手管的键），滚动容器认得的键从来不在它手里。**按键的 target 取路由已经在维护的那个指针目标**，所以树级的键（Ctrl+Z/Ctrl+Y）在指针位于空白画布或节点上时一样到得了树。

节点命令（`Interfaces/WorkflowSystem/Components/INodeComponent.cs` 的 `MoveCommand` … `ReverseBroadcastCommand`）、Tree 命令（`ITreeComponent.cs` 的 `CreateNodeCommand` … `UndoCommand`）、Slot 命令（`ISlotComponent.cs` 的 `SetChannelCommand` … `DeleteCommand`）与 Link 命令（`ILinkComponent.cs` 的 `DeleteCommand`）各自按组件职责给出；另有全部组件共有的 `CloseCommand`（`IWorkflowComponent.cs` 的 `CloseCommand`）。

**这意味着「加一个新的交互手势」通常完全不改 Core** —— 在适配器里发一条已有的命令即可；只有命令语义不够时才回 Core 加 `StandardXxx`。

### 3.7 自动布局（分离投影）

```
WorkflowLayoutProblemBuilder.Build(tree, options)      ← 唯一读模型的一步
  → WorkflowLayoutProblem { Nodes, Edges, Sources }    ← 不可变快照（世界坐标）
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

- 阶段只读快照、写 `state` 数组；**不许读模型、视图或 `Problem.Sources`**（后者只给 applier）。
- 快照跳过世界几何非有限的节点及其边，原始下标记在 `WorkflowLayoutProblem.SkippedIndices`；`Sources` 与过滤后的节点逐位对齐。
- 两次 band 扫描之后还有一次**全局正面积重叠修复**（tile 索引、确定性 mover、最小位移轴、迭代上限）；pinned-pinned 保留并在诊断里说明。band 局部判定看不到「跨列且跨行」的重叠，这一遍是兜底。
- 代价只读 solved 数组（交叉用 solved 中心线，不读已发布曲线）：重叠走 `LayoutTileIndex`；交叉走 4× 粗格子的线段索引，DDA 只登记线段穿过的格，桶的端点标签让共享端点的整格跳过。`WorkflowLayoutOptions.MeasureCost` 默认关闭，需要诊断时显式打开。分离段先做线段树硬判定，无硬违规的节点跳过 `placed` 扫描。
- `WorkflowLayoutApplier.Apply` 会核对节点的当前 anchor/layer/父树是否仍等于快照；不一致的节点跳过并计入 `WorkflowLayoutResult.SkippedCount`，不覆盖 Solve 之后的并发改动。
- **默认两段**：`HierarchyAlignmentStage` 先按「最深父节点 + 1」定层（源为 0），再逐层写规范位置 —— 扇出组（父 + 2 个以上**下一层**子）子列左边缘 = 父右边缘 + `ColumnGap`，以父垂心为中心按 `RowGap` 堆叠，子序取快照出边顺序；扇入合流点（2 个以上父）垂直中心 = 父组包围盒中心，左边缘 = 最右父右边缘 + `ColumnGap`；单子边垂直中心 = 父中心，左边缘 = 父右边缘 + `ColumnGap`。跨层长边和「另一个父节点更靠右」的孩子不进扇出组，由自己的最深父节点定位，避免反向边；长边源（`hasLongOutgoing`）的下一层分支抬到中心线之上，跨层合流点贴最深父节点朝更浅父节点一侧让开一行，长边走廊里因此没有主链卡片；扇出优先于扇入/单子，组内有 pinned 子则整组跳过。`TileSeparationStage` 只做冲突投影 —— 中心格分带 → 带内 1D 区间线段树（range chmax + range max）维护底边/右边缘 → 列带垂向扫描 → 行带水平扫描 → 按 `MaxSweeps` 重复，不夹取，允许负方向生长；跨带的正面积重叠仍由 tile 索引的全局修复兜底。
- **从指定节点开始**：`WorkflowLayoutOptions.StartNode` 非空时，只把沿 `Traversal`、`MaxDepth` 可达的节点当可动集，其余有限节点作为 pinned 障碍；起点默认固定（`PinStartNode`），布局从它向外长。`StartNode` 必须在树内且几何有限，否则 builder 抛 `ArgumentException`。
- `PositionTolerance` 同时约束两段：`0` 表示严格规范位置（对齐段总写计算位置，分离段只修硬违规）；大于 `0` 时扇出组全员在容差内且保持最小间距就不动，单子/扇入节点的中心偏差不超过容差也不动，分离段的软位移只在超出容差时执行。**硬违规永远修**，pinned 永不移动。分离段没有远距离软目标，因此不需要额外的位移上限。
- **Agent 面**：Core.Extension 的 `WorkflowAgentToolkit` 在 `WorkflowToolCategory.Layout` 下只注册 `ArrangeLayout()`，直接调用 `Tree.Arrange(new WorkflowLayoutOptions())`，使用树 helper 上注册的 solver（自定义实现也覆盖）；布局参数与结果模型留在 Core。
- **七家全量 Demo 都有节点右键布局菜单**：WinUI 用 `RightTapped`，WPF 用右键抬起，Avalonia / MAUI / WinForms / Jalium 用各自的 context menu，Blazor 用 `@oncontextmenu`；条目来自 `Examples/Workflow/Common/Lib` 的 `WorkflowLayoutDemo` 预设。
- **命名空间是 `VeloxDev.WorkflowSystem`，不是 `.Layout`**（会遮蔽 MAUI 的 `Layout` 类型，适配器报 CS0118）。完整依据见 [layout.md](layout.md) §一。

### 3.8 引擎信号（编译/运行时与组件的唯一通道）

契约在 `Interfaces/WorkflowSystem/Signals/`，按角色分 `Core/`、`Handlers/`、`Results/`、`Sources/`、`Observations/`、`Diagnostics/`：

- `IEngineSignalHandler.HandleEngineSignalAsync` 是组件端唯一入口。生成器为 `[WorkflowBuilder.Node]` 根节点生成 `public virtual`，派生节点生成 `public override`（先 `base` 再自己的 partial）；partial 是私有的可选实现。
- `IEngineSignalPort` 是管线唯一的信号缝：`SendAsync<TResult>(node, IEngineSignal<TResult>, context, ct)` 返回 `EngineSignalResponse<TResult>`，`SendObservationAsync` 定向投递观察。默认实现 `DefaultEngineSignalPort`。
- helper 不实现 `IEngineSignalHandler`：组件不是 handler 或返回 `NotHandled` 时，端口用 `NodeHelperSignalAdapter` 包住 `node.GetHelper()`，把信号转到 `INodeFreeMode` 的自由模式入口（`NodeHelper<T>` 的默认实现全部返回 `null`，观察为空操作）。`null` 一律还原成 `NotHandled`，交回引擎默认（含宿主策略）；只有 `Receive` 恒接 `ReceiveAsync` 并恒以 handled 返回 —— 返回 `null` 也是一次已完成的驱动。适配器按 helper 引用缓存，handler 判定每次现查。
- `IEngineSignalPublisher` 是组件→引擎的 source 通道；自驱动用 `NoOpEngineSignalPublisher`。
- `AsyncSignalResult<T>` 承载同步值 `Value` 或异步 `PendingTask`；公共契约只用 `Task`，`ValueTask` 只在现代 TFM 的 `From` 重载。
- 结果型信号：`ProvideRouterContext`、`CompileResolveRouteKey`、`CompileValidateEdge`、`Receive`、`RuntimeResolveRouteKey`、`RuntimeValidateEdge`、`ResolveRedirect`、`ProvideJoinPolicy`、`ProvideLoopPolicy`。
- 观察 kind 在 `PipelineObservationKind`。组件只收定向 kind（`NodeCompiled`、`Node*` 生命周期、`BranchStarted` / `BranchCompleted`、`Dag*`、`RedirectAccepted` 等），其余只进 `IPipelineObservationSink`；`PipelineObservationOptions` 控制高频数据/日志/状态的 opt-in。
- source 信号：`CompileDiagnostic`、`RuntimeReport`、`RedirectRequested`、`NodeStatusReport`、`NodeProgressReport`；由编译器/执行器的 publisher 处理，不回发其他组件。
- 编译入口：`ICompileEntryPoint` 空标记；`OpenEntryPoint` / `CloseEntryPoint` 改 open 表；默认 closed；`Parent` 变化保持状态。
- 读编译身份用 `NodeCompiled` 观察或 `ICompileContextSnapshot`。
- DI：`IEngineSignalPort` 默认注册在 `AddVeloxDev`；`IPipelineObservationSink` 可多注册（Graph scope），编译/运行都解析；graph-owned `IEnumerable` 由 graph scope 自己解析。

---

## 四、不变量

违反下面任何一条，通常**不报错**，只是静默行为错。

1. **一次变更只能入栈一次。** 每个改模型的动作必须恰好经过一个 `Submit`。`SetSelector` 内部自己提交了一个 undo pair（`SelectorEx/SlotEnumerator.cs` 的 `SetSelector` 里那次 `tree.GetHelper().Submit(...)`），再包一层 `Submit` 就是两层栈项、Ctrl+Z 语义崩坏。AI 工具面的 `SetEnumSlotCollection` 注释直接写明了这一点（`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs`）。
2. **`Move` / `SetAnchor` / `SetSize` 按设计不可撤销**（`StandardEx/WorkflowNodeEx.cs` 的 `StandardSetAnchor` / `StandardSetSize` / `StandardMove`）。几何变更是高频操作，逐帧入栈会挤爆撤销栈，所以**何时把它们做成可撤销由用户自己决定** —— 需要就自己提供一个 `IActionPair` 走 `tree.GetHelper().Submit(...)`，或订 `INodeEvents` 的 `Moving/Moved` 自己记账。后果：宿主把 Ctrl+Z 接到 `UndoCommand` 之后，拖完节点按 Ctrl+Z 撤的是**更早的一次结构改动**（建/删节点、连线、SetSelector…），不是那次拖动。同理 `WorkflowAgentToolkit` 的 `MoveNode`/`SetNodePosition` 文档里点明下层 `SetAnchorCommand` 没有 undo 项。
3. **`Anchor` / `Size` 的 getter 是折叠值**（见 §二）。一切修改走 setter，setter 存世界原值。
   ⚠ **对外的读数也必须是世界值**：`ListNodes` / `GetNodeDetail` 等把节点几何报给宿主/模型的地方都要乘回 `Layout.Scale`（见 [`AI/architecture.md`](../AI/architecture.md) §七·七）；渲染需要折叠值，读数不需要。
4. **`WorkflowGuard.Fail` 在 Release 里是彻底的空操作**。它是 `[Conditional("DEBUG")]`（`WorkflowGuard.cs` 的 `Fail` 上那个特性），连同消息参数一起被编译掉。所以 `StandardSetChannel` 在 slot 没挂到树上时 `return`（`StandardEx/WorkflowSlotEx.cs` 的 `StandardSetChannel` 开头 `if (component.Parent?.Parent is null)` 那一支）—— Debug 抛异常，Release 静默什么都不做。**不要把 `WorkflowGuard.Fail` 当成运行时防御**。
5. **`Anchor` 默认 NaN 表示未测量**，连线在任一端点 NaN 时不得渲染（`WorkflowSlotUpdateGate.cs` 的 `IsLinkRenderReady`）。
6. **`EnableMap` 必须先于 `Virtualize`。** `VirtualizeCore` 找不到空间映射抛 `ArgumentNullException`（`WorkflowSpatialEx.cs` 的 `VirtualizeCore` 里那处 `throw new ArgumentNullException(...)`）；`EnableMap` 的返回码是 `-1`（cellSize ≤ 0）/ `0`（已启用）/ `1`（成功）（`WorkflowSpatialEx.cs` 的 `EnableMap<T>`），`Uninstall` 里用 `ClearMap()` 的返回值 `== 5` 做 `Debug.WriteLine` 兜底（`Templates/Helpers/TreeHelper.Generic.cs` 的 `Uninstall`）。`EnableMap` 的两次表登记同进同退（失败回滚 manager）；`ClearMap` 同时移除 `Insets` 与 `Virtualizing` 条目，重新启用不会继承旧 inset。未启用虚拟化的 Helper 在 `OnViewportChanged` / `Virtualize` 直接返回，不把 Viewport 推给树（`Templates/Helpers/TreeHelper.Generic.cs`）。
7. **`EnsureNegativeCover` 的调用时机是硬约束**：必须在写完新 `Scale` 之后、读 `ActualOffset`/`ActualSize` 之前（`GUI/Math/WorkflowSurfaceMath.cs` 的 `EnsureNegativeCover` 及其上方注释）。增长单调。
8. **`ClampScrollOffset` 在正/负边缘行为不对称**（`WorkflowSurfaceMath.cs` 的 `ClampScrollOffset`）：正边缘直接返回 `max`、只把 extent 拉长；负边缘在 `extendRatio > 0` 时抬高 `NegativeOffset` 并返回增长后的量，让调用方的前向滚动抵消这次平移。
9. **`SlotEnumerator` 的 slot 属性必须写成 `[VeloxProperty] public partial T X { get; set; }`。** 生成器按 `_camelCase` 合成后备字段并在 `InitializeWorkflowCore` 里引用它，手写一个别的名字的字段会让生成的初始化代码失效（`Src/Generators/VeloxDev.Core.Generator/Writers/WorkflowWriter.cs` 的 `GetNodeInitMembers` 合成后备字段、`GenerateInitializeWorkflowBody` 在 `InitializeWorkflowCore` 里引用；生成规则见 `skills/veloxdev-create-workflow/references/model.md`）。
10. **`InitializeWorkflowCore` 注册 slot 时刻意绕过 `CreateSlotCommand`**，因为那时 `node.Parent == null`。手写这条路会踩到 `WorkflowNodeEx.StandardCreateSlot` 里的幂等守卫（`StandardEx/WorkflowNodeEx.cs` 的 `StandardCreateSlot` 里 `if (component.Slots.Any(s => ReferenceEquals(s, slot))) return;`：同引用的 slot 二次派发直接 `return`）—— 守卫的存在正是为了不让「迟到的延迟派发」推进一个幽灵 undo 项，其 Undo 会把 slot 撕出来。
11. **`Channel` 的自动清理只发生在 `One*` 通道上**。`ShouldCleanupConnections` 只看 `OneTarget`/`OneSource`/`OneBoth` 位（`StandardEx/WorkflowTreeEx.cs` 的 `ShouldCleanupConnections`），`Multiple*` 从不删任何东西；「顺带清理反方向」那一条门控在 `HasFlag(OneBoth)`（两个 one 位同时存在），所以 `MultipleBoth` 不触发。
12. **两种 Slot 实现的默认 Channel 不一致**：生成器造的 slot 体默认 `MultipleBoth`（`Writers/WorkflowWriter.cs` 的 `GenerateSlotBody`），而 `SlotDefaultViewModel` 默认 `OneBoth`（`Templates/ViewModels/SlotDefaultViewModel.cs` 的 `channel` 字段）。行为对不上 demo 时先查这里。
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

- **Core 不引用任何 UI 程序集**（见 §一 csproj）。方向是单向的：适配器 → Core。
- **适配器之间不互相引用**，也没有共享适配器基类 —— 七家各写各的 `WorkflowSystem/AttachedBehaviors/`（文件清单见 `Src/Adapters/VeloxDev.*/WorkflowSystem/AttachedBehaviors/`）。
- **`VeloxDev.Extensions.Agent` 在 Release 走 NuGet 包、Debug 走 ProjectReference**（`VeloxDev.Extensions.Agent.csproj` 的 ItemGroup），`VeloxDev.Core` 自己同理。生成器（`Src/Generators/VeloxDev.Core.Generator/`）是 analyzer，**不随 ProjectReference 传递**，所以每个用生成器特性的项目都要各自重复那一对引用。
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
| 改通道时旧连接怎么清 | `StandardEx/WorkflowSlotEx.cs` 的 `StandardSetChannel`（按**旧**通道的位决定删哪些） |
| 图怎么被编成计划 | `CompilerEx/Compile/CompilerViewModel.Plan.cs`（入口与发射）与 `CompilerViewModel.Reverse.cs`（逆向锥） |
| 运行期怎么走 | `WorkflowEngine.RunAsync`（或 `RuntimeEngine.RunAsync`）→ `IPlanExecutor`（`GeneralGraphExecutor`）→ `DefaultNodeDriver.DriveAsync`；`WorkflowEngine` 持有无状态 `RuntimeEngine`，宿主无需自己 new |
| 重定向 / 重试语义 | `CompilerEx/Runtime/Plan/GeneralGraphExecutor.cs` 的 `ApplyRedirectAsync`；入口信号 `Interfaces/WorkflowSystem/Signals/Results/ResolveRedirectSignal.cs` |
| 暂停 / 观察 / 重试 / 结构化错误 / 补偿 / 宿主重定向 / 检查点 | 六个可选能力加检查点都是 `RuntimeContext` 的具体类成员，引擎在 `DefaultNodeDriver.DriveAsync`、`GeneralGraphExecutor` 与 `RuntimeEngine` 的收尾里读；前五个见 [compiler-execution.md](compiler-execution.md) §十，宿主重定向见 §六，检查点见 §十一 |
| 外部副作用要 2PC / 崩溃后按决定恢复 | 节点里 `WorkflowTransaction.Enlist(resource)`；store 与 `TransactionOptions` 同时注册到 run scope 才创建协调器；已提交但未写检查点的产物由 `RecoverAsync` 补成 `Published=false` 记录。状态机见 [transactions.md](transactions.md) |
| 把一次运行或整张图存成可还原的文档 | `WorkflowSnapshotEx.CaptureEngine(graph, checkpoint)` / `CaptureFull(tree, graph, checkpoint)`，`Serialize` / `Deserialize` / `Restore(factory)`；`IComponentFactory` 按归档类型键激活，`DefaultComponentFactory` 由 `WorkflowApp.GraphServices` 注册。见 [compiler-execution.md](compiler-execution.md) §十五 |
| 节点体要不要真并行 | `WorkflowEngine.RunAsync(..., options: new WorkflowRunOptions { Threading = ExecutionThreading.ThreadPool })`；默认 Inline。见 [runtime-threading.md](runtime-threading.md) |
| 汇合点的输入怎么聚合 | `CompilerEx/Runtime/Model/RuntimeContext.cs` 的 `CollectGroupedInputs`；结构 `Interfaces/WorkflowSystem/Execution/NodeInput.cs` 的 `NodeInput` |
| 画布坐标换算 | `GUI/Math/WorkflowSurfaceMath.cs`（全模块的坐标数学） |
| 节点自动布局 / 分离投影 | `WorkflowSystem/Layout/TileSeparationStage.cs`；管道 `WorkflowLayoutPipeline.cs`，展开见 [layout.md](layout.md) |
| 布局阶段 / 策略 / 代价的注入面 | `Interfaces/WorkflowSystem/Layout/` 的 `IWorkflowLayoutStage.cs`、`IWorkflowLayoutPositionPolicy.cs`、`IWorkflowLayoutCost.cs`、`IWorkflowLayoutPlanner.cs`、`IWorkflowLayoutApplier.cs` |
| 缩放时画布怎么长 | `GUI/GeometryModels/CanvasLayout.cs` 的 `Update()` |
| 缩放后保存/加载丢东西 | `GUI/GeometryModels/Anchor.cs` 的 `OnSerializing` / `OnSerialized` / `OnDeserialized` 三个钩子（`Size.cs` 同构） |
| 什么进可见集 | `GUI/Virtualization/WorkflowSpatialEx.cs` 的 `VirtualizeCore`；暂存与补挂 `WorkflowSpatialManager.cs` 的 `InsertLink` / `RetryPendingLinks` |
| 可见集怎么变成视图 | 契约 `Interfaces/WorkflowSystem/ViewHosting/`；通用流程 `WorkflowSystem/ViewHosting/`（`ViewPoolCore` / `ViewSourcePipelineCore`）；六家适配器各自的 `WorkflowSystem/ViewHosting/`，入口为 `ViewPool`；Razor 例外见 [view-hosting.md](view-hosting.md) |
| 网格索引的数据结构 | `GUI/Virtualization/SpatialGridHashMap.cs`（注意 `OnItemPropertyChanged` 里 `_reindexing` 上方那段注释：重入时改 `Dictionary` 会毁内部状态） |
| 可见集变化后怎么让视图刷新 | `Templates/Helpers/TreeHelper.Generic.cs` 的 `BroadcastVisibleItemLayout()`（对每个可见节点重发 `Anchor`/`Size`） |
| 撤销/重做栈 | `StandardEx/WorkflowTreeEx.cs`（`StandardRedo`/`StandardSubmit`/`StandardUndo`/`StandardClearHistory`） |
| slot 数量可变的节点（选择器） | `SelectorEx/SlotEnumerator.cs`、`SelectorEx/ConditionalSlot.cs`、`Interfaces/WorkflowSystem/Providers/IConditionalSlotProvider.cs`（**两个重载：泛型 + 非泛型，见下**） |
| 网格装饰器 / 小地图的 Core 契约 | `Interfaces/WorkflowSystem/Surface/IWorkflowGridDecorator.cs`、`IWorkflowGridDecoratorOverlay.cs`、`IWorkflowMinimapOverlay.cs`、`MinimapDrawContext.cs` |

---

## 六点五、选择器有两个「视野」：泛型一个，非泛型一个

`SlotEnumerator<TSlot>` 与 `ConditionalSlot<TSlot>` 是泛型，所以**只拿到一个 object 的调用方打不开它们** ——
而 Agent 工具面（`WorkflowAgentToolkit`）正是那种调用方 —— 反射读 `Items` / `SelectorType` /
`Slot` / `TrySelect` 在裁剪下站不住。

两对接口并存，泛型类**显式实现**非泛型那个：

| 泛型 | 非泛型 | 擦掉的是什么 |
|---|---|---|
| `IConditionalSlotProvider<TSlot>` | `IConditionalSlotProvider`（`Interfaces/WorkflowSystem/Providers/IConditionalSlotProvider.cs`） | `TSlot`：留 `Parent` / `SelectorTypeName` / `SelectorType` / `Slots`（`IReadOnlyList<IConditionalSlot>`）/ `TrySelect(object, out ISlotComponent?)` / `SetSelector(object?)` |
| `ConditionalSlot<TSlot>` | `IConditionalSlot`（`SelectorEx/ConditionalSlot.cs`） | `TSlot`：留 `Name` / `Value` / `Slot`（`ISlotComponent`） |

**三处必须显式实现，别想着改成隐式**：`Slots`（属性类型不协变，`Items` 是
`ObservableCollection<ConditionalSlot<TSlot>>`）、`IConditionalSlot.Slot`（提升出来的 `Slot` 是 `TSlot`，
接口要的是 `ISlotComponent`）、`IConditionalSlotProvider.TrySelect`（`out` 参数的类型不参与重载
解析，与泛型版同名共存只能是显式）。`Parent` / `SelectorTypeName` / `SelectorType` / `CurrentValue` /
`SetSelector` 类型一致，隐式实现即可。

**非泛型的 `Slots` 是投影不是副本**：`IReadOnlyList<out T>` 协变，`Items` 直接赋给它，改 `Items` 立刻可见。

`WorkflowAgentToolkit` 里的 `GetProperty("Items")` / `GetProperty("Slot")` / `GetMethod("TrySelect")` / `GetMethod("SetSelector")` 都是一次转型；`GetEnumSlotByValue` **按标签匹配条目**（`item.Value.ToString()`，忽略大小写），不把名字 `Enum.Parse(Type, …)` 回枚举值。

### `SetSelector` 的记住状态：枚举按类型名缓存，**provider 不缓存**

`_typeStates` 那张表按**选择器类型名**存 `SelectorState`（槽位 + 布线），切回某个类型时连布线一起复原。
这对**枚举**是对的：槽位来自类型本身。

对一个 `ISlotProvider` 选择器它是错的，而且**错得很安静**：provider 不是类型而是**值**，端口表在实例身上，
同一个类的两个实例可以给出完全不同的端口。按类型名查表会命中上一次调用的快照、`newItems` 直接丢掉，
`SetSelector` 返回后调用方看到的是「成功」。`SetSelector` 里因此有一个 `isProviderSelector` 分支，
provider 一律 `isFresh = true`。

**症状**：Agent 的 `SetEnumSlotCollection` 走的正是这条路，provider 类型永远是同一个 —— 所以**同一个节点第二次改端口不起作用**（另一半原因是没有 `[Archivable]` 的 provider，见 [AI 记忆](../AI/architecture.md) §七·五）。`PythonScriptNodeViewModel` 的构造函数注释与上面这条一致。

守卫：`Core.Test/WorkflowSystem/SlotEnumeratorTests.ReSettingAProviderSelector_RebuildsTheSlots`
（Core 这一层）与 `Extension.Test/…/SetEnumSlotCollectionTests.ReshapingThePortsASecondTime_AppliesTheNewSet`
（工具这一层）。**枚举选择器切走再切回来要复原布线**（`SlotEnumeratorTests`）。

### 重建时的连线复原要管**两边**

`SetSelector` 重建分支时会把新分支接回旧分支原来的邻居：**输出**枚举的分支挂 `Targets`，**输入**枚举的分支挂的是 `Sources`。两边都要复原，否则重建一个输入端口集会把喂给它的连线连同旧槽一起丢掉，**而调用照常报成功**（没有异常、没有日志）。

配对规则按「选择器类型变没变」分档：**类型变了按序号**（枚举换枚举，两边名字无关）；
**类型没变按名字**（同一 provider 的端口表被改，序号配对会把连线悄悄挪到另一个口上 —— 那是看起来正常的错图，
比丢掉更难发现）。名字在旧集合里找不到的分支就是新端口，不接任何线。

守卫：`SlotEnumeratorTests` 的 `RebuildingAProvidersSlots_KeepsTheLinksThatFeedThem` 与
`…_PairsBranchesByName_NotByPosition`，加上工具侧的
`SetEnumSlotCollectionTests.GrowingThePythonNodesPorts_KeepsTheLinksThatFeedThem`。

## 七、`CompilerViewModel` 的两个已知硬约束

1. **Terminal 角色的锥必须无环。** 环上的祖先锥没有在目标处收束的有限前向分解，编译以 `UnsupportedCompileRole` 拒绝（`CompilerEx/Compile/CompilerViewModel.Plan.cs` 的 `diagnostics.Add`）。
2. **Terminal 锥里的路由只保留通向目标的边。** Router 分支的存在性由 `CompileValidateEdge` 信号过门（`CompilerViewModel.Reverse.cs` 的 `BuildAncestorConeAsync` 里的 `ValidateEdgeAsync`）：**被拒的边不算祖先依赖**。运行期若路由实际选了兄弟分支，目标不会被驱动，`TargetReached` 保持 `false`。

## 八、Surface 聚合

`IWorkflowSurface` 是 `IWorkflowSurfaceScroller` / `IWorkflowSurfaceNavigator` / `ISurfaceMetricsSource` / `ISurfaceViewportRestoreHost` 的继承组合；组合接口与 `WorkflowSurfaceComposition` 集中在 `Interfaces/WorkflowSystem/Surface/Composition/`。七家适配器构造该包装并注册到 `WorkflowInput.Surface`；角色接口仍 public，第三方适配器可自行实现。

## 九、Binding lifecycle

每个生成组件实现 `IWorkflowBindingHost`，持有自己的 `WorkflowBindingState`（`WorkflowSystem/Hosting/WorkflowBindingState.cs`）。`Parent` / `Sender` / `Receiver` 变化时递增 generation；只接受最新宿主的绑定，旧 generation 的结果被丢弃。容器 Helper 订阅该状态并在宿主出现/变化时重新解析 locator、behavior、Application fallback；Tree 的 VirtualLink 在自身 graph host 可用后绑定。显式 `<THelper>` / `SetHelper` 不进入该状态机。
