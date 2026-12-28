# WorkflowSystem 扩展

> 配套阅读：`architecture.md`（本目录）；平台差异见 `adapters/<平台>.md`；连接/视图层的**逐平台做法**见
> `skills/veloxdev-create-workflow/references/practices/new-adapter.md` 与 `references/practices/view-layer.md`。

---

## 一、扩展点地图

| 我想加 | 官方挂点（具体成员） | 位置 |
|---|---|---|
| 一种新节点 | `[WorkflowBuilder.NodeAttribute<THelper>]` + 重写 `THelper.ReceiveAsync` | `Templates/WorkflowBuilder.cs` 的 `WorkflowBuilder.NodeAttribute<T>`；`Interfaces/WorkflowSystem/Components/Helpers/INodeHelper.cs` 的 `ReceiveAsync` |
| 一种新插槽 | `[WorkflowBuilder.SlotAttribute<THelper>]` | `Templates/WorkflowBuilder.cs` 的 `WorkflowBuilder.SlotAttribute<T>` |
| 一种新连线 | `[WorkflowBuilder.LinkAttribute<THelper>]`；或在 TreeHelper 重写 `CreateLink` 统一换 | `Templates/WorkflowBuilder.cs` 的 `WorkflowBuilder.LinkAttribute<T>`；`Templates/Helpers/TreeHelper.Generic.cs` 的 `CreateLink` |
| 自定义整棵树 | `[WorkflowBuilder.TreeAttribute<THelper>]`（拖拽预览连线走 `TreeHelper<T>.CreateVirtualLink()`） | `Templates/WorkflowBuilder.cs` 的 `WorkflowBuilder.TreeAttribute<T>`；`Templates/Helpers/TreeHelper.Generic.cs` 的 `CreateVirtualLink` |
| 连接规则 | 重写 `TreeHelper<T>.ValidateConnection(sender, receiver)`（默认 `true`） | `Templates/Helpers/TreeHelper.Generic.cs` 的 `TreeHelper<T>.ValidateConnection` |
| 领域校验（`ValidateWorkflow` 的结构检查之外） | 实现 `IWorkflowTreeValidator`（`Name` + `Validate`），在程序集的模块初始化器里 `WorkflowValidation.Register(instance)`；每次调用取快照合并，单条记录带 `validator` 与可选 `code`。校验器只读树；抛错只记一条 `warn` | `VeloxDev.Extensions.Agent` 的 `Agent/Workflow/Validation/WorkflowValidation.cs` |
| 节点默认坐标/尺寸 | `[DefaultAnchor(h, v, layer)]` / `[DefaultSize(w, h)]`，可加在不带 `[WorkflowBuilder.*]` 的子类上 | `Templates/DefaultAnchorAttribute.cs` 的 `DefaultAnchorAttribute`、`Templates/DefaultSizeAttribute.cs` 的 `DefaultSizeAttribute` |
| 读节点的世界坐标/尺寸（setter 收的那一帧） | `node.GetWorldAnchor()` / `node.GetWorldSize()`；底层是 `Anchor.Expand(scale)` / `Size.Expand(scale)`，与 getter 的 `Collapse` 互逆。直接读 `node.Anchor` 拿到的是折叠帧 | `StandardEx/WorkflowNodeEx.cs` 的 `GetWorldAnchor` / `GetWorldSize`；`GUI/GeometryModels/Anchor.cs` 的 `Collapse` / `Expand` |
| 把视口区域内容 Fork 到另一区域 | `tree.Fork(source, destination, factory?)`：两参数都是画布局部 `Viewport`；收集与源区域相交的节点与两端都在选区内的连线，按 `destination - source` 平移，经归档序列化/反序列化克隆为一个可撤销步骤，返回 `WorkflowForkResult { Nodes, Links }` | `StandardEx/WorkflowForkEx.cs`、`StandardEx/Forking/`、`Interfaces/WorkflowSystem/Forking/WorkflowForkResult.cs` |
| 节点组对象 | `tree.SelectGroup(viewport, margin)` 按画布局部视口框选，或 `tree.SelectGroup(nodes, margin)` 精确取节点，均返回 `NodeGroup`（成员与 `Margin` 创建时固定，`Bounds` 按当前挂树节点几何实时重算）。`Margin` 只外扩 `Bounds`、不影响成员；所有输入为画布局部坐标，写入节点前按 `Scale` 换算世界坐标。`group.Delete()` 整组连同一并连线一步撤销并跳过 `Deleting` 否决；`group.Move(offset)` 逐节点走 helper 移动、不撤销；`group.Fork(offset)` 按画布局部增量复制、`group.Fork(anchor)` 把含边距的包围盒左上角放到 `Anchor.Horizontal/Vertical`（忽略 `Anchor.Layer`，复制体保留源层）；两个 Fork 都是一步撤销；`SlotEnumerator` 在节点未入树时换选择器会从 `Parent.Slots` 摘掉旧条目的插槽；Fork 复制体同样清掉构造函数建后被条目替换的旧插槽，连线落在枚举器当前持有的插槽实例上 | `StandardEx/NodeGroup.cs`、`StandardEx/WorkflowNodeGroupEx.cs`、`StandardEx/WorkflowForkEx.cs` |
| 组选唯一通道 / Agent 聚焦 | `WorkflowSelection.For(tree)` 与 Agent 的 `SelectForAgent/DeselectForAgent/ClearAgentSelection/GetAgentSelection` 共用每树唯一通道；语义与对账见 [architecture.md](architecture.md) 组选通道。 | `Src/Core/VeloxDev.Core/WorkflowSystem/Selection/WorkflowSelection.cs`、`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/WorkflowAgentSelection.cs` |
| Escape 预设 / 越界信号 | `WorkflowInput.EnableEscapePreset()` + `PushCancelScope(Func<bool>)` + `ApplyEscapePreset()`；`RequestOverflow(context[, handler])` 可替换 `OverflowRegionDetector` / `OverflowHandler` 或传自定义 `ISurfaceOverflowHandler`；默认处理器语义与常数见 [architecture.md](architecture.md) 越界管道。C# 侧由组选拖动发起，TS 完整 Demo 的组/节点拖动也经 `surface.overflow` 发送。 | `Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Events/WorkflowInput.cs`、`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Surface/Overflow/` |
| 节点多选组的框选 / 整体拖动 / 删除 / Fork（七家完整 Demo） | 共享 `NodeSelectionViewModel` 读写 `WorkflowSelection.For(tree)`（唯一通道，≥2 显示框，Agent 共用）：Alt 拖选、框内空白拖动整组、双击画布空白任意键取消、Escape 先取消 marquee/组拖动再清空组选；组拖动经 `NodeMoveGesture` 提交一步，并按时发 `RequestOverflow` 让选择框完整可见。每次用 `tree.SelectGroup(selected, FramePadding)` 取几何/操作；`Link` 操作不改节点选择，框内非选中目标与 `MinimapOverlay` 源不进入组选链路。 | `Examples/Workflow/Common/Lib/ViewModels/Workflow/NodeSelectionViewModel.cs`、`Src/Core/VeloxDev.Core/WorkflowSystem/Selection/WorkflowSelection.cs`、`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Surface/Overflow/`、`WorkflowInput.CapturePointer/RequestOverflow`；详见 `skills/veloxdev-create-workflow/references/practices/node-selection.md` |
| 分支路由节点 | 实现生成的 `OnProvideRouterContext` / `OnCompileResolveRouteKey` / `OnRuntimeResolveRouteKey` partial（或手写 `IEngineSignalHandler`）；helper 侧重写 `INodeFreeMode.GetRouteTableAsync` / `ResolveRouteKeyAsync` | `Interfaces/WorkflowSystem/Signals/Results/`、`Interfaces/WorkflowSystem/Components/Helpers/INodeFreeMode.cs` |
| 编译入口 | `ICompileEntryPoint` 是空标记；生成器沿类与基链识别，在生成的 `InitializeWorkflow` 里只调用 `CompileEntryPointRegistry.Register(this)`。默认 closed，状态由 `OpenEntryPoint` / `CloseEntryPoint` 显式控制；`Parent` 变化只迁移表项，不改状态。`CompileAsync(IReadOnlyList<INodeComponent>)` 直接检查 open 状态 | `CompilerEx/Facade/ICompileEntryPoint.cs`、`CompileEntryPointExtensions.cs`、`CompileEntryPointRegistry.cs`、`WorkflowEngine.cs` |
| 编译成计划（所有模式） | `WorkflowEngine.CompileAsync(new WorkflowCompileRequest { Tree/Nodes/Node, Role, Options })`，或实现 `IPlanCompiler.CompileAsync(CompilePlanRequest)` 并由 `IPlanCompilerFactory` 创建。产物恒为带 `GraphPlan` 的 `CompiledGraph`；`Pnfj` / `SeriesParallel` / `Dag` / `Cyclic` 走同一条计划管道。嵌套环编成自然环森林（`LoopRegion.ParentId` / `Depth`、`NodePlan.LoopPath` / `InnermostLoopRegionId` / `LoopHeaderRegionId`）；环体相交 / 不覆盖分量编成一个 `LoopRegionKind.MultiEntry` 区域，没有支配回边的不可约核心编成 `LoopRegionKind.CyclicCluster`，两者都按 `LoopEntry` 各自迭代并发 `LoopForestMultiEntry` 警告；只有无法表示的结构报 `LoopForestIrreducible` 错误 | `CompilerEx/Facade/WorkflowEngine.cs`、`Interfaces/WorkflowSystem/Execution/IPlanCompiler.cs`、`CompilerEx/Compile/Model/GraphPlan.cs`、`CompilerEx/Compile/Analysis/LoopForestBuilder.cs` |
| 换通用路径的编译器 / 执行器 / 节点驱动 / 形状分析 / 拓扑构建 / 汇合 / 循环策略 | 在 `AddVeloxDev` 或 `WorkflowApp` 的 scope 里注册：`IGraphTopologyBuilder` / `IGraphAnalyzer` 或 `IPlanCompiler` / `IPlanCompilerFactory`（Compile）、`IPlanExecutor` 或 `IPlanExecutorFactory` / `INodeDriver`（Runtime）、`IJoinPolicy` / `ILoopPolicy`（Runtime 或 Graph）。内置默认先登记，后注册同名契约覆盖；`CompilerViewModel` 在缺失时回落到 `GraphTopologyBuilder.Instance` / `GraphAnalyzer.Instance`；不要新增 `WorkflowScopeKind` | `Src/Extensions/VeloxDev.Extensions.DependencyInjection/WorkflowApp.cs`、`Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/Runtime/WorkflowRunContext.cs`、`CompilerEx/Compile/Analysis/GraphTopologyBuilder.cs`、`CompilerEx/Compile/Analysis/GraphAnalyzer.cs`、`CompilerEx/Runtime/Plan/GeneralGraphExecutor.cs` |
| 读计划 / 循环 / 激活 / token 状态 / 只读引擎拓扑 | `compiledGraph.TryGetNodePlan(node)` 或 `CompiledGraph.Plan` 的 `GraphPlan { Mode, Capabilities, Nodes, Edges, Loops }`；只读拓扑用 `((IEngineGraphPlan)plan).EngineGraph`（`EngineGraph` / `EngineNode` / `EngineSlot` / `EngineEdge` / `EngineLoopRegion` / `EngineLoopEntry`，非 `GraphPlan` 的外部计划由 `EngineGraphCompiler.Build` 首次构建）；运行期读 `IPlanRuntimeState`（`RuntimeContext` 实现，`Plan` / `Tokens` / `LoopIterations` / `GetNodeState`）；检查点 v3 的 `Mode` / `EdgeShape` / `ActivationStates` / `RegionIterations` / `EntryIterations` / `LoopStack` / `NodeExecutions` / `PassEpoch` / `RedirectRegionPath` | `CompilerEx/Compile/Model/GraphPlan.cs`、`Interfaces/WorkflowSystem/Execution/EngineGraph.cs`、`Interfaces/WorkflowSystem/Execution/IEngineGraphPlan.cs`、`Interfaces/WorkflowSystem/Execution/IPlanRuntimeState.cs`、`CompilerEx/Runtime/Model/ExecutionCheckpoint.cs` |
| 读编译身份 | **不实现接口**：编译后用 `compiledGraph.TryGetCompileInfo(node, out var info)` 读 `NodeCompileInfo`。要在节点上显示徽标，实现生成的 `OnNodeCompiled` partial（或手写 handler）收一份 `PipelineObservation.Compile` 快照；只想读快照可实现 `ICompileContextSnapshot` | `CompilerEx/Compile/Model/CompiledGraph.cs` 的 `TryGetCompileInfo`；`Interfaces/WorkflowSystem/Execution/ICompileContextSnapshot.cs` |
| 运行期读上下文 | **不实现接口**：`ReceiveAsync` 收到的就是 `ITaskContext`；需要日志、共享变量、输出或重定向状态时转成 `IRuntimeContext`（编译运行时它就是同一个会话）。还没有独立的“运行前通知”；节点在驱动里拿同一个对象 | `CompilerEx/Runtime/Contracts/IRuntimeContext.cs` 的 `IRuntimeContext` 组合面 |
| 重定向（回退到上游节点重跑） | 实现生成的 `OnResolveRedirect` partial（或手写 handler），返回上游节点；helper 侧重写 `INodeFreeMode.ResolveRedirectAsync`。循环计划里目标区域必须是失败节点最内层区域或它的祖先，引擎把目标映射到该区域 header、重置子树并从第 0 轮重开；兄弟、后代、循环内跳外以 `RedirectUnsupported` 拒绝 | `Interfaces/WorkflowSystem/Signals/Results/ResolveRedirectSignal.cs`、`Interfaces/WorkflowSystem/Components/Helpers/INodeFreeMode.cs` |
| 运行要能**中途存盘、之后再接着跑** | 配 `RuntimeContext.CheckpointStore`（`IExecutionCheckpointStore`，Core 自带 `InMemoryCheckpointStore`，落盘用 `VeloxDev.Extensions.Execution` 的 `FileCheckpointStore`）；恢复把 store 里的 `ExecutionCheckpoint` 传给 `WorkflowEngine.RunAsync(graph, context, ct, resumeFrom)`。通用计划按 `NodeExecutions` 跳过 Completed/Skipped 的驱动，Pending/Failed 重驱；**图必须是同一张**（指纹不符会拒），序列化往返过的图默认被拒，先用 `ExecutionCheckpoint.Rekey(place, graph)` 按位置换键 | `CompilerEx/Runtime/Contracts/IExecutionCheckpointStore.cs`；[compiler-execution.md](compiler-execution.md) §十一 |
| 把一次运行或整张图存成**可还原的文档** | Engine scope：`graph.CaptureEngine(checkpoint)`；Full scope：`tree.CaptureFull(graph, checkpoint)`；`Serialize` / `WorkflowSnapshotEx.Deserialize` / `Restore(factory)`。不写 `EngineGraph`（还原时重建）、不写 helper 状态；检查点按位置 `Rekey`，事务 id 与 `Published=false` 记录保留。还原要自定义激活就实现 `IComponentFactory`，或给 `DefaultComponentFactory` 的容器注册组件/helper；不可信文档传 `SnapshotRestoreOptions.AllowedTypeKeys` | `Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Snapshots/`、`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Snapshots/`、`Src/Extensions/VeloxDev.Extensions.Execution/Snapshots/WorkflowSnapshotEx.cs`；[compiler-execution.md](compiler-execution.md) §十四 |
| 节点的**外部副作用要可恢复的恰一次** | 节点体里 `WorkflowTransaction.Enlist(resource)` 登记 `IEnlistableResource`（`PrepareAsync` / `CommitAsync` / `RollbackAsync` 都必须幂等，回滚要容忍未 prepare）；run scope 同时注册 `ITransactionStore` 与 `TransactionOptions { Enabled = true }` 才创建协调器。提交发生在 `RegisterOutput` 之前，`Committing` 是持久决定点；崩溃恢复补投已提交记录。**只覆盖显式登记的资源** | `Interfaces/WorkflowSystem/Execution/Transactions/`、`CompilerEx/Runtime/Transactions/`、`Src/Extensions/VeloxDev.Extensions.Execution/Transactions/FileTransactionStore.cs`；[transactions.md](transactions.md) |
| 让节点体跑在线程池上 | `WorkflowEngine.RunAsync(graph, context, ct, resumeFrom, new WorkflowRunOptions { Threading = ExecutionThreading.ThreadPool, MaxParallelBranches = n })`；默认 Inline。只有节点体离开宿主上下文，框架接缝仍回捕获的 `SynchronizationContext` | `Interfaces/WorkflowSystem/Execution/WorkflowRunOptions.cs`；[runtime-threading.md](runtime-threading.md) |
| 节点的外部副作用要可去重 | 读 `IIdempotentTaskContext.CurrentIdempotencyKey`：计划驱动是 `RunId:Order:Iteration:PassEpoch`；配合 `IdempotencyLedger` 的 `TryBegin` / `MarkCompleted` 做效果级恰一次。引擎给的是状态级恰一次，外部副作用仍是至少一次 | `CompilerEx/Runtime/Contracts/IIdempotentTaskContext.cs`、`Src/Extensions/VeloxDev.Extensions.Execution/IdempotencyLedger.cs` |
| 运行要能暂停 / 观察 / 重试 / 收结构化错误 / 失败后补偿 / 失败后退回宿主指定的上游 | **不是实现接口，是往会话插一个对象**：`RuntimeContext` 的 `ExecutionGate` / `Observer` / `RetryPolicy` / `ErrorSink` / `Compensation` / `HostRedirect`。六个契约都随库带默认实现（`ManualExecutionGate`、`ExponentialBackoffRetry`…）与委托适配器，不配置就什么都没有；`HostRedirect` 只对**没有** `ResolveRedirect` 答案的失败节点生效 | `CompilerEx/Runtime/Model/RuntimeContext.cs`（「可选能力」一节）；语义见 [compiler-execution.md](compiler-execution.md) §十 与 §六 |
| 数量可变的端口集合 | `[VeloxProperty] [SlotSelectors(typeof(...))] public partial SlotEnumerator<TSlot> X { get; set; }` | `SelectorEx/SlotEnumerator.cs` 的 `SlotEnumerator<TSlot>`；`Src/Core/VeloxDev.Core/AI/SlotSelectorsAttribute.cs` 的 `SlotSelectorsAttribute` |
| 自定义空间索引 | 实现 `ISpatialBoundsProvider`（`Bounds` + `INotifyPropertyChanged`）/ `ISpatialMap<T>` | `Interfaces/WorkflowSystem/Spatial/ISpatialBoundsProvider.cs`、`ISpatialMap.cs` 的 `ISpatialMap<T>` |
| 网格装饰器 / 小地图 | 实现 `IWorkflowGridDecorator` / `IWorkflowMinimapOverlay` | `Interfaces/WorkflowSystem/Surface/IWorkflowGridDecorator.cs` 的 `IWorkflowGridDecorator`、`IWorkflowMinimapOverlay.cs` 的 `IWorkflowMinimapOverlay` |
| 让连线可被命中 / 自定义它的曲线 | **不实现接口，是发布**：连线视图画完调 `link.PublishCurve(LinkCurve, this)`；形状归视图（Core 不假定贝塞尔），判定归 Core | `GUI/Interaction/LinkHitTestEx.cs`、`GUI/Interaction/LinkCurve.cs` |
| 让悬停能看见 / 让连线响应 hover 外观 | **外观是宿主的**：订**那条线自己的** `((IInputEvents)link.GetHelper()).Input.PointerEntered` / `PointerExited` 自己画。路由保证「离开的先收 Exited、进入的后收 Entered」，互斥不用记账 | `GUI/Events/Input/IInputEvents.cs`、示例见 `Examples/Workflow/WPF Trimmed/Demo/Views/Workflow/LinkView.xaml.cs` |
| **连线拖动中的候选口 / 多阶段外观 / 预览期校验** | 入口在 Core，外观在宿主。每次拖动移动调 `tree.StandardSetPreviewReceiver(slot)`（`slot` 来自 `SlotHitTestEx.HitTest(tree, x, y)`，坐标与 `SetPointerCommand` 同帧）；同一候选不重跑校验。显式查询 `tree.StandardCheckConnection(sender, receiver)` → `ConnectionCheck`。预览期限制：订 `WorkflowInput.For(tree).PreviewValidating`，在框架已判有效的候选上 `e.Reject(message)`；异步结果回来后调 `tree.StandardRefreshConnectionPreview()`。当前结果读 `input.PreviewCheck`（无候选为 null），`PreviewChanged` 也带 `Check`。候选槽自动带 `SlotState.PreviewReceiver`，虚拟连线的 `((IConnectionPreviewLink)tree.VirtualLink).Preview` 变 `Started` / `ValidTarget` / `InvalidTarget`。**不要改用拖动期间的 `PointerEntered/Exited`**：WPF / Avalonia / Jalium 拉线时不路由指针移动 | `StandardEx/WorkflowTreeEx.cs`、`GUI/Events/WorkflowInput.cs`、`GUI/Interaction/SlotHitTestEx.cs`、`Interfaces/WorkflowSystem/Connections/ConnectionCheck.cs`、`IConnectionPreviewLink.cs` |
| 改连线的命中/删除策略 | 命中：取 `WorkflowInput.For(tree)`（**只有这一个位置**）改 `HitRadius`，或读 `PointerTarget` / `HoveredLink`。删除：**Core 没有这条策略** —— 它是宿主的动作，订组件上的标准输入（`KeyDown`）自己执行 `link.DeleteCommand`，用 `e.Handle.PreventDefault` 逐次否决 | `GUI/Events/WorkflowInput.cs` |
| **否决某一次**连线动作（而不是全局关开关） | 订标准输入（如 `KeyDown`）并在 `e.Handle.PreventDefault` 里拒绝这一次 —— 框架那一手（Delete 删线）就不执行；`StopPropagation` 则是「到此为止、祖先一个都收不到」。**两个标志都不设 = 一切照旧** | `GUI/Events/WorkflowEventHandle.cs` |
| **画布滚动整笔归适配器，普通滚轮可被否决** | 平台滚动容器不许滚画布；适配器拦下、路由、按裁决决定归属：订阅方置 `PreventDefault` 即「这一次不滚」，随后由 `WorkflowInput.Scroller`（`IWorkflowSurfaceScroller`，收滚轮增量）决定往哪滚；无人拦就执行复刻平台步长的默认竖滚。Shift+横滚由宿主订阅决定；Ctrl+滚轮缩放是另一支。 | 七家 `WorkflowSurfaceBehavior` 的滚轮处理器 + 各自 `SurfaceScroller`；宿主侧见七家 Trimmed demo |
| **把节点 / 插槽 / 连线定位到视口中心** | `node.Locate()` / `slot.Locate()` / `link.Locate()`（`WorkflowNavigationEx`）：只按模型换算画布局部点（节点矩形中心 / 插槽父节点矩形中心 / 连线两端节点矩形中心中点），不读插槽锚点或已发布曲线；滚动交给 `WorkflowInput.Navigator.CenterOn`，`CenterScroll` 计算目标，越界时按差额延展画布；只平移不改缩放，没有表面时返回 `false`。 | `StandardEx/WorkflowNavigationEx.cs`、`GUI/Events/IWorkflowSurfaceNavigator.cs`、七家 `SurfaceScroller` |
| **否决某一次自带手势**（平移 / 节点拖动 / 插槽连线 / Ctrl+滚轮缩放） | 与上面同一条契约：适配器在动手**之前**路由这一笔按下、读 `e.Handle.PreventDefault`，被否决就不起手势。有隧道相的三家（WPF / Avalonia / Jalium）在隧道相路由一次、句柄存在表面里；WinForms 走 `VisualHost.PreviewPointerPressed` 的隧道相；WinUI / MAUI 由组件转发产出句柄（`RouteComponentPress`）；Razor 在 JS 手势、C# 路由，只能「先问再动手」（`RequestPressVerdict`；Ctrl+滚轮的否决路由并入 `OnWheelZoomRequest`，`RequestWheelVerdict` 保留独立入口）。**同一笔物理按下只能路由一次** | 七家 `WorkflowSurfaceBehavior`（`RouteComponentPress` / `GetPressHandle` / `RouteWheel`）+ Razor `Scripts/veloxdev.workflow.ts` 的 GESTURE VERDICT 段（`RequestPressVerdict` / `RequestWheelVerdict` / `pressWhenAllowed`） |
| **把节点/插槽/树的动作也接成标准事件** | 取该组件的 Helper 并按**能力接口**转型：`((INodeEvents)node.GetHelper())`、`ISlotEvents`、`ITreeEvents`。已实现这几对：`Moving/Moved`、`Resizing/Resized`、`Deleting/Deleted`（node）、`ChannelChanging/Changed`（slot）、`Connecting/Connected`（tree） | `GUI/Events/Node/INodeEvents.cs`、`Slot/ISlotEvents.cs`、`Tree/ITreeEvents.cs` |
| **把模型事件交给宿主**（模型事件由各家宿主接线，不由 Core 统一广播） | ①**有附加属性的六家**（WPF/Avalonia/WinUI/MAUI/Jalium/WinForms）：附加属性 + 绑定 sink —— `behaviors:WorkflowEvents.Node="{Binding NodeEvents}"`（`.Slot` / `.Tree` 同形）；WinForms 的 `Ensure` 由 `WorkflowSurfaceBehavior` 的表面遍历调用；②**Razor**：`WorkflowEvents.Attach(component, sink)` 返回 `IDisposable`。都不含状态事件（`ISlotEvents` 只有 channel） | `GUI/Events/Node/INodeEventSink.cs`、`Slot/ISlotEventSink.cs`、`Tree/ITreeEventSink.cs`、`GUI/Events/WorkflowEventRelay.cs`；七家的 `WorkflowSystem/AttachedBehaviors/WorkflowEvents.cs` |
| **槽口状态变化** | 框架不提供状态配色，也没有 `StateChanged` 事件：`State` 是普通可观察属性，自己拥有的 slot 类可实现生成的 `OnStateChanged(old, new)` partial；`SlotDefaultViewModel` 是 Core 里的 sealed。外观与副作用归宿主视图 | `Interfaces/WorkflowSystem/Components/ISlotComponent.cs`、`WorkflowSystem/Templates/ViewModels/SlotDefaultViewModel.cs` |
| **连线的右键菜单** | **归模板**：条目声明在 `workflow-tree-view` 条目里；WinForms 用 tree 资源的 `VisualContextMenu`（`WorkflowSurfaceBehavior.LinkMenuKey`），`LinkMenuBuilder` 仅作 `ContextMenuStrip` 回落；Jalium 与标记五家一样走 `LinkMenuKey` | [item-template-specifications.md](../specifications/item-template-specifications.md) §五 |
| 右键菜单的请求与开合 | Core 没有菜单事件：适配器从自己的 `PointerPressed(Right, link)` 弹出（模板只声明条目）；宿主在链上更靠前的一级（连线自己）订同一事件并置 `PreventDefault`；开合由适配器置 `WorkflowInput.IsSuspended` | 七家适配器 `WorkflowSurfaceBehavior` |
| **让菜单不活得比它的线久**（Delete 键外的删除也算：Undo、Agent 改树） | 订既有的 `tree.GetHelper().LinkRemoved`，比对是不是自己那份菜单指着的那条，是就关掉并放开挂起。接线在适配层：WPF/Avalonia/WinUI/MAUI/Jalium 在 `WorkflowSurfaceBehavior.LinkMenuKey` 的附着行为；Razor 用组件参数 `LinkMenu` + RenderFragment；WinForms 在 `WorkflowSurfaceBehavior` 自己订阅 | `Templates/Helpers/TreeHelper.Generic.cs`（`OnLinksChanged`） |
| **节点自动布局（可注入阶段）** | 主入口 `node.Arrange(options)`（`WorkflowLayoutEx`）：从 `Parent` 找树，再走 `tree.GetHelper()` 上注册的 `IWorkflowLayoutSolver`。自定义按树注册 `((IWorkflowLayoutHost)tree.GetHelper()).LayoutSolver = new DefaultWorkflowLayoutSolver(myPlanner, myCost)`，或整套替换 `IWorkflowLayoutSolver`。`StartNode` + `Traversal` + `MaxDepth` 限定可动子图。七家全量 Demo 的节点右键菜单「自动布局 / 布局容差」取自 `WorkflowLayoutDemo` | `WorkflowSystem/Layout/`、`Interfaces/WorkflowSystem/Layout/`；展开见 [layout.md](layout.md) |
| 给 AI 工具面加工具 | 在 `WorkflowAgentToolkit` 加私有方法 + `[Description]`，在 `BuildToolRegistrations` 用 `R(...)` 注册描述符，并用 `WorkflowToolCategory` 分类 | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs`；`Agent/Workflow/Functions/WorkflowToolCategory.cs` 的 `WorkflowToolCategory` |

> `NodeHelper<T>` / `SlotHelper<T>` / `TreeHelper<T>` 已实现能力接口，自定义 Helper 继承即得；订阅时转型。
> `IConditionalSlotRegistry` 的 `Providers` / `Register` / `Unregister` 可重写 —— 自定义 Helper 可以换掉枚举器的存放与读取方式。
> `SetHelper` 只重挂生成出来的 `[VeloxProperty]` 枚举器；手写 `Install` 的枚举器要自己重新 `Install` 到新 helper 上。
> ⚠ **Delete 需要一条「焦点路由」，而它和命中是两件事**：Delete 沿焦点元素冒泡，适配器必须①能持有焦点、②悬停在连线上时把焦点收到自己/那个可视对象上；缺②时「悬停后按 Delete」没有任何路由且不报错。完整 demo 有窗口级预览兜底（`MainWindow.OnPreviewWindowKeyDown`），生成工程没有。
> 各家形态：WPF/Avalonia 焦点给画线控件、不可聚焦时退回宿主；WinUI/WinForms 给宿主/画布；Razor 表面根 `tabindex` + 悬停 `FocusAsync(preventScroll: true)`；MAUI 给交互源；Jalium `Focusable` + 悬停收焦点并用 `RequestBringIntoView` 吃掉卷动。取焦点会带来平台把画布卷进视口的连带效应：WPF/Avalonia/Jalium 吃掉 `RequestBringIntoView`，Razor 用 `preventScroll`。⚠ `UserControl` / `Control` 的 `Focusable` 默认 `false`（WPF、Avalonia）：「退回宿主」不生效，WPF/Avalonia 适配器在 Attach 里自己开 `control.Focusable = true`；WinUI 用 `Focus(FocusState)`。
> 🧪 **验证 UI 行为**：桌面用 `Src/Test/Functional/Harness/agent-ui-harness.ps1`（真实输入 + 截图/像素 probe），Razor 用 `Src/Test/Functional/Harness/agent-web-harness.ps1`（CDP，`eval:` 读回数字）；动作、DPI、40 字节 `INPUT`、进程名冲突、窗口标题核对、时序假阴性等纪律见 `Src/Test/README.md` 与脚本头部。`hwheel:` 动词发 `WM_MOUSEHWHEEL` 用于横向滚轮探针（WinUI 把 `DeltaX` 硬报 0；Razor 经 `wheelPixels` 保留 `deltaX` 并传 `RequestWheelScroll`）。Shift+滚轮不需要先 `click:`：七个 Trimmed demo 读轮事件自带的 `Modifiers`。

> `[SlotSelectors]` **不在** `WorkflowSystem` 命名空间下，它在 `Src/Core/VeloxDev.Core/AI/SlotSelectorsAttribute.cs` 的 `SlotSelectorsAttribute`（`VeloxDev.AI`）。
> `AgentContext` / `AgentCommandParameter` 同样在 `Src/Core/VeloxDev.Core/AI/`（`AgentContextAttribute.cs`、`AgentCommandParameterAttribute.cs`），是 AI 工具面的注释面：不加不报错，只是 Agent 读不到参数说明。

---

## 二、官方做法 vs 看着能编译、但错的捷径

下面每一条，走捷径都能编译通过，有些跑起来还像是好的。

| # | 错的捷径 | 为什么错 | 官方做法 | 依据 |
|---|---|---|---|---|
| 1 | 直接改 `node.Anchor.Horizontal`、或对 `node.Anchor` 返回的对象做原地修改 | getter 返回的是按 `Layout.Scale` 折叠后的**临时对象**，写进去就被丢掉 | 走 `node.Anchor = ...` setter（存世界原值），或调 `MoveCommand`/`SetAnchorCommand` | `StandardEx/WorkflowNodeEx.cs`（`StandardSetAnchor` 上方注释）；`Templates/ViewModels/NodeDefaultViewModel.cs` 的 `Anchor` getter |
| 2 | 自己 `Submit` 包住一个内部已经 `Submit` 的操作（典型：`SetSelector`） | 产生嵌套 undo 项，Ctrl+Z 语义崩坏 | 直接调，让内部提交 | `SelectorEx/SlotEnumerator.cs` 的 `SlotEnumerator<TSlot>.SetSelector`；AI 工具面 `SetEnumSlotCollection` 的文档明写「Do NOT wrap it in another Submit here」 |
| 3 | 期望 `Move` / `SetAnchor` / `SetSize` 的**直接调用**能撤销 | 它们本身不入栈；只有适配器手势包装层提交一步 | 单节点/组拖动由 `NodeMoveGesture`（`StandardEx/NodeMoveGesture.cs`）或共享选择拖动在结束/取消时提交；程序化移动需自己提供 `IActionPair` 并 `Submit(...)` | `StandardEx/WorkflowNodeEx.cs` 的 `StandardSetAnchor` / `StandardSetSize` / `StandardMove`；`NodeMoveGesture` |
| 4 | 依赖 `WorkflowGuard.Fail` 在 Release 里挡错误输入 | `[Conditional("DEBUG")]` 把**整个调用点连同消息参数**编译掉。Release 是彻底空操作 | 在调用方自己判断并处理；把它当 debug 断言，不当运行时防御 | `WorkflowGuard.cs` 的 `WorkflowGuard.Fail`（`[Conditional("DEBUG")]`）；`StandardEx/WorkflowSlotEx.cs` 的 `StandardSetChannel` |
| 5 | 手动往 `Helper.VisibleItems` 里塞/删元素 | 空间索引与实际可见集脱钩，之后查询与渲染都不一致 | 改 `Viewport`（同步虚拟化）或 `MarkDirty()`（下一 tick 把虚拟化 + 广播布局送回宿主上下文执行） | `GUI/Virtualization/WorkflowSpatialEx.cs` 的 `VirtualizeCore`；`Templates/Helpers/TreeHelper.Generic.cs` 的 `Update` / `MarkDirty` |
| 6 | 在 `Virtualize` 之外自己写一套「哪些节点可见」的副本 | 副本会漂；`BroadcastVisibleItemLayout` 只对权威 `VisibleItems` 重发 `Anchor`/`Size` | 只用 `VisibleItems` + `VisibleItemAdded/Removed` 事件 | `Templates/Helpers/TreeHelper.Generic.cs` 的 `VisibleItemAdded` / `VisibleItemRemoved` 与 `BroadcastVisibleItemLayout` |
| 7 | 在适配器里重新实现坐标换算（`ToCanvasLocal`/`ClampScrollOffset`/`SlotAnchorFrom*`） | 自己内联会让七家行为各不相同；`WorkflowSurfaceMath` 是唯一的坐标数学 | 调 `WorkflowSurfaceMath` 的静态方法 | `GUI/Math/WorkflowSurfaceMath.cs` 的 `WorkflowSurfaceMath` |
| 8 | 手写一个 ViewModel 但不在构造函数里调 `InitializeWorkflow()` | Helper 永远不会 `Install`，命令与事件全都不工作，且**不报错** | 构造函数第一行 `InitializeWorkflow();` | `Templates/ViewModels/NodeDefaultViewModel.cs` 的 `NodeDefaultViewModel()` 构造函数 |
| 9 | 在 `InitializeWorkflowCore` 里用 `CreateSlotCommand` 挂初始插槽 | 那时 `node.Parent == null`；`StandardCreateSlot` 的幂等守卫也会把重复派发吞掉，队列里留下幽灵 undo 项 | 按生成器的方式：直接 `field.Parent = this; Slots.Add(field);` | `Writers/WorkflowWriter.cs` 的 `GenerateInitializeWorkflowBody` 里 Slot 分支及其上方注释；`StandardEx/WorkflowNodeEx.cs` 的 `StandardCreateSlot` 幂等守卫 |
| 10 | `[WorkflowBuilder.NodeAttribute]` 的类里手写 `Helper` 属性 / `GetHelper()` / `InitializeWorkflow()` / `SetHelper()` | 生成器会再生成一份，直接编译冲突（这条**会**报错，算运气好的） | 只写业务成员，这些留给生成器 | `Writers/WorkflowWriter.cs` 的 `GenerateWorkflowLifecycleBody` |
| 11 | `[VeloxProperty]` 的 slot 成员手写一个名字对不上的后备字段 | 生成器按 `属性名 → _camelCase`（属性形式）或**字段原名**（字段形式）引用，名字对不上 → 生成的初始化代码引用到不存在的成员 | 属性形式：`[VeloxProperty] public partial T X { get; set; }` → 生成器认 `_x`；字段形式：`[VeloxProperty] private T x;` | `Base/Analizer.cs` 的 `GetFieldNameFromPropertyName`；`Writers/WorkflowWriter.cs` 的 `GetPropertyNameFromFieldName` / `GetNodeInitMembers` |
| 12 | 直接改 `CanvasLayout.ActualOffset` / `ActualSize` | 唯一写者是 `Update()`；直接写会被下一次 `Update()` 覆盖，且视图拿到的 `ActualOffset` 与几何脱钩 | 只写 `NegativeOffset` / `PositiveOffset` / `OriginSize` / `Scale` 四者，让 `Update()` 重算 | `GUI/GeometryModels/CanvasLayout.cs` 的 `Update()` 与四个 `On…Changed` partial 钩子 |
| 13 | 顺序颠倒：先读 `ActualOffset` 再写 `Scale`，或忘了 `EnsureNegativeCover` | 折叠负侧内容越出固定负偏移，深缩放（`Scale ≲ 0.4`）下连线**永久截断** —— 七家适配器共同的根因 | 写完 `Scale` → `EnsureNegativeCover(tree)` → 才读 `ActualOffset`/`ActualSize` | `GUI/Math/WorkflowSurfaceMath.cs` 的 `EnsureNegativeCover` 及其上方注释 |
| 14 | 用 `SlotDefaultViewModel` 当模板抄默认 `Channel` | 生成器造的 slot 体默认 `MultipleBoth`，`SlotDefaultViewModel` 默认 `OneBoth`。抄错会让「第二根连线自动删掉第一根」 | 按需求显式设 `Channel` | `Writers/WorkflowWriter.cs` 的 `GenerateSlotBody`；`Templates/ViewModels/SlotDefaultViewModel.cs` 的 `channel` 字段 |
| 15 | 新写一个 slot 实现，anchor 字段用 `new()` 而不是 `new(double.NaN, double.NaN, 0)` | `Anchor` 类本身默认 `0d`，但**只有 slot 约定用 NaN 表示「未测量」**；用 0 会让连线在测量落地前先在原点画一帧再跳走（闪烁），且 node 的 `[DefaultAnchor]` 默认位置会被误判为已就绪 | slot 的 anchor 字段默认 NaN。参考 `Writers/WorkflowWriter.cs` 的 `GenerateSlotBody`（生成器版）与 `Templates/ViewModels/SlotDefaultViewModel.cs` 的 `anchor` 字段（默认实现版）；node 的默认值是 0 或 `[DefaultAnchor]`（`Writers/WorkflowWriter.cs` 的 `GenerateNodeAnchorInitializer`），**不要照抄到 slot 上** | `GUI/GeometryModels/Anchor.cs` 的 `Anchor` 构造（默认 `0d`）；`GUI/Rendering/WorkflowSlotUpdateGate.cs` 的 `IsLinkRenderReady` |
| 16 | 手写 `Targets`/`Sources` 来建连接 | 会漏掉 `LinksMap`、两端 slot 的状态位、以及 undo 项 | 只用两阶段 `SendConnection` / `ReceiveConnection`（**没有**公开的「连这两个节点」API） | `StandardEx/WorkflowTreeEx.cs` 的 `StandardSendConnection` / `StandardReceiveConnection`；`Templates/Helpers/TreeHelper.Generic.cs` 的 `SendConnection` / `ReceiveConnection` |
| 17 | 用值相等比较节点 / 用 `INodeComponent` 当字典键但没给比较器 | 节点/插槽是引用身份；`InputArrival.Source` 与产物表的 Key 都是节点引用 | 用 `WorkflowReferenceEqualityComparer<T>.Instance` | `GUI/Virtualization/WorkflowSpatialEx.cs` 的 `WorkflowReferenceEqualityComparer<T>`；`CompilerEx/Runtime/Model/RuntimeContext.cs` 的 `_outputs` |
| 18 | 深拷贝 `CanvasLayout` 以外的几何记录后当状态保存 | `Anchor`/`Size` 的折叠临时对象带 `_owner`/`_collapseScale`；序列化靠它们回写原值 | 需要克隆走 `Clone()`；需要保存走序列化钩子 | `GUI/GeometryModels/Anchor.cs` 的 `_collapseScale` / `_owner` 与三个序列化钩子 |
| 19 | 在 `ReceiveAsync` 里想读写「共享变量」，却发现 `context` 上没有 `Set`/`TryGet` | `ReceiveAsync` 收的是 `ITaskContext`，它只有 `Input`、`Attempt`、`CurrentOrder`、`Status` 和继承来的边语义（`Interfaces/WorkflowSystem/Execution/ITaskContext.cs`）。`Set`/`TryGet` 在 `ISharedVariables` 组合面（`CompilerEx/Runtime/Contracts/IRuntimeContext.cs`），编译运行时实际对象同时实现它 | `ctx is ISharedVariables shared` 后调用；不需要额外 attach | 同上 |
| 19b | 在 `ReceiveAsync` 里改共享状态，并指望它只属于自己这条分支 | 扇出分支**是并发交错的**（执行器一轮驱动一批就绪节点）：`Input`/`Result`、重定向旗标、报告级别由每分支的 `BranchRuntimeContext` 隔离，但**黑板 `Set`/`TryGet` 仍然共享** —— 按契约它就是全跑共享的，两个分支写同一个键是**竞态** | 分支私有的东西放 `Result` 或自己的字段；`Set`/`TryGet` 只放「整个运行共享」的状态 | `CompilerEx/Runtime/Model/BranchRuntimeContext.cs`；[compiler-execution.md](compiler-execution.md) §一/§三 |
| 20 | 在适配器里 `new` 一个自己的 Tree/Node | 视图必须绑定到**已经 `InitializeWorkflow()` 过**的组件；适配器只负责视图池化与几何 | 组件由用户 ViewModel 层提供，适配器只消费 | `Templates/ViewModels/*.cs` 的构造即 `InitializeWorkflow()` |
| 21 | `[SlotSelectors]` 标了却还想让 Agent 用 `PatchNodeProperties` 改它 | 工具面**主动拒绝**并指向专用工具 | 用 `SetEnumSlotCollection` | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/Functions/Patching/WorkflowPropertyPatchPolicy.cs` 的 `RejectProperty` |
| 22 | 连线视图在悬停时取键盘焦点（为了让 Delete 生效），却不拦平台随之而来的「把焦点元素滚进视口」 | 连线视图的框往往是**整块画布大小** ⇒ 焦点一落上去，滚动容器就把画布跳一段。三家机制不同：Avalonia 是 `ScrollViewer.BringIntoViewOnFocusChange`（默认 true）、WPF 是 `RequestBringIntoView`、Jalium 是平台的安全区/软键盘事件分支延迟发的 `BringIntoView`（**极小概率**：需「表面持有焦点 + 该事件 + 其后一次布局」同时成立） | 在**该视图自己**身上吃掉这条请求（`AddHandler(RequestBringIntoViewEvent, …, e => e.Handled = true)`；Jalium 那种要按 `TargetObject == this` 收窄）。**不要**关掉整块画布的自动滚进视口 —— 节点卡里输入框的同类请求仍该生效 | 七家非 Trimmed demo 的实测见各自 `adapters/<平台>.md` §五；Avalonia 的因果 A/B 与 Jalium 的 IL 级机制链都记在那里 |
| 23 | 在节点里 `Warn(...)` 一句，以为它像 `Error(...)` 一样会停住整轮（或反过来：`Error(...)` 一句以为只是记个日志） | 两档不同：`Warn` **完全不影响控制流**（值照传、连 `ResolveRedirect` 都不问）；`Error` 与未捕获的异常是**停止** —— 没人能处理就结束整轮（`CurrentOrder = -1`、`EndedWithError`）。 | 只是想说句话 → `Log`；想记一笔让宿主看得到但不打断 → `Warn`/`WarnAsync`；这一步失败、整轮该停 → `Error`/`ErrorAsync`；想改路线而不是停 → 实现 `OnResolveRedirect` partial | `CompilerEx/Runtime/RuntimeEngine.cs` 的 `RunExecuteAsync`、`CompilerEx/Runtime/Model/DefaultNodeDriver.cs` 的 `DriveAsync`；[compiler-execution.md](compiler-execution.md) §六 |
| 25 | 自己写一个 `IRuntimeContext` 实现（或从别处拿一个），指望暂停 / 观察 / 重试 / 错误 sink / 补偿 / 宿主重定向照旧生效 | 这些是 `IRuntimeServices` 的宿主能力，引擎从 context 上的该接口读取；只实现节点组合面而不实现 `IRuntimeServices` 时这些能力不存在，也没有隐式具体类转型 | 需要可选能力就实现 `IRuntimeServices`（`RuntimeContext` 已实现），或由 DI 作用域填充；节点面只实现实际读取的组合接口 | `CompilerEx/Runtime/Contracts/IRuntimeServices.cs`；`CompilerEx/Runtime/Model/RuntimeContext.cs` |

| 26 | 把「容忍多近才不动」「钉住不移动」写进 `TileSeparationStage` 的分支 | 产品规则就绑死在一个阶段上，未来换分层方案时无法整体替换；硬违规与软对齐的边界也会散在代码里 | 实现 `IWorkflowLayoutPositionPolicy`，由 `TileSeparationStage` 构造函数注入；硬违规仍由阶段强制修复 | `Src/Core/VeloxDev.Core/WorkflowSystem/Layout/TileSeparationStage.cs` 的 `_policy.ShouldApply`；`TolerancePositionPolicy.cs` |
| 27 | 在布局目录里写 `namespace VeloxDev.WorkflowSystem.Layout` | 这个命名空间段会盖住 MAUI 的 `Layout` 类型 —— 适配器文件在 `VeloxDev.WorkflowSystem.ViewHosting` 下裸用 `Layout`，编译报 CS0118，而错误全落在适配器里 | 契约与实现都用 `namespace VeloxDev.WorkflowSystem`；目录仍叫 `Layout/` | `Src/Adapters/VeloxDev.MAUI/WorkflowSystem/ViewHosting/ViewContainer.cs`、`ViewLinkLayer.cs`；[layout.md](layout.md) §一 |
| 28 | 还原快照时用 `Type.GetType` / `Activator.CreateInstance` / JSON 类型名自己激活组件 | 绕开归档闭世界：文档能命名任意类型，裁剪/AOT 下也不成立 | 实现或使用 `IComponentFactory`；默认工厂只查归档登记表、容器和生成的 reader。不可信文档再传 `SnapshotRestoreOptions.AllowedTypeKeys` | `Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Snapshots/IComponentFactory.cs`、`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Snapshots/DefaultComponentFactory.cs`；[compiler-execution.md](compiler-execution.md) §十四 |
| 29 | 把 helper 的字段/属性也塞进快照，期望还原后原样保留 | 快照只写组件的拓扑无关状态与 helper 类型键；helper 状态不进文档 | helper 的行为在 `Install` / 构造函数里重建；需要外部配置就在容器里注册它，由 `DefaultComponentFactory` 取 | 同上；`SnapshotComponent.HelperTypeKey` |
| 30 | 在 `Committing` 之后（或恢复看到 `Committing` 时）调 `RollbackAsync` | 持久决定点已经写下，回滚会与恢复的提交互相打架，效果可能被撤销两次或留下半提交 | 决定点之前才回滚；之后只重试 `CommitAsync`。`Committed` 记录不许再回滚，只能走 `ICompensator` | `Interfaces/WorkflowSystem/Execution/Transactions/TransactionState.cs`；[transactions.md](transactions.md) |

---

## 三、步骤清单

### 3.1 加一个新节点类型（最常见的路径）

生成器会补全命令、`Helper` 属性、生命周期三件套，**你只写业务**。

1. **建文件**：任意 `.cs`，类必须 `partial`，加特性：
   ```csharp
   [WorkflowBuilder.NodeAttribute<MyNodeHelper>]
   public partial class MyNodeViewModel { ... }
   ```
   `THelper` 约束是 `where T : INodeHelper, new()`（`Templates/WorkflowBuilder.cs` 的 `WorkflowBuilder.NodeAttribute<T>` 上那条 `where`）—— **必须有公开无参构造**。
2. **槽位声明**（`[VeloxProperty] public partial TSlot X { get; set; }` 或 `[VeloxProperty] public partial SlotEnumerator<TSlot> X`）—— 类型决定生成器怎么挂它（`Writers/WorkflowWriter.cs` 的 `GetNodeInitMembers`）。
3. **可选**：`[DefaultAnchor(...)]` / `[DefaultSize(...)]`，会被烘进后备字段初始化器（`Writers/WorkflowWriter.cs` 的 `GenerateNodeAnchorInitializer` / `GenerateNodeSizeInitializer`）。写成子类、由基类带 `[WorkflowBuilder.NodeAttribute]` 时，默认值走 `InitializeWorkflowCore` 覆写（同文件的 `GenerateNodeDefaultsOnlyOverrideBody`）——**基类必须有公开无参构造**。
4. **写 Helper**：`partial class MyNodeHelper : NodeHelper<MyNodeViewModel>`（或 `NodeHelper`），重写 `ReceiveAsync`（返回 `null` 就是静默断链）。边校验走生成的 `OnCompileValidateEdge` / `OnRuntimeValidateEdge` partial。helper 侧的自由模式入口是 `INodeFreeMode`（`NodeHelper<T>` 已实现，默认 `null` = 没有意见）：`ValidateEdgeAsync` / `ResolveRedirectAsync` / `GetRouteTableAsync` / `ResolveRouteKeyAsync` / `GetJoinPolicy` / `GetLoopPolicy`。父类在 `Templates/Helpers/NodeHelper.Generic.cs` 的 `NodeHelper<T>`。
5. **给 AI 面加注释**（可选）：类与方法加 `[AgentContext(...)]`、命令参数加 `[AgentCommandParameter(typeof(T))]`。
6. **验证**：`Move`/`SetAnchor`/`SetSize` 不撤销是正常的；`CreateSlotCommand`/`DeleteCommand` 撤销正常才算挂对。

**联动清单**：见 §四。

### 3.2 加一个新插槽类型

1. `[WorkflowBuilder.SlotAttribute<MySlotHelper>] partial class MySlotViewModel`（`Templates/WorkflowBuilder.cs` 的 `WorkflowBuilder.SlotAttribute<T>`）。
2. Helper 继承 `SlotHelper<MySlotViewModel>`（`Templates/Helpers/SlotHelper.Generic.cs` 的 `SlotHelper<T>`），一般只要重写 `Install`/`Uninstall` 做订阅。
3. 显式设默认 `Channel` —— 生成器默认 `MultipleBoth`（`Writers/WorkflowWriter.cs` 的 `GenerateSlotBody`）。
4. 若要让节点默认带这种 slot，改节点的 `CreateSlotComponent<T>()` 覆写（生成器在 `WorkflowWriter.cs` 的 `GenerateNodeBody` 里生成它，回退到 `SlotDefaultViewModel`）。

### 3.3 加一个条件插槽选择器（端口数随数据变）

1. 写 Provider：`ISlotProvider` 返回 `SlotDefinition(value, label)`（`Interfaces/WorkflowSystem/Providers/ISlotProvider.cs`、`SelectorEx/SlotDefinition.cs` 的 `SlotDefinition`），或直接用一个 `enum`/`bool` 的 `Type` / 类型全名字符串。
2. 在节点上声明：
   ```csharp
   [VeloxProperty]
   [SlotSelectors(typeof(MyEnum))]
   public partial SlotEnumerator<SlotViewModel> InputSlots { get; set; }
   ```
3. **不要**手写后备字段以外的初始化：`InitializeWorkflow` 会 `field.Install(this, "InputSlots")`（`Writers/WorkflowWriter.cs` 的 `GenerateInitializeWorkflowBody`）。
4. `SetSelector` 三种入参形态：`Type`（enum/bool）、全名 `string`、`ISlotProvider`（`SelectorEx/SlotEnumerator.cs` 的 `SlotEnumerator<TSlot>.SetSelector`）。
5. **撤销语义**：`SetSelector` 自提交一对 undo；选择器类型内部再改值属于 live state，不是时间线点。
6. **已知延迟**：`[SlotSelectors]` 属性的 slot-anchor 通知**故意晚一帧**，等容器生成完再发。
7. **枚举成员走 `SlotEnumerator.EnumMembersOf`**。`Enum.GetValues(Type)` 带 `RequiresDynamicCode`：AOT 下 `SetSelector` 直接抛 `NotSupportedException: '…[]' is missing native code or metadata` —— **有 slot selector 的工作流树在 NativeAOT 下根本建不起来**。`GetValuesAsUnderlyingType` 要 .NET 8、`Enum.GetValues<T>()` 要 .NET 5，而本程序集含 `netstandard2.0`；实现走无标注的 `GetNames` + `Parse`，顺序与 `GetValues` 一致（`SlotEnumeratorTests.SlotsComeOutInTheOrderEnumGetValuesProduces` 钉住，含 `|` 拼出的 flags 枚举）。
8. **`SetSelector` 的 `string` 重载仍然不安全**：它走 `Type.GetType(全名)`（`SelectorEx/SlotEnumerator.cs` 的 `SetSelector` 里 `string s => Type.GetType(s)` 那一支），是 IL2057 —— 裁剪器无法保证那个类型还在。要 AOT 就用 `Type` 或 `ISlotProvider` 形态，别传字符串。

### 3.4 加一个自定义 Link 类型

- **全局替换**（所有连接都用它）：重写 `TreeHelper<T>.CreateLink(sender, receiver)`（`Templates/Helpers/TreeHelper.Generic.cs` 的 `CreateLink`）。
- **拖拽预览连线**：重写 `TreeHelper<T>.CreateVirtualLink()`（`Templates/Helpers/TreeHelper.Generic.cs`）；容器树注册 `ITreeScopeHandler.CreateVirtualLink` 即可接管（`Hosting/Handlers/Tree/ITreeScopeHandler.cs`）。默认返回 `LinkDefaultViewModel` 与两个无父节点的 `SlotDefaultViewModel`。
- 新 Link 的视图首行必须过门：`if (DataContext is ILinkComponent link && !link.IsRenderReady()) return;`（`GUI/Rendering/WorkflowLinkRenderEx.cs` 的 `IsRenderReady`）。

### 3.5 加一个自定义 Tree

`[WorkflowBuilder.TreeAttribute<MyTreeHelper>]`，Helper 继承 `TreeHelper<MyTreeViewModel>`。**注意选哪个构造**（`Templates/Helpers/TreeHelper.Generic.cs`）：`TreeHelper()` 关虚拟化也不起 10fps tick；`TreeHelper(cellSize)` / `TreeHelper(cellSize, prefetchRange)` 开虚拟化并启动 Tick `"TreeHelper"`（单参静态预取范围默认 0（关闭静态范围扩展），默认网格 200）。自定义 Helper 要虚拟化就必须 `useVirtualization = true`、调 `tree.EnableMap(CellSize, VisibleItems)` 并 `tree.SetVirtualizePrefetch(PrefetchRange)`（参考 `Install`），未启用时直接调 `Virtualize` 抛 `ArgumentNullException`（`GUI/Virtualization/WorkflowSpatialEx.cs` 的 `VirtualizeCore`）；画布平移预取由 `PrepareVirtualizePanPrefetch` 读取 `helper.Viewport` 作为上一视口，所以自定义 Helper 的 `Viewport` 要与 `Virtualize` 同步更新。每次 `Install` 取当时的 `SynchronizationContext.Current` 作为 tick 送回目标（`Uninstall` 清掉）；在非 UI 线程装时用 `new TreeHelper<T>(cellSize).SetSynchronizationContext(ctx)`，显式值（含 null）跨安装保留。

### 3.6 加一个分支路由节点

1. 在 `[WorkflowBuilder.Node]` 节点上实现生成的 partial（或手写 `IEngineSignalHandler`）：
   - `OnProvideRouterContext(..., ref AsyncSignalResult<RouteTable?> result)` → `key → 下游节点列表`；
   - `OnCompileResolveRouteKey` / `OnRuntimeResolveRouteKey` → 编译期/运行期给的 key。
2. **静态 vs 动态不是靠 `RouterCompileMode` 字段决定的** —— 编译器看 `CompileResolveRouteKey` 的答案是否 `null`（`CompilerEx/Compile/CompilerViewModel.Plan.cs` 与 `GraphPlanEmitter`）；`WorkflowCompileOptions.RouteKeyResolver`（`Func<INodeComponent, Task<object?>>`）可以覆盖这次查询。想静态就在编译期返回当前选中的 key；想动态就在编译期返回 `null`。
   `RouterCompileMode` 枚举（`CompilerEx/Compile/Contracts/RouterCompileMode.cs` 的 `RouterCompileMode`）是给你自己的节点/Agent 面做标签用的，**Core 编译器从不读它**。
3. **同一个 key 指到多个下游 = fan-out**：编译器给这些边都写同一个 `PlanEdge.RouteKey`，执行器按运行期 key 选择激活的边，就绪批次并发驱动。
4. **一个 key 只通向一个下游**时是普通选择边；静态 key 会在编译期裁掉不匹配的下游（它们不在计划里）。
5. Terminal 角色下路由表会被裁到锥内（`CompilerViewModel.Reverse.cs` 的 `BuildAncestorConeAsync` 只保留锥内分支）。

### 3.7 加一个可重定向节点

实现生成的 `OnResolveRedirect` partial（或手写 `IEngineSignalHandler`），返回**计划里的任意节点**（`INodeComponent?`）；执行器按组件表映射成引擎 id。

- 目标不在计划里、或没有计划条目时以 `RedirectUnsupported` 拒绝并写一行日志。
- **循环计划按区域决策**：目标区域必须是失败节点最内层区域或它的祖先，接受后映射到该区域 header、重置该子树并从第 0 轮重开；兄弟、后代、循环内跳外以 `RedirectUnsupported` 带 `[target-region=…] [failing-region=…]` 拒绝。失败节点与目标都在循环外时沿用前向骨架（不含回边）的支配点规则。
- 单次运行最多 `MaxRedirects = 50`（`GeneralGraphExecutor` 内的常量）。
- 重置作用域内已登记的节点补偿按台账逆序执行；作用域外上游的产物重新投递给入口边。每次接受 `Attempt++`（pass epoch），执行记录按新 epoch 失配。
- **`Error` 与未捕获的异常会来问你**（`Warn` 不会 —— 那只是一行日志，运行照常走）：执行器发 `ResolveRedirect` 信号要目标（`RuntimeContext.cs` 的 `Error`；抛异常那支在 `DefaultNodeDriver.DriveAsync` 的 catch，重试耗尽后）。返回 `null` = 不重定向，值照常往下走、链条继续。

### 3.8 加一个网格装饰器 / 小地图

实现 `IWorkflowGridDecorator`（`ScrollOffsetX/Y`、`ContentOffsetX/Y`、只读 `RulerBand`）或 `IWorkflowMinimapOverlay`（额外 `ViewportWidth/Height`、`WorkflowTree`、`IsMinimapVisible`，以及 `AvailableRight/Top/Bottom` 与 `MinimapMargin`）。
- 网格装饰器有独立悬浮刻度层时，给它设约定名 `PART_RulerOverlay`（MAUI 用 `ClassId`）。表面行为在装饰器视觉树里查询并托管（桌面插进 `ScrollViewer` 模板根的内容呈现器之后、滚动条之前；Jalium/MAUI 放进 `ScrollViewer` 内容层并按滚动偏移反向平移；Razor 的刻度 DOM 放进 `.veloxdev-wf-scroll` 由 JS 钉在视口）；找不到模板槽位时把刻度层裁剪到视口减滚动条；找不到约定名时不裁剪装饰器（它包着 ScrollViewer，裁剪会连带剪掉滚动条）。
- `WorkflowSurfaceMath` 里已备好小地图数学：`MinimapFit` / `MinimapLocal` / `MinimapViewportRect` / `MinimapToCanvasLocal` / `MinimapToScroll`（`GUI/Math/WorkflowSurfaceMath.cs` 的这五个同名方法）—— 别自己推。
- 小地图的绘制钩子：适配器类暴露 `protected virtual DrawMinimap(...)`，参数带 Core 的 `MinimapDrawContext`（树、内容/视口/选区包围盒、节点与预映射矩形、拟合变换、圆角、可用右上角）；模板只覆写并默认 `base`。默认绘制必须用 `context.GetMinimapRect(minSize)` 定位，命中/拖拽也用它的小地图矩形。组选框是默认绘制的一部分：适配器与模板在 `context.HasSelectionFrame` 时用 `MappedSelection` 绘制；配色属性 `SelectionFill` / `SelectionStroke` / `SelectionStrokeThickness`（MAUI 为 `SelectionFillColor` 等，Razor 为字符串参数）带默认蓝色值，可覆盖样式而不是开关。七家签名见 `memory/modules/Templates/architecture.md` §六·轴 3。
- `RulerBand` 要转发给 `WorkflowSpatialEx.SetVirtualizeInset`，否则有标尺的那条边上的节点看不见。

### 3.9 加一家新平台适配器

**每家的做法、平台硬限制与刻意背离见 `adapters/<平台>.md`；新增适配器以 `skills/veloxdev-create-workflow/references/practices/new-adapter.md` 为准。**

**契约（新增一家必须遵守的共性）：**

1. **七个视图角色**：画布宿主、画布变换、视图池、节点拖拽、插槽连接、插槽布局、网格装饰器/小地图。
   逐角色职责表与既有各家的对应类，见 `skills/veloxdev-create-workflow/references/practices/view-layer.md`（七角色表）。
2. **绑定挂在 `DataTemplate` 根上**，附着属性名与 `PART_*` 命名约定见同一份 `view-layer.md`。
3. **`Viewport` 是画布局部坐标，只有适配器写它**；写完同步触发虚拟化（`Templates/Helpers/TreeHelper.Generic.cs` 的 `OnViewportChanged`）。
4. **连线视图首行必须过渲染就绪门**：`if (DataContext is ILinkComponent link && !link.IsRenderReady()) return;`（`GUI/Rendering/WorkflowLinkRenderEx.cs` 的 `IsRenderReady`）。NaN 锚点 = 未测量，这是**跨平台统一**的机制。
5. **插槽锚点写入用 Core 提供的三个函数之一**（按你测量到的坐标系选）：`SlotAnchorFromVisualCenter` / `SlotAnchorFromNode` / `SlotAnchorFromCanvasLocal`（`GUI/Math/WorkflowSurfaceMath.cs` 的这三个同名方法）。WinForms 的 `WorkflowSlotLayoutBehavior` 不走这三个函数：它把可视元素中心经 `PointToSurface`/`PointFromSurface` 换算到坐标宿主（默认最近的视觉 `Canvas`）后写 `Anchor`。
6. **滚轮方向统一：上滚 = 放大**。六家用 `Scale` 坍缩因子：放大即 `Scale *= 1/1.1`（夹在 `[0.1, 10]`；写反成 `delta > 0 ? 1.1 : 1/1.1` 会把方向弄反）。WinForms 视觉相机是**实际缩放**：上滚 `zoom *= 1.1`。两者手指方向一致。
7. **一次缩放的提交顺序**：枢轴 → `Scale` → `EnsureNegativeCover` → 重布局 → `PivotCenterScroll` → `ClampScrollOffset`（`GUI/Math/WorkflowSurfaceMath.cs` 的 `EnsureNegativeCover` 的时序约束）。
8. **既有默认实现可以直接复用**：`TreeDefaultViewModel` / `NodeDefaultViewModel` / `SlotDefaultViewModel` / `LinkDefaultViewModel`（`Templates/ViewModels/`）。一家适配器**不需要**定义新的 ViewModel 类型。
9. **适配器不引用其它适配器**，也没有共享适配器基类 —— 七家各写各的（`Src/Adapters/VeloxDev.*/WorkflowSystem/AttachedBehaviors/`）。能从自家平台 API 拿到的东西不要去 Core 里加开关。
10. **视口位置必须成对：滚动时写回，挂树时恢复。** 写回用 `WorkflowSurfaceMath.ViewportOffsetFromScroll`（画布局部坐标），恢复用 `ViewportRestoreScroll` + `ClampValue`，二者互逆。只写不恢复，宿主加载后停在原点；只恢复不写，存下来的是空。判据用 `HasViewportRestore`（默认 (0,0) 与亚像素不算）。
    **时序是硬要求**：适配器自己第一次 `Refresh`/`UpdateVisibleRegion` 会用控件当前（还没滚过去的）位置**覆盖** `ViewportOffset`，捕获必须在它之前。参考实现见七家各自的 `CaptureViewportRestore` + 一个延后队列（`Dispatcher`/`DispatcherQueue`/`MainThread`/`BeginInvoke`/`OnAfterRenderAsync` 各按平台）；每次换树只恢复一次，用树引用去重（`LastRestoreTree`）。
    **适配器不做「没存档就居中」** —— 那是宿主的 UX 决定。

**注册在哪：**

| 要注册的东西 | 位置 |
|---|---|
| 适配器项目本身 | `VeloxDev.slnx`，以及 `Src/Adapters/VeloxDev.<平台>/` |
| 七家对齐的参考实现 | `Src/Adapters/VeloxDev.{WPF,Avalonia,WinUI,MAUI,WinForms,Razor,Jalium}/WorkflowSystem/AttachedBehaviors/` |
| `dotnet new` 模板包 | `Src/Templates/VeloxDev.<平台>.Templates/working/content/` 下的一组模板：`workflow-tree-view`、`workflow-node-view`、`workflow-slot-view`、`workflow-link-view`、`workflow-grid-decorator`、`workflow-minimap-overlay`、`workflow-template-selector`（各含 `.template.config/template.json`） |
| 可运行 demo | `Examples/Workflow/<平台>/` 与 `Examples/Workflow/<平台> Trimmed/`（完整版与 Trimmed 各一套），共享 `Examples/Workflow/Common/Lib/` |
| Skill 里的平台页 | `skills/veloxdev-create-workflow/references/practices/gui/<平台>.md`（文件名必须与 `adapters/<平台>.md` 对齐） |

> **注意**：本表只列**本仓库自己的**注册位置；`Docs/` 文档站点不在本仓库（`.gitignore` 排除 `/Docs/`）。

**模板包的既有约定**（新一家要照抄）：`identity` = `VeloxDev.<平台>.<模板名>`，`shortName` = `<平台小写>-v-<后缀>`（如 `wpf-v-decorator`），`sourceName` = `TemplateClass`，`primaryOutputs` 指向被替换的源文件。样例：`Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-grid-decorator/.template.config/template.json`。

### 3.10 加一个布局阶段

1. 实现 `IWorkflowLayoutStage`（`Name` + `Execute(state, context)`）。
2. 在 `IWorkflowLayoutPlanner.CreateStages(problem, options)` 里按问题/选项决定是否加入；默认规划器返回 `[new HierarchyAlignmentStage(), new TileSeparationStage(policy)]` —— 前者写规范位置（扇出组、扇入合流点、单子边），后者只解冲突。
3. 只写自己负责的数组：位置是 `X`/`Y`，分层/排序/走线用预留的 `Rank`/`Order`/`RouteX`/`RouteY`。pinned 节点一律不写。
4. **不读模型**：`Problem.Nodes`/`Edges` 是快照，`Problem.Sources` 只给 applier；cost 也只读 solved 数组（不读视图已发布曲线）。
5. 并行只能按不相交的 band 分；跨 band 的只读值（如水平软目标）要在并行循环**之前**算好。
6. 测试放 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/Layout/`，用 `LayoutTestKit` 建树，不碰适配器。

