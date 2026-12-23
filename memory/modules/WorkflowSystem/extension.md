# WorkflowSystem 扩展

> 配套阅读：`architecture.md`（本目录）；平台差异见 `adapters/<平台>.md`；连接/视图层的**逐平台做法**见
> `skills/veloxdev-create-workflow/references/new-adapter.md` 与 `references/view-layer.md`。

---

## 一、扩展点地图

| 我想加 | 官方挂点（具体成员） | 位置 |
|---|---|---|
| 一种新节点 | `[WorkflowBuilder.NodeAttribute<THelper>]` + 重写 `THelper.ReceiveAsync` | `Templates/WorkflowBuilder.cs` 的 `WorkflowBuilder.NodeAttribute<T>`；`Interfaces/WorkflowSystem/Components/Helpers/INodeHelper.cs` 的 `ReceiveAsync` |
| 一种新插槽 | `[WorkflowBuilder.SlotAttribute<THelper>]` | `Templates/WorkflowBuilder.cs` 的 `WorkflowBuilder.SlotAttribute<T>` |
| 一种新连线 | `[WorkflowBuilder.LinkAttribute<THelper>]`；或在 TreeHelper 重写 `CreateLink` 统一换 | `Templates/WorkflowBuilder.cs` 的 `WorkflowBuilder.LinkAttribute<T>`；`Templates/Helpers/TreeHelper.Generic.cs` 的 `CreateLink` |
| 自定义整棵树 | `[WorkflowBuilder.TreeAttribute<THelper>]`（拖拽预览连线走 `TreeHelper<T>.CreateVirtualLink()`） | `Templates/WorkflowBuilder.cs` 的 `WorkflowBuilder.TreeAttribute<T>`；`Templates/Helpers/TreeHelper.Generic.cs` 的 `CreateVirtualLink` |
| 连接规则 | 重写 `TreeHelper<T>.ValidateConnection(sender, receiver)`（默认 `true`） | `Templates/Helpers/TreeHelper.Generic.cs` 的 `TreeHelper<T>.ValidateConnection` |
| 领域校验（`ValidateWorkflow` 的结构检查之外） | 实现 `IWorkflowTreeValidator`（`Name` + `Validate`），在程序集的模块初始化器里 `WorkflowValidation.Register(instance)`；每次调用取快照合并，单条记录带 `validator` 与可选 `code`。校验器只读树；抛错只记一条 `warn` | Core.Extension 的 `Agent/Workflow/Validation/WorkflowValidation.cs` |
| 节点默认坐标/尺寸 | `[DefaultAnchor(h, v, layer)]` / `[DefaultSize(w, h)]`，可加在不带 `[WorkflowBuilder.*]` 的子类上 | `Templates/NodeLayoutAttributes.cs` 的 `DefaultAnchorAttribute` / `DefaultSizeAttribute` |
| 读节点的世界坐标/尺寸（setter 收的那一帧） | `node.GetWorldAnchor()` / `node.GetWorldSize()`；底层是 `Anchor.Expand(scale)` / `Size.Expand(scale)`，与 getter 的 `Collapse` 互逆。直接读 `node.Anchor` 拿到的是折叠帧 | `StandardEx/WorkflowNodeEx.cs` 的 `GetWorldAnchor` / `GetWorldSize`；`GUI/GeometryModels/Anchor.cs` 的 `Collapse` / `Expand` |
| 把视口区域内容 Fork 到另一区域 | `tree.Fork(source, destination, factory?)`：两参数都是画布局部 `Viewport`；收集与源区域相交的节点与两端都在选区内的连线，按 `destination - source` 平移，经归档序列化/反序列化克隆为一个可撤销步骤，返回 `WorkflowForkResult { Nodes, Links }` | `StandardEx/WorkflowForkEx.cs`、`StandardEx/Forking/`、`Interfaces/WorkflowSystem/Forking/WorkflowForkResult.cs` |
| 节点多选组的框选 / 整体拖动 / 删除 / Fork（七家完整 Demo） | 共享 `NodeSelectionViewModel`：Alt 拖选、拖选择框整体移动、右键删除整组或经 `tree.Fork` 复制；`SetSelection` 先 `RefreshFrame` 再触发 `SelectionChanged`，Blazor 页面的合并渲染才能在回调里看到最新 Frame 几何；各家只画节点蓝框/选框叠加层与右键菜单。Jalium 自绘表面把左键按下/移动/松开转进 Core 输入路由；WinUI/MAUI 的 `NodeSelectionVisual` 合并 Agent 紫环与节点蓝环（蓝优先），MAUI 按选择切换 `ContextFlyout`，Blazor 在节点标题栏与画布空白处各弹组菜单 | `Examples/Workflow/Common/Lib/ViewModels/Workflow/NodeSelectionViewModel.cs` + 各 Demo 的 `NodeSelectionVisual` / 叠加层 / `WorkflowView`、`TreeView`、`NodeEditorSurface`、`WorkbenchView` |
| 分支路由节点 | 实现生成的 `OnProvideRouterContext` / `OnCompileResolveRouteKey` / `OnRuntimeResolveRouteKey` partial（或手写 `IEngineSignalHandler`）；helper 侧重写 `INodeFreeMode.GetRouteTableAsync` / `ResolveRouteKeyAsync` | `Interfaces/WorkflowSystem/Signals/Results/`、`Interfaces/WorkflowSystem/Components/Helpers/INodeFreeMode.cs` |
| 编译入口 | `ICompileEntryPoint` 是空标记；生成器沿类与基链识别，在生成的 `InitializeWorkflow` 里只调用 `CompileEntryPointRegistry.Register(this)`。默认 closed，状态由 `OpenEntryPoint` / `CloseEntryPoint` 显式控制；`Parent` 变化只迁移表项，不改状态。`CompileAsync(IReadOnlyList<INodeComponent>)` 直接检查 open 状态 | `CompilerEx/Facade/ICompileEntryPoint.cs`、`CompileEntryPointExtensions.cs`、`CompileEntryPointRegistry.cs`、`WorkflowEngine.cs` |
| 编译成计划（所有模式） | `WorkflowEngine.CompileAsync(new WorkflowCompileRequest { Tree/Nodes/Node, Role, Options })`，或实现 `IPlanCompiler.CompileAsync(CompilePlanRequest)` 并由 `IPlanCompilerFactory` 创建。产物恒为带 `GraphPlan` 的 `CompiledGraph`；`Pnfj` / `SeriesParallel` / `Dag` / `Cyclic` 走同一条计划管道。嵌套环编成自然环森林（`LoopRegion.ParentId` / `Depth`、`NodePlan.LoopPath` / `InnermostLoopRegionId` / `LoopHeaderRegionId`）；环体相交 / 不覆盖分量编成一个 `LoopRegionKind.MultiEntry` 区域，没有支配回边的不可约核心编成 `LoopRegionKind.CyclicCluster`，两者都按 `LoopEntry` 各自迭代并发 `LoopForestMultiEntry` 警告；只有无法表示的结构报 `LoopForestIrreducible` 错误 | `CompilerEx/Facade/WorkflowEngine.cs`、`Interfaces/WorkflowSystem/Execution/IPlanCompiler.cs`、`CompilerEx/Compile/Model/GraphPlan.cs`、`CompilerEx/Compile/Analysis/LoopForestBuilder.cs` |
| 换通用路径的编译器 / 执行器 / 节点驱动 / 形状分析 / 拓扑构建 / 汇合 / 循环策略 | 在 `AddVeloxDev` 或 `WorkflowApp` 的 scope 里注册：`IGraphTopologyBuilder` / `IGraphAnalyzer` 或 `IPlanCompiler` / `IPlanCompilerFactory`（Compile）、`IPlanExecutor` 或 `IPlanExecutorFactory` / `INodeDriver`（Runtime）、`IJoinPolicy` / `ILoopPolicy`（Runtime 或 Graph）。内置默认先登记，后注册同名契约覆盖；`CompilerViewModel` 在缺失时回落到 `GraphTopologyBuilder.Instance` / `GraphAnalyzer.Instance`；不要新增 `WorkflowScopeKind` | `Extensions/VeloxDev.Extensions.DependencyInjection/WorkflowApp.cs`、`Core/WorkflowSystem/Hosting/Runtime/WorkflowRunContext.cs`、`CompilerEx/Compile/Analysis/GraphTopologyBuilder.cs`、`CompilerEx/Compile/Analysis/GraphAnalyzer.cs`、`CompilerEx/Runtime/Plan/GeneralGraphExecutor.cs` |
| 读计划 / 循环 / 激活 / token 状态 / 只读引擎拓扑 | `compiledGraph.TryGetNodePlan(node)` 或 `CompiledGraph.Plan` 的 `GraphPlan { Mode, Capabilities, Nodes, Edges, Loops }`；只读拓扑用 `((IEngineGraphPlan)plan).EngineGraph`（`EngineGraph` / `EngineNode` / `EngineSlot` / `EngineEdge` / `EngineLoopRegion` / `EngineLoopEntry`，非 `GraphPlan` 的外部计划由 `EngineGraphCompiler.Build` 首次构建）；运行期 `RuntimeContext.PlanState`（`IPlanRuntimeState`，`Plan` / `Tokens` / `LoopIterations` / `GetNodeState`）；检查点 v3 的 `Mode` / `EdgeShape` / `ActivationStates` / `RegionIterations` / `EntryIterations` / `LoopStack` / `NodeExecutions` / `PassEpoch` / `RedirectRegionPath` | `CompilerEx/Compile/Model/GraphPlan.cs`、`Interfaces/WorkflowSystem/Execution/EngineGraph.cs`、`Interfaces/WorkflowSystem/Execution/IEngineGraphPlan.cs`、`Interfaces/WorkflowSystem/Execution/IPlanRuntimeState.cs`、`CompilerEx/Runtime/Model/ExecutionCheckpoint.cs` |
| 读编译身份 | **不实现接口**：编译后用 `compiledGraph.TryGetCompileInfo(node, out var info)` 读 `NodeCompileInfo`。要在节点上显示徽标，实现生成的 `OnNodeCompiled` partial（或手写 handler）收一份 `PipelineObservation.Compile` 快照；只想读快照可实现 `ICompileContextSnapshot` | `CompilerEx/Compile/Model/CompiledGraph.cs` 的 `TryGetCompileInfo`；`Interfaces/WorkflowSystem/Execution/ICompileContextSnapshot.cs` |
| 运行期读上下文 | **不实现接口**：`ReceiveAsync` 收到的就是 `ITaskContext`；需要日志、共享变量、输出或重定向状态时转成 `IRuntimeContext`（编译运行时它就是同一个会话）。还没有独立的“运行前通知”；节点在驱动里拿同一个对象 | `CompilerEx/Runtime/Contracts/IRuntimeContext.cs` 的 `IRuntimeContext` 组合面 |
| 重定向（回退到上游节点重跑） | 实现生成的 `OnResolveRedirect` partial（或手写 handler），返回上游节点；helper 侧重写 `INodeFreeMode.ResolveRedirectAsync`。循环计划里目标区域必须是失败节点最内层区域或它的祖先，引擎把目标映射到该区域 header、重置子树并从第 0 轮重开；兄弟、后代、循环内跳外以 `RedirectUnsupported` 拒绝 | `Interfaces/WorkflowSystem/Signals/Results/ResolveRedirectSignal.cs`、`Interfaces/WorkflowSystem/Components/Helpers/INodeFreeMode.cs` |
| 运行要能**中途存盘、之后再接着跑** | 配 `RuntimeContext.CheckpointStore`（`IExecutionCheckpointStore`，Core 自带 `InMemoryCheckpointStore`，落盘用 `Core.Extension` 的 `FileCheckpointStore`）；恢复把 store 里的 `ExecutionCheckpoint` 传给 `WorkflowEngine.RunAsync(graph, context, ct, resumeFrom)`。通用计划按 `NodeExecutions` 跳过 Completed/Skipped 的驱动，Pending/Failed 重驱；**图必须是同一张**（指纹不符会拒），序列化往返过的图恢复不了 | `CompilerEx/Runtime/Contracts/IExecutionCheckpointStore.cs`；[compiler-execution.md](compiler-execution.md) §十一 |
| 把一次运行或整张图存成**可还原的文档** | Engine scope：`graph.CaptureEngine(checkpoint)`；Full scope：`tree.CaptureFull(graph, checkpoint)`；`Serialize` / `WorkflowSnapshotEx.Deserialize` / `Restore(factory)`。不写 `EngineGraph`（还原时重建）、不写 helper 状态；检查点按位置 `Rekey`，事务 id 与 `Published=false` 记录保留。还原要自定义激活就实现 `IComponentFactory`，或给 `DefaultComponentFactory` 的容器注册组件/helper；不可信文档传 `SnapshotRestoreOptions.AllowedTypeKeys` | `Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Snapshots/`、`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Snapshots/`、`Src/Extensions/VeloxDev.Extensions.Execution/Snapshots/WorkflowSnapshotEx.cs`；[compiler-execution.md](compiler-execution.md) §十五 |
| 节点的**外部副作用要可恢复的恰一次** | 节点体里 `WorkflowTransaction.Enlist(resource)` 登记 `IEnlistableResource`（`PrepareAsync` / `CommitAsync` / `RollbackAsync` 都必须幂等，回滚要容忍未 prepare）；run scope 同时注册 `ITransactionStore` 与 `TransactionOptions { Enabled = true }` 才创建协调器。提交发生在 `RegisterOutput` 之前，`Committing` 是持久决定点；崩溃恢复补投已提交记录。**只覆盖显式登记的资源** | `Interfaces/WorkflowSystem/Execution/Transactions/`、`CompilerEx/Runtime/Transactions/`、`Extensions/VeloxDev.Extensions.Execution/Transactions/FileTransactionStore.cs`；[transactions.md](transactions.md) |
| 让节点体跑在线程池上 | `WorkflowEngine.RunAsync(graph, context, ct, resumeFrom, new WorkflowRunOptions { Threading = ExecutionThreading.ThreadPool, MaxParallelBranches = n })`；默认 Inline。只有节点体离开宿主上下文，框架接缝仍回捕获的 `SynchronizationContext` | `Interfaces/WorkflowSystem/Execution/WorkflowRunOptions.cs`；[runtime-threading.md](runtime-threading.md) |
| 节点的外部副作用要可去重 | 读 `IIdempotentTaskContext.CurrentIdempotencyKey`：计划驱动是 `RunId:Order:Iteration:PassEpoch`；配合 `IdempotencyLedger` 的 `TryBegin` / `MarkCompleted` 做效果级恰一次。引擎给的是状态级恰一次，外部副作用仍是至少一次 | `CompilerEx/Runtime/Contracts/IIdempotentTaskContext.cs`、`Src/Extensions/VeloxDev.Extensions.Execution/IdempotencyLedger.cs` |
| 运行要能暂停 / 观察 / 重试 / 收结构化错误 / 失败后补偿 / 失败后退回宿主指定的上游 | **不是实现接口，是往会话插一个对象**：`RuntimeContext` 的 `ExecutionGate` / `Observer` / `RetryPolicy` / `ErrorSink` / `Compensation` / `HostRedirect`。六个契约都随库带默认实现（`ManualExecutionGate`、`ExponentialBackoffRetry`…）与委托适配器，不配置就什么都没有；`HostRedirect` 只对**没有** `ResolveRedirect` 答案的失败节点生效 | `CompilerEx/Runtime/Model/RuntimeContext.cs`（「可选能力」一节）；语义见 [compiler-execution.md](compiler-execution.md) §十 与 §六 |
| 数量可变的端口集合 | `[VeloxProperty] [SlotSelectors(typeof(...))] public partial SlotEnumerator<TSlot> X { get; set; }` | `SelectorEx/SlotEnumerator.cs` 的 `SlotEnumerator<TSlot>`；`Src/Core/VeloxDev.Core/AI/SlotSelectorsAttribute.cs` 的 `SlotSelectorsAttribute` |
| 自定义空间索引 | 实现 `ISpatialBoundsProvider`（`Bounds` + `INotifyPropertyChanged`）/ `ISpatialMap<T>` | `Interfaces/WorkflowSystem/Spatial/ISpatialBoundsProvider.cs`、`ISpatialMap.cs` 的 `ISpatialMap<T>` |
| 网格装饰器 / 小地图 | 实现 `IWorkflowGridDecorator` / `IWorkflowMinimapOverlay` | `Interfaces/WorkflowSystem/Surface/IWorkflowGridDecorator.cs` 的 `IWorkflowGridDecorator`、`IWorkflowMinimapOverlay.cs` 的 `IWorkflowMinimapOverlay` |
| 让连线可被命中 / 自定义它的曲线 | **不实现接口，是发布**：连线视图画完调 `link.PublishCurve(LinkCurve, this)`；形状归视图（Core 不假定贝塞尔），判定归 Core | `GUI/Interaction/LinkHitTestEx.cs`、`GUI/Interaction/LinkCurve.cs` |
| 让悬停能看见 / 让连线响应 hover 外观 | **外观是宿主的**：订**那条线自己的** `((IInputEvents)link.GetHelper()).Input.PointerEntered` / `PointerExited` 自己画。路由保证「离开的先收 Exited、进入的后收 Entered」，互斥不用记账 | `GUI/Events/Input/IInputEvents.cs`、示例见 `Examples/Workflow/WPF Trimmed/Demo/Views/Workflow/LinkView.xaml.cs` |
| **连线拖动中的候选口 / 多阶段外观 / 预览期校验** | 入口在 Core，外观在宿主。每次拖动移动调 `tree.StandardSetPreviewReceiver(slot)`（`slot` 由 `SlotHitTestEx.HitTest(tree, x, y)` 给出；坐标必须与 `SetPointerCommand` 同一世界帧）——同一个候选不会重跑校验。要显式问一对口：`var check = tree.StandardCheckConnection(sender, receiver)` → `ConnectionCheck`（`IsValid` + `Reason`）。预览期只加限制：订 `WorkflowInput.For(tree).PreviewValidating`，在框架已判有效的候选上 `e.Reject(message)`；异步结果回来后调 `tree.StandardRefreshConnectionPreview()`。当前候选的结果读 `input.PreviewCheck`（无候选为 null），`PreviewChanged` 也带 `Check`。候选槽自动带上 `SlotState.PreviewReceiver`，虚拟连线的 `((IConnectionPreviewLink)tree.VirtualLink).Preview` 变 `Started` / `ValidTarget` / `InvalidTarget`。**不要改用拖动期间的 `PointerEntered/Exited`**：WPF / Avalonia / Jalium 在拉线时不路由指针移动 | `StandardEx/WorkflowTreeEx.cs`、`GUI/Events/WorkflowInput.cs`、`GUI/Interaction/SlotHitTestEx.cs`、`Interfaces/WorkflowSystem/Connections/ConnectionCheck.cs`、`Interfaces/WorkflowSystem/Connections/IConnectionPreviewLink.cs` |
| 改连线的命中/删除策略 | 命中：取 `WorkflowInput.For(tree)`（**只有这一个位置**）改 `HitRadius`，或读 `PointerTarget` / `HoveredLink`。删除：**Core 没有这条策略** —— 它是宿主的动作，订组件上的标准输入（`KeyDown`）自己执行 `link.DeleteCommand`，用 `e.Handle.PreventDefault` 逐次否决 | `GUI/Events/WorkflowInput.cs` |
| **否决某一次**连线动作（而不是全局关开关） | 订标准输入（如 `KeyDown`）并在 `e.Handle.PreventDefault` 里拒绝这一次 —— 框架那一手（Delete 删线）就不执行；`StopPropagation` 则是「到此为止、祖先一个都收不到」。**两个标志都不设 = 一切照旧** | `GUI/Events/WorkflowEventHandle.cs` |
| **画布滚动整笔归适配器，普通滚轮可被否决** | 平台滚动容器**一次都不许滚画布**，适配器自己拦下、路由、再按裁决决定这一笔的归属。订阅方置 `PreventDefault` 就是「这一次不滚」—— 这是唯一一处 `PreventDefault` 压得掉平台容器的地方，因为「框架自己那一手」已经改成**适配器在执行滚动**；随后由 `WorkflowInput.Scroller`（`IWorkflowSurfaceScroller`，收滚轮增量）决定往哪滚。没人碰就执行**默认竖滚**，步长复刻平台自己那一手。⇒ **平台原生的 Shift+滚轮横滚被有意取代**（Avalonia/WinUI/浏览器本来会横滚），默认恒为垂直。Ctrl+滚轮缩放仍是另一支 | 七家 `WorkflowSurfaceBehavior` 的滚轮处理器 + 各自的 `SurfaceScroller`（`IWorkflowSurfaceScroller` 的实现）；宿主侧见七家 Trimmed demo 的 tree 视图代码后端 |
| **把节点 / 插槽 / 连线定位到视口中心** | `node.Locate()` / `slot.Locate()` / `link.Locate()`（`WorkflowNavigationEx`）。它们只把元素换算成世界点（节点 = 自身矩形中心；插槽 = 父节点矩形中心；连线 = 两端节点矩形中心的中点）——**全部是模型数据，不读插槽锚点或已发布曲线**，所以未测量/未绘制的元素也能定位，滚动交给 `WorkflowInput.Navigator`（`IWorkflowSurfaceNavigator.CenterOn`）。目标由 `WorkflowSurfaceMath.CenterScroll` 算出（`scroll = world − viewport/2 + ActualOffset`）；越界时按差额延展画布（WPF/Avalonia/WinUI/MAUI/Razor；Jalium 本来就 Grow）。只平移，不改缩放。没有表面时返回 false、不动模型 | `StandardEx/WorkflowNavigationEx.cs`、`GUI/Events/IWorkflowSurfaceNavigator.cs`、七家 `SurfaceScroller`（同时实现滚动与定位）；WPF/Avalonia/WinForms/Jalium 有无头测试，Razor 走 JS `applySurfaceNavigation`，WinUI/MAUI 没有无头宿主（有头 SendInput 实测节点/插槽/连线三种行都能定位） |
| **否决某一次自带手势**（平移 / 节点拖动 / 插槽连线 / Ctrl+滚轮缩放） | 与上面那条是**同一条契约**，只是落点不同：适配器在动手**之前**路由这一笔按下、读 `e.Handle.PreventDefault`，被否决就不起手势。谁路由谁负责 —— 有隧道相的三家（WPF / Avalonia / Jalium）在隧道相路由一次、句柄存在表面里，节点与插槽的处理器去读；WinForms 走 `VisualHost.PreviewPointerPressed` 的隧道相，表面在预览相路由一次、句柄存在表面里；没有隧道相的两家（WinUI / MAUI）由组件自己那次转发产出句柄（各家一个 `RouteComponentPress`）；Razor 的手势在 JS、路由在 C#，只能「先问再动手」（`RequestPressVerdict` / `RequestWheelVerdict` 返回 bool）。**同一笔物理按下只能路由一次** —— 路由两遍会让订阅者收到两次、并重写 `PointerTarget` | 七家 `WorkflowSurfaceBehavior`（`RouteComponentPress` / `GetPressHandle` / `RouteWheel`）+ Razor `wwwroot/veloxdev.workflow.js` 的 GESTURE VERDICT 段；各家为何这样接线见 `adapters/<平台>.md` |
| **把节点/插槽/树的动作也接成标准事件** | 取该组件的 Helper 并按**能力接口**转型：`((INodeEvents)node.GetHelper())`、`ISlotEvents`、`ITreeEvents`。已实现这几对：`Moving/Moved`、`Resizing/Resized`、`Deleting/Deleted`（node）、`ChannelChanging/Changed`（slot）、`Connecting/Connected`（tree） | `GUI/Events/Node/INodeEvents.cs`、`Slot/ISlotEvents.cs`、`Tree/ITreeEvents.cs` |
| **把模型事件交给宿主**（**模型事件不由 Core 统一广播，走各家自己的宿主接线**） | ①**有附加属性的六家**（WPF/Avalonia/WinUI/MAUI/Jalium/WinForms）：附加属性 + 绑定一个 sink 对象 —— `behaviors:WorkflowEvents.Node="{Binding NodeEvents}"`（`.Slot` / `.Tree` 同形）；WinForms 的 `Ensure` 由 `WorkflowSurfaceBehavior` 的表面遍历调用；②**Razor**：`WorkflowEvents.Attach(component, sink)` 返回 `IDisposable`，在组件生命周期里订/退。**都不含状态事件**：`ISlotEvents` 只有 channel | `GUI/Events/Node/INodeEventSink.cs`、`Slot/ISlotEventSink.cs`、`Tree/ITreeEventSink.cs`、`GUI/Events/WorkflowEventRelay.cs`；七家的 `WorkflowSystem/AttachedBehaviors/WorkflowEvents.cs` |
| **槽口状态变化** | 框架不提供状态配色，也没有 `StateChanged` 事件：`State` 是普通可观察属性（`PropertyChanged`），自己拥有的 slot 类还可以实现生成的 `OnStateChanged(old, new)` partial；`SlotDefaultViewModel` 是 Core 里的 sealed。外观与副作用归宿主视图 | `Interfaces/WorkflowSystem/Components/ISlotComponent.cs`、`WorkflowSystem/Templates/ViewModels/SlotDefaultViewModel.cs` |
| **连线的右键菜单** | **归模板**：条目声明在 `workflow-tree-view` 条目里，用户改模板增删；WinForms 用 tree 资源的 `VisualContextMenu`（`WorkflowSurfaceBehavior.LinkMenuKey`）给出，`LinkMenuBuilder` 仅作旧 `ContextMenuStrip` 回落，Jalium 与标记五家一样走 `WorkflowSurfaceBehavior.LinkMenuKey` | [item-template-specifications.md](../specifications/item-template-specifications.md) §五 |
| 右键菜单的请求与开合 | Core **没有**菜单事件：**适配器从自己的 `PointerPressed(Right, link)` 里弹**（模板只声明条目，见 `WorkflowSurfaceBehavior.LinkMenuKey`）；宿主想否决，就在链上更靠前的一级（连线自己）订同一个事件并置 `PreventDefault` —— 顺序由「目标先于祖先」保证。开合由适配器自己置 `WorkflowInput.IsSuspended` | 七家适配器的 `WorkflowSurfaceBehavior`（WinForms 优先 `LinkMenuKey`，`LinkMenuBuilder` 回落） |
| **让菜单不活得比它的线久**（Delete 键外的删除也算：Undo、Agent 改树） | 订**既有的** `tree.GetHelper().LinkRemoved`（Delete/Undo/Agent 改树都会发），比对是不是自己那份菜单指着的那条，是就关掉并放开挂起。**接线落点是适配层**（WPF/Avalonia/WinUI/MAUI/Jalium 五家：`WorkflowSurfaceBehavior.LinkMenuKey` 那个附着行为；Razor：组件参数 `LinkMenu` + RenderFragment；WinForms：`WorkflowSurfaceBehavior` 自己订阅 `LinkRemoved`），模板不参与 | `Templates/Helpers/TreeHelper.Generic.cs`（`OnLinksChanged`） |