---

## 四、联动清单（加一个 X 时必须同步修改的所有位置）

**漏一处通常不报错，只是静默少一个能力。**

### 4.1 加一种**节点/插槽/连线类型**（用户扩展路径）

生成器会自己发现 —— 只要类上挂了四个 `[WorkflowBuilder.*]` 之一，它就在生成范围内。**你不需要注册任何东西**。但是：

- [ ] 类的 `THelper` 必须满足 `where T : IXxxHelper, new()` —— 有公开无参构造。
- [ ] 类必须 `partial`，且构造函数里调 `InitializeWorkflow()`（用生成器时由生成器给，手写时必须自己写）。
- [ ] `[VeloxProperty]` 的 slot 成员命名必须让生成器能推出后备字段（§二 #11）。
- [ ] 要进 AI 工具面：加 `[AgentContext]` / `[AgentCommandParameter]`（`Src/Core/VeloxDev.Core/AI/`）。
- [ ] 要进 demo：`Examples/Workflow/Common/Lib/` 加 ViewModel，各平台 demo 加对应视图 + `dotnet new` 模板。

### 4.2 加**一种新的核心组件种类**（几乎不该做；要做就是大改）

这类改动**必须在下面每一处同步**，否则静默少能力：

- [ ] 新接口 + Helper 接口：`Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/`（按层放子目录，见 `Interfaces/architecture.md`）
- [ ] 默认实现：`Src/Core/VeloxDev.Core/WorkflowSystem/Templates/ViewModels/` 与 `Templates/Helpers/`
- [ ] `StandardEx/` 的扩展方法文件
- [ ] 新特性：`Src/Core/VeloxDev.Core/WorkflowSystem/Templates/WorkflowBuilder.cs`
- [ ] **生成器的触发列表**：`Src/Generators/VeloxDev.Core.Generator/Base/Analizer.cs` 的 `TriggerAttributes` —— 加新特性要加一条，否则**整个生成器对新类型完全无感，且不报错**
- [ ] **生成器的几个 `switch`**：`Writers/WorkflowWriter.cs` 的 `GetWorkflowInterfaceName`、`GetWorkflowHelperInterfaceName`、`GenerateBody` 的 `case 1..4`—— 目前的 `int WorkflowType` 编码是 1=Tree/2=Node/3=Slot/4=Link，硬编码在 `Analizer` 的特性名匹配里
- [ ] `Writers/WorkflowWriter.cs` 的 `IsWorkflowViewModelAttribute`（按字符串 `Contains("WorkflowBuilder.XxxAttribute")` 匹配）
- [ ] `WorkflowWriter.cs` 的 `CheckBaseClassForWorkflowInfrastructure` / `HasIdentifiableInfrastructure`（决定子类是否只生成 `EnsureComponentHelper` 覆写）
- [ ] 七家适配器的 `WorkflowSystem/AttachedBehaviors/`（六家另在 `WorkflowSystem/ViewHosting/` 实现视图池层，Razor 除外）
- [ ] `Src/Templates/*` 七套模板包
- [ ] `memory/modules/WorkflowSystem/adapters/*.md` 七份

### 4.3 加**一家新平台适配器**

- [ ] `Src/Adapters/VeloxDev.<平台>/WorkflowSystem/AttachedBehaviors/`（七个角色对应的类）
- [ ] 若这家要接 Core 视图系统：在 `WorkflowSystem/ViewHosting/` 实现各窄层（Factory / Container / Arranger / Scheduler / Diagnostics / PoolPolicy / LayerPolicy / LinkLayer / MeasureHost），再用 `ViewSourcePipeline : ViewSourcePipelineCore<…>` 闭合；池/active/pending 的簿记不要在本家复制，见 [view-hosting.md](view-hosting.md)
- [ ] `VeloxDev.slnx` 注册项目
- [ ] `Src/Templates/VeloxDev.<平台>.Templates/working/content/` 下的一组模板（缺文件 ≠ 无差异）
- [ ] `Examples/Workflow/<平台>/` + `Examples/Workflow/<平台> Trimmed/`
- [ ] `skills/veloxdev-create-workflow/references/practices/gui/<平台>.md`
- [ ] `memory/modules/WorkflowSystem/adapters/<平台>.md`（文件名与上一行对齐）
- [ ] **不要**因此改 Core —— 契约在 Core 里已经收齐（`WorkflowSurfaceMath`、`IWorkflowGridDecorator`、`IWorkflowMinimapOverlay`、`WorkflowSlotUpdateGate`）。平台差异在适配器里消化。