> ⚠ **别把连线视图做成吃掉整块画布的命中面**（给它加背景、或让容器接指针）—— 那会吞掉画布手势。命中面必须只是**画出来的那道描边**；`LinkHitTestEx` 也是按发布的那条曲线判距的。
> ⚠ **组件落位的事件里，`Anchor` 必须是完整落位 —— 图层（`Anchor.Layer`）跟着走。** 造值一律 `new Anchor(x, y, 源.Layer)`，不要 `new Anchor(x, y, 0)`（`StandardMove:120` 就是这么写的，测试钉住 layer=7 往返）。例外只有两处：**指针位置**（`PointerEventArgs.Position` 的 `Layer` 取来源视图的图层，但喂给 `SetPointerCommand` 的那个 anchor 仍是 0）；以及指针变成**虚拟连线终点**时 —— 那一处由 `StandardSetPointer` 统一取**起点那一端**的图层（七家适配器交上来的锚带不带图层都不影响结果）。
> ⚠ **模型层事件经「能力接口」暴露，不加进 `I<Kind>Helper`** —— 往那个接口加成员会打断每一个实现者。
> `NodeHelper<T>` / `SlotHelper<T>` / `TreeHelper<T>` 已实现能力接口，自定义 Helper 继承即得；订阅时要转型。
> `IConditionalSlotRegistry` 的 `Providers` / `Register` / `Unregister` 可重写 —— 自定义 Helper 可以换掉枚举器的存放与读取方式。
> `SetHelper` 只重挂生成出来的 `[VeloxProperty]` 枚举器；手写 `Install` 的枚举器要自己重新 `Install` 到新 helper 上。
> `Connecting` 与 `ValidateConnection` 是**复合**关系：事件先问（可逐次否决），校验器再问（Helper 的规则），任一说不就不连。
> ⚠ **命中还要避开节点框**：卡片是不透明的，压在它下面的那段线**没画出来**，因此也不应答 —— `LinkHitTestEx.HitTestVisibleLinks` 在返回之前查一次「这点上面盖着哪张卡」。**端口是例外**：离这条线自己端口 `DefaultHitRadius` 以内仍然算命中（端口就画在卡片边缘上，停在端口上就是冲着这条线去的）。
> ⚠ **命中门不是 `IsRenderReady()`**（要求锚点已测量）。命中要对着视图**画出来的**那条曲线（`PublishCurve` 发布的运行期几何）—— 用「曲线有没有被发布」当门，不是「锚点测过没有」。
> ⚠ **Delete 需要一条「焦点路由」，而它和命中是两件事**。Delete 是键盘事件：它只会沿着**焦点所在的元素**往上冒泡。所以适配器必须①能持有焦点、②在悬停到连线上时**把焦点收到自己身上/那个可视对象上**。只做①不做②的话「悬停（不点）后按 Delete」没有任何路由，而且**不报错**。完整 demo 有窗口级预览兜底（`MainWindow.OnPreviewWindowKeyDown`），生成出来的工程没有。
> - 各家已落地的形态：WPF/Avalonia「焦点给画线的控件，控件不可聚焦时**退回宿主**」、WinUI/WinForms「焦点给宿主/画布」、Razor「表面根 `tabindex` + 悬停 `FocusAsync(preventScroll: true)`」、MAUI「焦点给交互源」、Jalium「`Focusable` + 悬停收焦点，并用 `RequestBringIntoView` 吃掉那次『把整块画布卷进视口』」。
> - **取焦点一定会带来「平台把画布卷进视口」的连带效应**，各家都要挡：WPF/Avalonia/Jalium 是吃掉 `RequestBringIntoView`，Razor 是 `preventScroll`。
> - ⚠ **`UserControl` / `Control` 的 `Focusable` 默认是 `false`**（WPF、Avalonia 都是）——「退回宿主」这条兜底不生效：焦点落不到宿主上，键也就不来。WPF/Avalonia 的适配器因此在 Attach 里自己开 `control.Focusable = true`。WinUI 没有这个属性（用 `Focus(FocusState)`，宿主本来就能拿焦点）。