### 4.4 加一个**编译/运行期语义**

- [ ] 结果型信号 partial（`OnProvideRouterContext` / `OnResolveRedirect` / …）或 `IEngineSignalHandler`，或实现 `IRuntimeContext` 的某个组合面（`CompilerEx/` 的 Contracts 目录）
- [ ] 计划模型若需新字段：`CompilerEx/Compile/Model/` 的 `GraphPlan` / `NodePlan` / `PlanEdge` / `LoopRegion`
- [ ] **`GeneralGraphExecutor` 的调度/区域/重定向分支**：`CompilerEx/Runtime/Plan/GeneralGraphExecutor.cs` —— 新结构要接进就绪评估、输入合成与检查点
- [ ] **`Context` 契约**：`CompilerEx/Runtime/Contracts/IRuntimeContext.cs` 与 `CompilerEx/Compile/Contracts/ICompileContext.cs` 加成员会影响所有实现
- [ ] `VeloxDev.Core.Test/WorkflowSystem/CompilerEx/` 的探针节点（`ProbeNodes.cs`）
- [ ] AI 工具面的 `CompileWorkflow` / `InspectPlan` / `InspectEngineGraph` / `GetCompileStatus`（`Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Compiler.cs`）—— 它们读最近一次编译产物与计划

### 4.5 加一个 **AI 工具**

- [ ] `WorkflowAgentToolkit` 加方法并在 `BuildToolRegistrations` 注册描述符
- [ ] `WorkflowToolCategory` 加/选分类（`.../Functions/WorkflowToolCategory.cs`）
- [ ] `AgentContextCollector` 若要暴露新的元数据
- [ ] `WorkflowAgentContextProvider`（`Agent/Workflow/WorkflowAgentContextProvider.cs`）按 `(_scope.ContextKey, _scope.ToolCatalogVersion)` 缓存渲染；`ContextKey` = `Version` + 选区 revision

---

## 五、几个「以为能改、其实不该改」的地方

1. **`WorkflowSlotUpdateGate` 的 NaN 判定不要改成本地化条件**（比如按平台加开关）。它是跨七家统一的渲染时序机制（`GUI/Rendering/WorkflowSlotUpdateGate.cs` 的 `WorkflowSlotUpdateGate` 类声明上方长注释）。
2. **`ClampScrollOffset` 的正负边缘不对称是刻意的**：负边缘返回「增长后的量」，让调用方的正向滚动抵消这次平移（`GUI/Math/WorkflowSurfaceMath.cs` 的 `ClampScrollOffset` 及 `OvershootGrowth`）。
3. **`CanvasLayout.OnCollapsePivotChanged` 与 `OnZoomCenterChanged` 是故意空的**（`GUI/GeometryModels/CanvasLayout.cs` 的同名两个 partial 钩子）：`CollapsePivot` 由适配器在同一次缩放手势里紧挨着 `Scale` 写入，重算会打断这个序列。
4. **`RouterCompileMode` 不是开关**（见 §3.6）。