> 🧪 **怎么验这一类东西：`Src/Test/Harness/agent-ui-harness.ps1`。** 它用真实输入驱动桌面 demo 并截图：
> ```
> powershell -NoProfile -ExecutionPolicy Bypass -File Src/Test/Harness/agent-ui-harness.ps1 `
>   -Exe <demo.exe> -Actions "drag:687,399,757,433; wait:600; move:724,414; wait:700; probe:724,414; key:Delete; wait:900; probe:724,414"
> ```
> 坐标是**窗口相对**（直接照着截图读），`probe` 报一个像素的颜色，所以可以断言状态而不是靠看。两个坑：进程必须 **DPI aware**（否则三套坐标互相错位，输入看着像「没到」）；`INPUT` 结构必须是 **40 字节**（并集按最大成员算），小一号时 `SendInput` **静默**返回 0，所有按键凭空消失 —— 脚本会报 REJECTED。
>
> 动作（验缩放/按住拖拽要用）：`wheel:<x>,<y>,<delta>`（一次滚轮，120 = 上/放大，配 `keydown:Control` 就是 Ctrl+滚轮缩放）、`keydown:` / `keyup:`（按住不放）、`down:` / `up:`（按下/松开鼠标左键，中间可以 `move`+`shot` 抓**拖拽途中**的样子 —— `drag:` 是一口气做完的，抓不到中态）。
> ⚠ **PowerShell 的成员解析不区分大小写**：C# 里同时有一个 `WHEEL` 常量和一个 `Wheel()` 方法时，`[Ui]::Wheel(...)` 会解析到那个**常量**上并报 `MethodNotFound`（方法明明在）。常量因此一律带 `_FLAG` 后缀（`WHEEL_FLAG` / `KEYUP_FLAG`）。
> ⚠ **`Add-Type` 用的是老编译器（C# 5）**，表达式体成员（`=>` 方法）编译不过 —— 脚本里的 C# 一律写完整方法体。
> ⚠ **`SetCursorPos` 挪动的指针不一定派发 `PointerMoved`**（WinUI 的老毛病，见 §二·4 附的实测）。所以「悬停有没有生效」这类断言会**偶发假阴性**：同一串动作第一次打不中、第二次打中。
>
> **Razor 那一家它够不着，用 `Src/Test/Harness/agent-web-harness.ps1`**（CDP 驱动浏览器）：Blazor 是页，`SendInput` 打进的是浏览器外壳而不是文档，而这一家的 Delete 恰恰由页面自己的 `@onkeydown` 处理。那套的动作里 `eval`（在页面里跑 JS，断言直接是数字）与 `cursor:<js>`（把指针移到**页面自己算出来**的点）比像素探针强得多 —— 打一条画在带变换的 SVG 里、又被卡片压住的曲线时，猜坐标必然打偏。
> ⚠ **它要打 `https://`**：`http://localhost:49302` 会 **307 跳到 `https://localhost:49301`**（应用强制 HTTPS），而 headless Chrome 跟过去时若证书不被信任就是一张**浏览器错误页**。这台机器上开发证书是受信任的，所以用 `-Url https://localhost:49301` 直接进。
> ⚠ **而且它那时会骗你**：导航到错误页时 `waitfor:<选择器>` 照样报 `done`（它只轮询 `!!document.querySelector(...)`，超时不报错）。**判据是 `eval:` 读回来的东西** —— `document.querySelectorAll('.veloxdev-wf-scroll').length` 是 0、或 `[id]` 列表里出现 `main-frame-error` / `reload-button`，就是错误页。
> ⚠ **`keydown:Shift` 不给页面派发键盘事件**：它只把修饰位挂到随后的**鼠标**事件上。所以「由统一 KEY 输入跟踪 Shift」的宿主在浏览器里收不到 Shift —— 要 `eval:` 自己 `dispatchEvent(new KeyboardEvent('keydown',{key:'Shift',code:'ShiftLeft',bubbles:true}))`。（桌面 harness 的 `keydown:` 走 SendInput，是**真的**键事件，没有这个问题。）
> ℹ `wheel:<x>,<y>,<delta>` 动词走 CDP `Input.dispatchMouseEvent {type:'mouseWheel'}`，**可信**事件、会触发浏览器默认滚动（合成 `WheelEvent` 不会）。符号与桌面 harness 统一：正 = 向上。
> ⚠ **要测「两个动作之间 <~400ms」的时序，现成动作结构上做不到**：`wheel:` 自带 220ms 尾睡、`keyup:`/`keydown:` 120ms、`ToClient` 70ms ⇒ 相邻两个动作最少隔 ~410ms，快于此的窗口/竞态（如 250ms 的 `ZoomPin`）会因**时序**而不是因**机制**报「未复现」，是**假阴性**。做法：临时加无睡眠变体（如 `wheelat:<delta>` / `keyupf:<name>`），用完还原。
>
> ℹ 桌面 harness 的 `hwheel:<x>,<y>,<delta>`（`MOUSEEVENTF_HWHEEL`）发**倾斜滚轮在 Win32 里的另一条消息**（`WM_MOUSEHWHEEL`），不是竖向那个取负。没有它，「横向滚轮在这家通不通」问不出答案（WinUI 的 `DeltaX` 硬编码 `0`，把横滚**静默**当竖滚上报；Razor 的 JS 把 `deltaX` 丢了）。
>
> ⚠ **验证时的进程陷阱**：`pkill -f <项目名>` 只杀 `dotnet run` 的包装进程，**子进程会活着继续占端口** —— 之后每一次「重新构建再测」都是**旧二进制**在回答。要按进程名杀（或按端口 PID）。
>
> ⚠ **七家 Trimmed demo 的可执行文件全叫 `Demo.exe`，而 harness 是按进程名找窗口的**（Avalonia 那家是 `Demo.Desktop.exe`）—— 别家遗留的实例会被当成目标抓走，**截到的是另一个应用，而且不报错**。跑之前先 `taskkill /F /IM Demo.exe /T`，跑完**先核对截图里的窗口标题**再读任何一个数字。**同一时刻只让一家在跑探针**。
> **验 Shift+滚轮不需要先 `click:`**：七个 Trimmed demo 读滚轮事件自带的 `Modifiers`，它由适配器从平台键盘状态填入，不依赖焦点。若横滚退化成竖滚，先查这条链（该平台滚轮事件的修饰位来源、或它是否真的带着 Shift）。
| **节点自动布局（可注入阶段）** | 主入口是节点扩展 `node.Arrange(options)`（`WorkflowLayoutEx`）：它从 `Parent` 找到树，再走 `tree.GetHelper()` 上注册的 `IWorkflowLayoutSolver`（`IWorkflowLayoutHost.LayoutSolver`）。**自定义方案按树注册**：`((IWorkflowLayoutHost)tree.GetHelper()).LayoutSolver = new DefaultWorkflowLayoutSolver(myPlanner, myCost)`，或实现 `IWorkflowLayoutSolver` 整套替换；不会影响别的编辑器。**从指定节点开始**：`Options.StartNode` + `Traversal`（下游/上游/双向）+ `MaxDepth`，起点默认固定，未选节点只当 pinned 障碍。WinUI 完整 Demo 把布局放在**节点右键菜单**（自动布局 → 下游/上游/双向；布局容差 0/8/32），侧栏元素列表不参与触发；其它六家尚未铺 | `WorkflowSystem/Layout/`；契约 `Interfaces/WorkflowSystem/Layout/`；展开见 [layout.md](layout.md) |
| 给 AI 工具面加工具 | 在 `WorkflowAgentToolkit` 加私有方法 + `[Description]`，在 `BuildToolRegistrations` 用 `R(...)` 注册描述符，并用 `WorkflowToolCategory` 分类 | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs`；`WorkflowToolCategory.cs` 的 `WorkflowToolCategory` |

> `[SlotSelectors]` **不在** `WorkflowSystem` 命名空间下，它在 `Src/Core/VeloxDev.Core/AI/SlotSelectorsAttribute.cs` 的 `SlotSelectorsAttribute`（`VeloxDev.AI`）。
> `AgentContext` / `AgentCommandParameter` 同样在 `Src/Core/VeloxDev.Core/AI/`（`AgentContextAttribute.cs` 的 `AgentContextAttribute`、`AgentCommandParameterAttribute.cs` 的 `AgentCommandParameterAttribute`）。它们是 AI 工具面的**注释面**：不加不报错，只是 Agent 读不到你的参数说明。

---

## 二、官方做法 vs 看着能编译、但错的捷径

下面每一条，走捷径都能编译通过，有些跑起来还像是好的。

| # | 错的捷径 | 为什么错 | 官方做法 | 依据 |
|---|---|---|---|---|
| 1 | 直接改 `node.Anchor.Horizontal`、或对 `node.Anchor` 返回的对象做原地修改 | getter 返回的是按 `Layout.Scale` 折叠后的**临时对象**，写进去就被丢掉 | 走 `node.Anchor = ...` setter（存世界原值），或调 `MoveCommand`/`SetAnchorCommand` | `StandardEx/WorkflowNodeEx.cs`（`StandardSetAnchor` 上方注释）；`Templates/ViewModels/NodeDefaultViewModel.cs` 的 `Anchor` getter |
| 2 | 自己 `Submit` 包住一个内部已经 `Submit` 的操作（典型：`SetSelector`） | 产生嵌套 undo 项，Ctrl+Z 语义崩坏 | 直接调，让内部提交 | `SelectorEx/SlotEnumerator.cs` 的 `SlotEnumerator<TSlot>.SetSelector`；AI 工具面 `SetEnumSlotCollection` 的文档明写「Do NOT wrap it in another Submit here」 |
| 3 | 期望 `Move` / `SetAnchor` / `SetSize` 能撤销 | 它们按设计**不入栈** | 需要可撤销就自己提供 `IActionPair` 并走 `tree.GetHelper().Submit(...)` | `StandardEx/WorkflowNodeEx.cs` 的 `StandardSetAnchor` / `StandardSetSize` / `StandardMove` |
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
| 28 | 还原快照时用 `Type.GetType` / `Activator.CreateInstance` / JSON 类型名自己激活组件 | 绕开归档闭世界：文档能命名任意类型，裁剪/AOT 下也不成立 | 实现或使用 `IComponentFactory`；默认工厂只查归档登记表、容器和生成的 reader。不可信文档再传 `SnapshotRestoreOptions.AllowedTypeKeys` | `Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Snapshots/IComponentFactory.cs`、`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Snapshots/DefaultComponentFactory.cs`；[compiler-execution.md](compiler-execution.md) §十五 |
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
5. **给 AI 面加注释**（可选但强烈建议）：类与方法加 `[AgentContext(...)]`、命令参数加 `[AgentCommandParameter(typeof(T))]`。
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
7. **枚举成员走 `SlotEnumerator.EnumMembersOf`**。`Enum.GetValues(Type)` 带 `RequiresDynamicCode`：AOT 下 `SetSelector` 直接抛 `NotSupportedException: '…[]' is missing native code or metadata` —— **有 slot selector 的工作流树在 NativeAOT 下根本建不起来**。`GetValuesAsUnderlyingType` 要 .NET 8、`Enum.GetValues<T>()` 要 .NET 5，而本程序集含 `netstandard2.0`，所以实现走 `GetNames` + `Parse` —— 两者都无标注且全档可用，顺序也与 `GetValues` 一致（都由 `SlotEnumeratorTests.SlotsComeOutInTheOrderEnumGetValuesProduces` 钉住，含用 `|` 拼出来的 flags 枚举）。
8. **`SetSelector` 的 `string` 重载仍然不安全**：它走 `Type.GetType(全名)`（`SelectorEx/SlotEnumerator.cs` 的 `SetSelector` 里 `string s => Type.GetType(s)` 那一支），是 IL2057 —— 裁剪器无法保证那个类型还在。要 AOT 就用 `Type` 或 `ISlotProvider` 形态，别传字符串。

### 3.4 加一个自定义 Link 类型

- **全局替换**（所有连接都用它）：重写 `TreeHelper<T>.CreateLink(sender, receiver)`（`Templates/Helpers/TreeHelper.Generic.cs` 的 `CreateLink`）。
- **拖拽预览连线**：重写 `TreeHelper<T>.CreateVirtualLink()`（`Templates/Helpers/TreeHelper.Generic.cs`）；容器树注册 `ITreeScopeHandler.CreateVirtualLink` 即可接管（`Hosting/Handlers/Tree/ITreeScopeHandler.cs`）。默认返回 `LinkDefaultViewModel` 与两个无父节点的 `SlotDefaultViewModel`。
- 新 Link 的视图首行必须过门：`if (DataContext is ILinkComponent link && !link.IsRenderReady()) return;`（`GUI/Rendering/WorkflowLinkRenderEx.cs` 的 `IsRenderReady`）。

### 3.5 加一个自定义 Tree

`[WorkflowBuilder.TreeAttribute<MyTreeHelper>]`，Helper 继承 `TreeHelper<MyTreeViewModel>`。**注意选哪个构造**：

```csharp
public TreeHelper()                { useVirtualization = false; }   // 不开虚拟化，也不起 10fps tick
public TreeHelper(double cellSize) { useVirtualization = true;  }   // 开，且启动 Tickable "TreeHelper"
```
依据：`Templates/Helpers/TreeHelper.Generic.cs` 的 `TreeHelper()` / `TreeHelper(double cellSize)` 两个构造函数。自定义 Helper 若要虚拟化，**必须**自己选 `useVirtualization = true` 并调 `tree.EnableMap(CellSize, VisibleItems)`（参考 `Install`），未启用时 `Virtualize` 抛 `ArgumentNullException`（`GUI/Virtualization/WorkflowSpatialEx.cs` 的 `VirtualizeCore`）。每次 `Install` 都会把当时的 `SynchronizationContext.Current` 记成 tick 送回执行的目标（`Uninstall` 清掉），在 UI 线程装就是对的；在别的线程装时必须 `new TreeHelper<T>(cellSize).SetSynchronizationContext(ctx)`（`SetSynchronizationContext`）；没有显式上下文时可见集在 tick 线程上被修改。显式设过的值跨安装保留。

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
- 网格装饰器有独立悬浮刻度层时，给它设约定名 `PART_RulerOverlay`（MAUI 用 `ClassId`）。表面行为在装饰器视觉树里查询并托管（桌面插进 `ScrollViewer` 模板根的内容呈现器之后、滚动条之前；Jalium/MAUI 放进 `ScrollViewer` 内容层并按滚动偏移反向平移；Razor 的刻度 DOM 放进 `.veloxdev-wf-scroll` 由 JS 钉在视口）；找不到模板槽位时把刻度层裁剪到视口减滚动条，找不到约定名时裁剪装饰器本身兜底。
- `WorkflowSurfaceMath` 里已备好小地图数学：`MinimapFit` / `MinimapLocal` / `MinimapViewportRect` / `MinimapToCanvasLocal` / `MinimapToScroll`（`GUI/Math/WorkflowSurfaceMath.cs` 的这五个同名方法）—— 别自己推。
- 小地图的绘制钩子：适配器类暴露 `protected virtual DrawMinimap(...)`，参数带 Core 的 `MinimapDrawContext`（树、内容/视口包围盒、节点与预映射矩形、拟合变换、圆角、可用右上角）；模板只覆写并默认 `base`。默认绘制必须用 `context.GetMinimapRect(minSize)` 定位，命中/拖拽也用它的小地图矩形。七家签名见 `memory/modules/Templates/architecture.md` §六·轴 3。
- `RulerBand` 要转发给 `WorkflowSpatialEx.SetVirtualizeInset`，否则有标尺的那条边上的节点看不见。

### 3.9 加一家新平台适配器

**每家的做法、平台硬限制与刻意背离见 `adapters/<平台>.md`；新增适配器以 `skills/veloxdev-create-workflow/references/new-adapter.md` 为准。**

**契约（新增一家必须遵守的共性）：**

1. **七个视图角色**：画布宿主、画布变换、视图池、节点拖拽、插槽连接、插槽布局、网格装饰器/小地图。
   逐角色职责表与既有各家的对应类，见 `skills/veloxdev-create-workflow/references/view-layer.md`（七角色表）。
2. **绑定挂在 `DataTemplate` 根上**，附着属性名与 `PART_*` 命名约定见同一份 `view-layer.md`。
3. **`Viewport` 是画布局部坐标，只有适配器写它**；写完同步触发虚拟化（`Templates/Helpers/TreeHelper.Generic.cs` 的 `OnViewportChanged`）。
4. **连线视图首行必须过渲染就绪门**：`if (DataContext is ILinkComponent link && !link.IsRenderReady()) return;`（`GUI/Rendering/WorkflowLinkRenderEx.cs` 的 `IsRenderReady`）。NaN 锚点 = 未测量，这是**跨平台统一**的机制。
5. **插槽锚点写入用 Core 提供的三个函数之一**（按你测量到的坐标系选）：`SlotAnchorFromVisualCenter` / `SlotAnchorFromNode` / `SlotAnchorFromCanvasLocal`（`GUI/Math/WorkflowSurfaceMath.cs` 的这三个同名方法）。WinForms 的 `WorkflowSlotLayoutBehavior` 不走这三个函数：它把可视元素中心经 `PointToSurface`/`PointFromSurface` 换算到坐标宿主（默认最近的视觉 `Canvas`）后写 `Anchor`。
6. **滚轮方向统一：上滚 = 放大**。六家用 `Scale` 坍缩因子：放大即 `Scale *= 1/1.1`（夹在 `[0.1, 10]`；写反成 `delta > 0 ? 1.1 : 1/1.1` 会把方向弄反）。WinForms 视觉相机是**实际缩放**：上滚 `zoom *= 1.1`。两者手指方向一致。
7. **一次缩放的提交顺序**：枢轴 → `Scale` → `EnsureNegativeCover` → 重布局 → `PivotCenterScroll` → `ClampScrollOffset`（`GUI/Math/WorkflowSurfaceMath.cs` 的 `EnsureNegativeCover` 的时序约束）。
8. **既有默认实现可以直接复用**：`TreeDefaultViewModel` / `NodeDefaultViewModel` / `SlotDefaultViewModel` / `LinkDefaultViewModel`（`Templates/ViewModels/`）。一家适配器**不需要**定义新的 ViewModel 类型。
9. **适配器不引用其它适配器**，也没有共享适配器基类 —— 七家各写各的（`Src/Adapters/VeloxDev.*/WorkflowSystem/AttachedBehaviors/`）。能从自家平台 API 拿到的东西不要去 Core 里加开关。
10. **视口位置必须成对：滚动时写回，挂树时恢复。** 写回用 `WorkflowSurfaceMath.ViewportOffsetFromScroll`（世界坐标），恢复用 `ViewportRestoreScroll` + `ClampValue`，各自的逆函数就是对方。**缺一半都算没实现**：只写不恢复 = 存了白存（宿主加载回来停在原点）；只恢复不写 = 存下来的是空。判据用 `HasViewportRestore`（默认 (0,0) 与亚像素不算）。
    **时序是硬要求**：适配器自己第一次 `Refresh`/`UpdateVisibleRegion` 会用控件当前（还没滚过去的）位置**覆盖** `ViewportOffset`，所以捕获必须在它之前。参考实现见七家各自的 `CaptureViewportRestore` + 一个延后队列（`Dispatcher`/`DispatcherQueue`/`MainThread`/`BeginInvoke`/`OnAfterRenderAsync` 各按平台）；每次换树只恢复一次，用树引用去重（`LastRestoreTree`）。
    **适配器不做「没存档就居中」** —— 那是宿主的 UX 决定。

**注册在哪：**

| 要注册的东西 | 位置 |
|---|---|
| 适配器项目本身 | `VeloxDev.slnx`，以及 `Src/Adapters/VeloxDev.<平台>/` |
| 七家对齐的参考实现 | `Src/Adapters/VeloxDev.{WPF,Avalonia,WinUI,MAUI,WinForms,Razor,Jalium}/WorkflowSystem/AttachedBehaviors/` |
| `dotnet new` 模板包 | `Src/Templates/VeloxDev.<平台>.Templates/working/content/` 下的一组模板：`workflow-tree-view`、`workflow-node-view`、`workflow-slot-view`、`workflow-link-view`、`workflow-grid-decorator`、`workflow-minimap-overlay`、`workflow-template-selector`（各含 `.template.config/template.json`） |
| 可运行 demo | `Examples/Workflow/<平台>/` 与 `Examples/Workflow/<平台> Trimmed/`（完整版与 Trimmed 各一套），共享 `Examples/Workflow/Common/Lib/` |
| Skill 里的平台页 | `skills/veloxdev-create-workflow/references/gui/<平台>.md`（文件名必须与 `adapters/<平台>.md` 对齐） |

> **注意**：本表只列**本仓库自己的**注册位置；`Docs/` 文档站点不在本仓库（`.gitignore` 排除 `/Docs/`）。

**模板包的既有约定**（新一家要照抄）：`identity` = `VeloxDev.<平台>.<模板名>`，`shortName` = `<平台小写>-v-<后缀>`（如 `wpf-v-decorator`），`sourceName` = `TemplateClass`，`primaryOutputs` 指向被替换的源文件。样例：`Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-grid-decorator/.template.config/template.json`。

### 3.10 加一个布局阶段

1. 实现 `IWorkflowLayoutStage`（`Name` + `Execute(state, context)`）。
2. 在 `IWorkflowLayoutPlanner.CreateStages(problem, options)` 里按问题/选项决定是否加入；默认规划器返回 `[new HierarchyAlignmentStage(), new TileSeparationStage(policy)]` —— 前者写规范位置（扇出组、扇入合流点、单子边），后者只解冲突。
3. 只写自己负责的数组：位置是 `X`/`Y`，分层/排序/走线用预留的 `Rank`/`Order`/`RouteX`/`RouteY`。pinned 节点一律不写。
4. **不读模型**：`Problem.Nodes`/`Edges` 是快照，`Problem.Sources` 只给 applier；cost 也只读 solved 数组（不读视图已发布曲线）。
5. 并行只能按不相交的 band 分；跨 band 的只读值（如水平软目标）要在并行循环**之前**算好。
6. 测试放 `Src/Test/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/Layout/`，用 `LayoutTestKit` 建树，不碰适配器。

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
- [ ] 七家适配器的 `WorkflowSystem/AttachedBehaviors/`（WinForms 是 `WorkflowSurfaceBehavior` + 通用视觉 `ViewPool` + 三个视图行为，没有 Core `ViewHosting/`；其余六家的池层在 `WorkflowSystem/ViewHosting/`，Razor 除外）
- [ ] `Src/Templates/*` 七套模板包
- [ ] `memory/modules/WorkflowSystem/adapters/*.md` 七份

### 4.3 加**一家新平台适配器**

- [ ] `Src/Adapters/VeloxDev.<平台>/WorkflowSystem/AttachedBehaviors/`（七个角色对应的类）
- [ ] 若这家要接 Core 视图系统（Avalonia 试点）：在 `WorkflowSystem/ViewHosting/` 实现全部层与策略（Factory / Container / Arranger / Scheduler / Diagnostics / PoolPolicy / LayerPolicy / LinkLayer / MeasureHost），再用 `ViewSourcePipeline : ViewSourcePipelineCore<…>` 闭合；池/active/pending 的簿记不要在本家复制，见 [view-hosting.md](view-hosting.md)
- [ ] `VeloxDev.slnx` 注册项目
- [ ] `Src/Templates/VeloxDev.<平台>.Templates/working/content/` 下的一组模板（缺文件 ≠ 无差异）
- [ ] `Examples/Workflow/<平台>/` + `Examples/Workflow/<平台> Trimmed/`
- [ ] `skills/veloxdev-create-workflow/references/gui/<平台>.md`
- [ ] `memory/modules/WorkflowSystem/adapters/<平台>.md`（文件名与上一行对齐）
- [ ] **不要**因此改 Core —— 契约在 Core 里已经收齐（`WorkflowSurfaceMath`、`IWorkflowGridDecorator`、`IWorkflowMinimapOverlay`、`WorkflowSlotUpdateGate`）。平台差异在适配器里消化。

### 4.4 加一个**编译/运行期语义**

- [ ] 结果型信号 partial（`OnProvideRouterContext` / `OnResolveRedirect` / …）或 `IEngineSignalHandler`，或实现 `IRuntimeContext` 的某个组合面（`CompilerEx/` 的 Contracts 目录）
- [ ] 计划模型若需新字段：`CompilerEx/Compile/Model/` 的 `GraphPlan` / `NodePlan` / `PlanEdge` / `LoopRegion`
- [ ] **`GeneralGraphExecutor` 的调度/区域/重定向分支**：`CompilerEx/Runtime/Plan/GeneralGraphExecutor.cs` —— 新结构要接进就绪评估、输入合成与检查点
- [ ] **`Context` 契约**：`CompilerEx/Runtime/Contracts/IRuntimeContext.cs` 与 `CompilerEx/Compile/Contracts/ICompileContext.cs` 加成员会影响所有实现
- [ ] `VeloxDev.Core.Test/WorkflowSystem/CompilerEx/` 的探针节点（`ProbeNodes.cs`）—— 这是唯一覆盖编译/运行路径的测试面
- [ ] AI 工具面的 `CompileWorkflow` / `InspectPlan` / `InspectEngineGraph` / `GetCompileStatus`（`Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Compiler.cs`）—— 它们读最近一次编译产物与计划

### 4.5 加一个 **AI 工具**

- [ ] `WorkflowAgentToolkit` 加方法并在 `BuildToolRegistrations` 注册描述符
- [ ] `WorkflowToolCategory` 加/选分类（`.../Functions/WorkflowToolCategory.cs`）
- [ ] `AgentContextCollector` 若要暴露新的元数据
- [ ] `WorkflowAgentContextProvider` 是**唯一工具来源**（`.../WorkflowAgentContextProvider.cs`），按 `_scope.ContextKey`（= `Version` + 预算用量档）缓存渲染

---

## 五、几个「以为能改、其实不该改」的地方

1. **`WorkflowSlotUpdateGate` 的 NaN 判定不要改成本地化条件**（比如按平台加开关）。它是跨七家统一的渲染时序机制（`GUI/Rendering/WorkflowSlotUpdateGate.cs` 的 `WorkflowSlotUpdateGate` 类声明上方长注释）。
2. **`ClampScrollOffset` 的正负边缘不对称是刻意的**：负边缘返回「增长后的量」，让调用方的正向滚动抵消这次平移（`GUI/Math/WorkflowSurfaceMath.cs` 的 `ClampScrollOffset` 及 `OvershootGrowth`）。
3. **`CanvasLayout.OnCollapsePivotChanged` 与 `OnZoomCenterChanged` 是故意空的**（`GUI/GeometryModels/CanvasLayout.cs` 的同名两个 partial 钩子）：`CollapsePivot` 由适配器在同一次缩放手势里紧挨着 `Scale` 写入，重算会打断这个序列。
4. **`RouterCompileMode` 不是开关**（见 §3.6）。
