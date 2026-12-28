# VeloxDev.WinUI — 架构

> 代码：`Src/Adapters/VeloxDev.WinUI/`（`WorkflowSystem/AttachedBehaviors/`、`WorkflowSystem/ViewHosting/`、`WorkflowSystem/Input/WinUiInputMapper.cs`、`TransitionSystem/` 含 `Samplers/`、`DynamicTheme/ThemeValueConverters.cs`、顶层 `GlobalUsings.cs`）。
> **本模块没有 `adapters/` 子目录**：模块名本身是一个平台。平台差异见 `memory/modules/WorkflowSystem/adapters/winui.md`、`memory/modules/TransitionSystem/adapters/winui.md`、`memory/modules/DynamicTheme/architecture.md`。

---

## 一、一个项目、三条轴、命名空间

项目同时实现三个 Core 模块的平台侧契约；三条轴在程序集内互不引用（`AttachedBehaviors/` 无 `Transition`/`Interpolator`/`ThemeManager`/`ISampler` 符号，`TransitionSystem/` 无 `Workflow` 符号）：

| 轴 | Core 契约 | 本项目落点 | 平台差异记在哪 |
|---|---|---|---|
| WorkflowSystem | 七个视图角色 + 模型事件桥 | `WorkflowSystem/AttachedBehaviors/`、`WorkflowSystem/ViewHosting/`、`WorkflowSystem/Input/` | `memory/modules/WorkflowSystem/adapters/winui.md` |
| TransitionSystem | 宿主 / 解释器 / 调度器 / 帧 pacer / 采样器 | `TransitionSystem/`（平台类型 + 采样器） | `memory/modules/TransitionSystem/adapters/winui.md` |
| DynamicTheme | `IThemeValueConverter` | `DynamicTheme/ThemeValueConverters.cs` | `memory/modules/DynamicTheme/architecture.md` |

**目录名与轴**：`AttachedBehaviors/` 是 WorkflowSystem 的挂载层；`ViewHosting/` 与 `Input/` 也属 WorkflowSystem；`TransitionSystem/` 是第二条轴；`DynamicTheme/` 是第三条轴。

**命名空间**：

| 命名空间 | 谁是主人 |
|---|---|
| `VeloxDev.WorkflowSystem.AttachedBehaviors` | Core 没有；七家适配器各声明一份同名命名空间 |
| `VeloxDev.TransitionSystem` | 与 Core 同带，续写 Core 类型 |
| `VeloxDev.DynamicTheme` | 与 Core 同带 |
| `VeloxDev.Adapters.NativeSamplers` | 与 Core 的 `VeloxDev.TransitionSystem.NativeSamplers` 分开；两边各有同名 `PointSampler` / `SizeSampler` / `ColorSampler` 等不同类型（这里用 `Windows.Foundation.Point` / `Windows.UI.Color`，Core 用 `System.Drawing.*`）。原因与契约差异见 `memory/modules/TransitionSystem/adapters/winui.md` §一 |

**宿主 XAML 用 `using:` 引行为**：`xmlns:behaviors="using:VeloxDev.WorkflowSystem.AttachedBehaviors"`（`Examples/Workflow/WinUI Trimmed/Demo/Views/Workflow/TreeView.xaml`、`NodeView.xaml`，所有 WinUI demo 与模板同理）；写成 WPF 的 `clr-namespace:…;assembly=…` 解析不到类型。

**不解决什么：**

| 不在模块内 | 实际归谁 |
|---|---|
| 七角色职责、附着属性名、`PART_*` 约定、注册位置 | `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 |
| 缩放/平移/虚拟化/槽位锚点数学与共享状态机 | Core `WorkflowSurfaceMath`、`WorkflowSlotUpdateGate`、`SurfaceScrollerCore`、`SurfaceMetricsPush`、`SurfaceViewportRestoreCore`、`SlotLayoutPipelineCore`、`MinimapPipelineCore`、`ViewPoolCore` |
| 契约成员、`FindOrCreate` 的用法 | `memory/modules/TransitionSystem/extension.md` |
| 主题定义、切换时机、转换器激活 | DynamicTheme 模块（转换器激活在生成器，见其 `extension.md`） |
| 生成器 / 分析器 | 本项目不引用分析器包，自身没有 `[VeloxProperty]` |
| 模板包 | `Src/Templates/VeloxDev.WinUI.Templates/` 是纯内容包（`IncludeBuildOutput=false`、`EnableDefaultCompileItems=false`、无 `ProjectReference`）；装模板不带来 `VeloxDev.WinUI` 依赖，宿主需自己引 |
| 网格装饰器本体 | WinUI 适配器没有 `WorkflowGridDecorator` 实现；demo 有 `Examples/Workflow/WinUI Trimmed/Demo/Views/Workflow/WorkflowGridDecorator.cs`（`sealed class : Grid, IWorkflowGridDecorator`）；Razor 在适配器里另有一份；七家模板包都有 `workflow-grid-decorator` 内容项。契约 `RulerBand` 经 `SurfaceMetricsPush.PushGrid` 转给 `SetVirtualizeInset` |

---

## 二、`TransitionSystem/`：注册、工厂与线程

### 2.1 三条注册路径，只有一条需要宿主动手

| 要注册的东西 | 注册点 | 发生时机 |
|---|---|---|
| 全部采样器 | `Interpolator` 的静态构造（`TransitionSystem/Interpolator.cs`） | 第一次构造 `Transition<T>` 时：Core 字段 `protected TInterpolatorCore interpolator = new();`（`Src/Core/VeloxDev.Core/TransitionSystem/Effects/Transition.cs`） |
| 采样器所在的宿主/解释器/优先级 | `TransitionScheduler<TTarget>` 的基类类型实参（`TransitionSystem/TransitionScheduler.cs`） | 编译期写死 |
| DynamicTheme 的调度器工厂 | `Interpolator.CreateScheduler` | 宿主显式调 `ThemeManager.SetPlatformInterpolator(new Interpolator())` |

没有程序集级入口，也没有 `Initialize()`；静态构造只有 `Interpolator` 的一处。只用 `Transition<T>` 的宿主无需额外操作；只走 DynamicTheme 的宿主漏掉 `SetPlatformInterpolator` 会静默瞬切。

`CreateScheduler` 里的类型实参在 `Transition.cs` 的 `Transition<T>` 基类列表、`TransitionScheduler.cs` 的类声明、`Interpolator.cs` 的 `CreateScheduler` 三处出现。`effect is ITransitionEffect<DispatcherQueuePriority>` 只认这个优先级类型，传别家的 `TransitionEffect` 会静默返回 `null`（没有调度器、没有动画、没有异常）。实际用于创建调度器的是 Core `TransitionSchedulerCore<UIThreadInspector, TransitionInterpreter, DispatcherQueuePriority>.FindOrCreate(target)`；`TransitionScheduler<TTarget>` 的 `TTarget` 未被使用、全仓无构造点，`new TransitionScheduler<T>()` 不进 `MutualSchedulers`，`TransitionCore.Exit` / `Pause` / `Seek` 通过 `CollectSchedulers` 找回 run 时找不到它（`Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionScheduler.cs` 的 `FindOrCreate`，`Effects/Transition.cs` 的 `CollectSchedulers`）。

### 2.2 线程判定：先问 target，再问缓存的 UI 线程，并自己报存活

`UIThreadInspector`（`UIThreadInspector.cs`）：

1. `QueueFor(target)`：target 是 `DependencyObject` 且有 `DispatcherQueue` 就取它自己的；没有时由 `EnsureQueue()` 懒捕获当前线程队列，用 `Interlocked.CompareExchange` 存进静态字段（首次非空者胜）。
2. `CaptureUIThread()` 是给「target 不是 `DependencyObject`」宿主主动交队列的入口；非 UI 线程抛 `InvalidOperationException`；WinUI 侧文件内无调用。
3. `ThreadFor` 返回 `ThreadRef.From(QueueFor(target))`；`IsCurrentThread` 用 `thread.TryGet<DispatcherQueue>(out var queue) && queue.HasThreadAccess`。
4. `InternalPriority` 是 `DispatcherQueuePriority.Normal`；`TransitionEffect.Priority` 默认 `DispatcherQueuePriority.High`（`TransitionEffect.cs` 注释：以 High 排队帧写入，让它们在渲染前处理以减少卡顿）。适配器的 `DispatcherQueueFramePacer` 继承 Core `DispatchedFramePacer`，续体以 `Normal` 投回 `DispatcherQueue`。

`PostCore`：

```csharp
if (!thread.TryGet<DispatcherQueue>(out var queue)) return false;
var accepted = queue.TryEnqueue(priority, () => action());
Lifetime.SetAlive(accepted);
return accepted;
```

`Lifetime` 定义在 Core `TransitionSystem/Runtime/TransitionHostBase.cs`（`protected ApplicationState Lifetime`），`IsAlive` 转发它，消费方是 Core `TransitionSystem/Sampling/SamplerSet.cs` 的 `CanSetValue() => _host.IsAlive`（每次写属性的闸门）。队列拒绝一次 `TryEnqueue` 会把宿主标记为不存活、属性写入停止；下一次接纳会恢复。`ApplicationState.SetAlive` 明确双向（`Src/Core/VeloxDev.Core/Lifetime/IApplicationState.cs` remarks 点名 WinUI）。

### 2.3 类型形状

- `State : StateCore`（`State.cs`）、`Transition : TransitionCore`（`Transition.cs` 的 `Transition` 类）是空壳；状态字段加在这里，不改 Core。
- `TransitionEffects` 是非 `static` 类，含三个可写静态预设（`Empty` / `Theme` / `Hover`，进程级）；`Transition<T>` 的 `Property(...)` 重载组覆盖平台类型（`ICollection<Transform>` 重载在单元素时保留其运行时类型，不包成 `TransformGroup`；多元素才包）。
- `TransitionInterpreter` 声明为 `partial`，当前只有一份声明；`CreateFramePacer(object target, IThreadAffinity affinity)` 在 `affinity.ThreadFor(target).TryGet<DispatcherQueue>` 失败时返回 `null`（没有 pacer，动画照跑）。`Transition.cs` 的 `#if !NETSTANDARD2_0` 块包 `System.Numerics` 重载，在本 TFM 恒为真（§四）。

---

## 三、`WorkflowSystem/`：挂载、驱动与视图

### 3.1 八种挂法与宿主门槛

| 角色 | 怎么挂 | 宿主类型门槛 | 每元素状态 | 需要谁的 `DataContext` |
|---|---|---|---|---|
| 画布宿主 `WorkflowSurfaceBehavior` | `IsEnabled="True"` + `ZoomEnabled` + `*Name` + `LinkMenuKey` | `UserControl`（`OnIsEnabledChanged` 的 `d is not UserControl`） | 私有附着 DP `State`，装 `SurfaceState` | 宿主自己的 DC 是 `ITreeComponent` |
| 插槽布局 `WorkflowSlotLayoutBehavior` | `IsEnabled="True"` + `SlotNames` / `SlotEnumeratorNames` / `CoordinateHost*` | `UserControl` | 私有附着 DP `State`，装 `LayoutState` | 被挂的 `UserControl` 的 DC 是 node VM |
| 节点拖拽 `WorkflowNodeDragBehavior` | `IsEnabled="True"` + `CoordinateHostName/Type` | `UIElement`（最宽） | 私有附着 DP `State`，装 `DragState` | 自己或任一祖先（`ResolveNode`） |
| 插槽连接 `WorkflowSlotConnectionBehavior` | `IsEnabled="True"` | `Control` | 无 | 必须是自己；`sender is Control { DataContext: ISlotComponent }` |
| 视图池 `ViewPool` | 赋 `ItemsSource` + 可选 `TemplateSelector` | `Panel` | `ConditionalWeakTable<Panel, ViewSourcePipeline>`（`ViewPool.Systems`） | 不读；它是写 DC 的一方（`ViewContainer.Activate`） |
| 画布变换 `WorkflowCanvasTransformBehavior` | 不用挂：被写值的通道（`ApplyLayout` 调 `WorkflowCanvasTransformBehavior.Apply`） | `UIElement` | 无 | 不读 |
| 小地图 `WorkflowMinimapOverlay` | 继承它 + 赋 `WorkflowTree` / `ScrollViewerName` | 继承（`public class : Canvas, IWorkflowMinimapOverlay`，模块内可继承元素类） | 实例字段 | 不读 |
| 模型事件桥 `WorkflowEvents` | 绑 `Node` / `Slot` / `Tree` 到 sink | `FrameworkElement` | `ConditionalWeakTable<FrameworkElement, Attachment>`（`WorkflowEvents.Attachments`） | 订阅跟随元素 DC 与 `DataContextChanged` |

`IsEnabled` 与 `ZoomEnabled` 默认 false（`PropertyMetadata(false, …)`）；`ViewPool` 与 `WorkflowCanvasTransformBehavior` 没有 `IsEnabled`。`WorkflowSurfaceBehavior` / `WorkflowSlotLayoutBehavior` / `WorkflowNodeDragBehavior` 的 `Attach` 首行先 `Detach`，`Detach` 末尾 `ClearValue(StateProperty)`；`WorkflowSlotConnectionBehavior` 直接在 `OnIsEnabledChanged` 里退订/重订（无 `State`）；重复置 `True` 不叠加订阅。插槽连接挂到插槽外层容器在 DC 不在自己身上时静默不生效；节点拖拽会沿祖先找 DC。

### 3.2 `Refresh` 与滚动热路径

`Refresh(UserControl)` = `RefreshCore(host, resolveParts: true)`：

1. `if (!GetIsEnabled(host)) return;`
2. 取/建 `SurfaceState`，`Restore ??= new SurfaceViewportRestoreCore()`，`Host = host`；
3. `ResolveNamedControls(host, state, force: resolveParts)` → `EnsureRulerOverlayHosted` → `WireLinkMenu` → `CaptureViewportRestore` → `ApplyLayout` → `UpdateVisibleRegion` → `QueueViewportRestore` → `RefreshWheelBinding`。

**触发**：`Attach` 里先 `ResolveNamedControls(force:true)` 再 `Refresh`；`OnLoaded`、`OnDataContextChanged` 调 `Refresh`（force 路径）；`OnViewChanged` 在中间帧调 `RefreshScrollFeedback`（只 `ApplyLayout(pushParts:false)` + `UpdateVisibleRegion`），落地帧调 `RefreshCore(resolveParts: false)`；宿主显式调用。

**部件解析与订阅**：`SurfaceState.Parts` 是 Core `SurfacePartRegistry`，`SurfaceState.PartBindings` 是一组 `SurfacePartBinding`。`ResolveNamedControls` 比较五个名字；`force=false` 且 `NamesResolved` 且五个名字都没变时直接返回（不跑 `FindName`）；不满足时用 `control.FindName(name)` 解析 `ScrollViewer` / `Canvas` / `GridDecorator` / `MinimapOverlay` / `PointerPressSource` 并 `Parts.Set`（同引用不重订，换实例先退旧订新）。`ScrollViewer` 绑定负责 `ViewChanged`、`SizeChanged`、`RehookWheel`；`Canvas` 绑定负责翻译标记复位与 `RehookWheel`；`PointerPressSource` 订阅 `PointerPressed`。`ReleaseParts` 释放绑定、清空注册表并 `UnhookWheel`。名字解析失败静默（`FindName` 返回 null）；模板换掉后靠 `Loaded` / `DataContextChanged` / 公开 `Refresh`（force）重新解析。

**滚轮宿主**：`HookWheel` 挂在下代 `ScrollContentPresenter`（缺省退回 `Canvas`）并用 `AddHandler(..., handledEventsToo: true)`；`RefreshWheelBinding` 只在宿主引用变化时重挂；`ReleaseParts` 末尾 `UnhookWheel`。普通滚轮与 Ctrl+滚轮都经 `OnSurfaceWheel` 路由到输入面或 `SurfaceScrollerCore`。

**在途滚动补偿**：`RequestScroll` 记录 `PendingScrollX/Y` 并调 `ApplyLayout` 把内容按目标位置摆放后再 `ChangeView`；`TryClearPendingScroll` 在 `OnViewChanged` 落地或超出可滚范围时清目标；150 ms 一次性 `DispatcherQueueTimer` 兜底清掉被夹取/忽略的目标。`TryRequestScroll(source, x, y)` 是共享写入口，小地图的 `ApplyScrollOffsets` 也走它（找不到表面才退回 `ChangeView`）。

### 3.3 名字解析：模板域、祖先链、插槽枚举

| 找什么 | 机制 | 成员 / 路径 |
|---|---|---|
| 插槽 / 坐标宿在**当前 node 模板**的 `x:Name` 域 | `owner.FindName(name)` | `WinUiSlotPartLocator.FindNamedSlot`（`WorkflowSlotLayoutBehavior.cs` 的嵌套类；Core `ISlotPartResolver`） |
| `ItemsControl` 枚举出来的插槽 | 先 `owner.FindName(name)` 拿 `ItemsControl`，再 `ContainerFromIndex(i)` 沿视觉树找 `DataContext is ISlotComponent` 的后代 | `WinUiSlotPartLocator.FindEnumeratedSlots`；容器/尺寸未就绪触发 `ScheduleRetry`（Low）。枚举项在 item template 里，宿主名称域不可达 |
| `CoordinateHostName` 指向的控件 | 从自身沿视觉祖先逐个比 `.Name` | `ResolveNamedHost`（`WorkflowSlotLayoutBehavior` 与 `WorkflowNodeDragBehavior` 各自一份）；名字没配或找不到时按 `CoordinateHostType` 或 `typeof(Canvas)` 往上找 |
| 表面五个 `*Name` 部件 | `ResolveNamed<T>(control, name)` = `control.FindName(name) as T` | `WorkflowSurfaceBehavior.ResolveNamedControls` |

`WorkflowSlotLayoutBehavior` 通过 Core `SlotLayoutPipelineCore` 驱动：`RebuildPipeline` 用 `SlotLayoutConfiguration(SlotNames, SlotEnumeratorNames, CoordinateHostName, CoordinateHostType)` 建流水线；`WinUiSlotPart` 用 `TransformToVisual` 给 `CanvasLocal` 坐标，`WinUiSlotMeasurementHost` 读写 node size / slot Anchor；`OnNodePropertyChanged` 只看 `pipeline.WatchedPropertyNames`；`OnConfigurationChanged` 重建流水线重测。`OnLayoutUpdated` 在配置了坐标宿时让位给宿主级 hook；`OnSizeChanged` 直接重测。

### 3.4 ViewHosting：几何、模板、分批

- `ViewArranger.ApplyGeometry`：`INodeComponent` 写 `Canvas.SetLeft/SetTop/SetZIndex`，`Size > 0` 写 Width/Height，`Size <= 0` 时写 `double.NaN`（未测量让平台按内容定尺寸）；`ILinkComponent` 分支**什么都不写**（Trimmed offset frame 与完整版自身包围盒都自己定位）。`ViewContainer` 不摘池化视图（`Detach` 空），`Deactivate` 先 `Release` 布局订阅再清 DC、Collapsed；`Activate` 设 DC 与 Visible；`SetZOrder` 不写（节点 z 由 `ViewArranger` 按 `Anchor.Layer` 写）。
- `ViewLayoutTracker` 是 `ViewArranger` 与 `ViewContainer` 共用订阅表：`Track` 只认 `Anchor` / `Size` / `Sender` / `Receiver` / `Slot.Anchor`；UI 线程直接重摆；跨线程时每个视图只排一个 `DispatcherQueuePriority.Low` 闭包，落地时确认 `_entries[view].Source` 仍为该 item；入队被拒复位 `queued`。
- `ViewFactory` 按运行时 `Type` 缓存 `DataTemplate`；先问 `DataTemplateSelector`，再沿 `_panel` 父链找资源，再 `Application.Current.Resources`；键匹配支持字符串名 / `FullName` / 去 `ViewModel` 后缀的 `…Template` / 类型键。`ViewPool` 的 `ItemsSource` 或 `TemplateSelector` 任一变化都走 `Rebuild`（`Cleanup` 旧 system，再按新配置建 `ViewSourcePipeline`）；`panel.DispatcherQueue` 为 null 时挂 `Loaded` 等就绪再建；`panel.Unloaded` 触发 `Cleanup`。
- `ViewScheduler` 用 Core `ViewBatchPump<DispatcherQueuePriority>`：`BatchPriority = Normal`，批内继续执行；连续批超出预算后以 `Low` 让出给渲染/输入；`Schedule` 前 `ResolvePump`，`DispatcherQueue` 暂未取得时保持未解析并在下一次重试；`ViewSourcePipeline` 的批大小/预算来自 `AdaptiveViewPoolPolicy`。`ViewLayerPolicy` 返回常量 0（节点模板自己绑 z）；`ViewLinkLayer` 不接管连线；`ViewMeasureHost` 不显式测量。`ViewDiagnostics` 是空诊断层。

### 3.5 小地图：Core 管线 + 形状池

`WorkflowMinimapOverlay : Canvas, IWorkflowMinimapOverlay` 构造 `MinimapPipeline`（Core `MinimapPipelineCore<WorkflowMinimapOverlay, IMinimapRenderer<…>, IMinimapViewportHost, IMinimapInputHost>`，由 `MinimapRenderer` / `MinimapViewportHost` / `MinimapInputHost` 组成）：

- `pipeline.RenderRequested` → `MarkDirty()`；跨线程时先 `TryEnqueue` 回 UI 线程；`ScheduleRebuild` 在 16 ms `DispatcherQueueTimer` 空闲时启动（节流不是去抖）；`RebuildShapes` 停表、`RefreshPipelineSettings`、`pipeline.Refresh()`、`pipeline.Render(this)`。
- 默认绘制是 `protected virtual DrawMinimap(MinimapDrawContext)`：保留节点 / 视口 / 背景 / 边框矩形池，节点按内容指纹（`ComputeNodeFingerprint`）变化才重写形状；`DrawEmptyFrame` 在无内容时清成空框。`Clip` 裁到缩略图矩形。核心映射/放置/树订阅/拖拽换算在 Core `MinimapPipelineCore`。
- 指针：`MinimapInputHost` 交 `PointerPosition` / `IsPressed` / `CurrentPointer` 与 `Capture`/`Release`；`pipeline.PointerPressed()` 在命中 `MinimapRect` 时把视口中心导航到按下点、置 dragging、捕获指针；移动/释放/失捕获转发。`RefreshPipelineSettings` 把 `MinimapWidth/Height`、`MinimapMinSize`、`ContentPadding`、圆角、`AvailableRight/Top/Bottom`、`MinimapMargin`、`IsMinimapVisible`、`ClampRect` 灌进 pipeline。
- `ScrollViewer`：`ScrollViewerName` 是无回调普通 DP；`Loaded` 时 `ResolveScrollViewer` 沿视觉树上溯到最近 `UserControl` 再 `FindName`；`ScrollViewer.SizeChanged`（Low 延后）用 `ActualWidth/Height` 更新 `ViewportWidth/Height` 并 `MarkDirty`；`Loaded` 重设 `pipeline.Tree`；`Unloaded` 清树、退订 `SizeChanged`、停表、释放指针状态。`ApplyScrollOffsets` 先 `WorkflowSurfaceBehavior.TryRequestScroll`，失败才 `ChangeView`。
- `RulerBand` 与 `GridDecoratorName` / inset 的坑见 §五·8。

### 3.6 输入与连线交互

- `WinUiInputMapper` 是平台输入的翻译点：键码（含左右修饰键与无侧键码映射）、修饰键（`InputKeyboardSource.GetKeyStateForCurrentThread`）、鼠标键；事件参数从池租借并归还。`WorkflowSurfaceBehavior` 的 `RoutePointer` 把位置按 `ToCanvasLocalCoordinates` 转为画布局部坐标，`ResolveTarget` 先看 DataContext 的 `INodeComponent`/`ISlotComponent`，再 `tree.HitTestVisibleLinks`。
- 右键菜单：`LinkMenuKey` 是资源键（`LinkMenuKeyProperty` 注释解释不能用 `{StaticResource}`）；`WireLinkMenu` 在每次 `Refresh` 重查资源，配置菜单开合挂起 `WorkflowInput.IsSuspended`，`LinkRemoved` 事件隐藏菜单；`ShowLinkMenu` 只认右键且 Target 是 `ILinkComponent`，经 `Canvas.TransformToVisual(anchor)` 得 Flyout 位置，把 `link` 赋给每个 `FrameworkElement` 条目。
- 焦点：`RoutePointer` 在 `input.HoveredLink is not null` 时把焦点交给 `state.ScrollViewer`（`Focus(FocusState.Pointer)`），不放 host；`Attach` 注释解释 host 会抢节点卡输入框。`OnLinkKeyDown` 用 `input.PointerTarget` 把任意键经 `WinUiInputMapper.KeyDown` 路由，只吞 `VirtualKey.Delete`；`OnLinkKeyUp` 同理。表面按下处理器带 `handledEventsToo:true`，`state.PressRouted` 防止同一物理按下被组件与表面重复路由。`RouteComponentPress` 由节点拖拽与插槽连接行为调用，返回句柄供 `PreventDefault`。
- `IsSurfaceBlankInteraction`：节点/插槽用 `DataContext is INodeComponent or ISlotComponent`，连线用 `DataContext is ILinkComponent`；只有 `ScrollContentPresenter` 靠类型名判断。平移在 `OnPointerPressed` 判空白后捕获并更新 `Canvas.Translation` 的偏移补偿（`OnCanvasPanMoved`）。

---

## 四、`GlobalUsings.cs` 与 `VeloxDev.WinUI.csproj`

**`GlobalUsings.cs` 三行，七个适配器逐字相同**：`global using VeloxDev.TransitionSystem` / `VeloxDev.TransitionSystem.Abstractions` / `VeloxDev.Threading`。

- TransitionSystem 文件不写 `using VeloxDev.TransitionSystem;` 仍能用 `InterpolatorCore`、`ISampler`。
- 不含 `VeloxDev.WorkflowSystem`；`AttachedBehaviors/` 与 `ViewHosting/` 需要 WorkflowSystem 的文件各自写 `using`。
- `global using` 是编译期的，不随包或 `ProjectReference` 传给消费者；宿主要用 `Transition<T>` 仍需自己 `using VeloxDev.TransitionSystem;`。

**`VeloxDev.WinUI.csproj`**：

| 事实 | 锚点 | 后果 |
|---|---|---|
| `<TargetFrameworks>net10.0-windows10.0.19041.0</TargetFrameworks>` | `TargetFrameworks` | 单 TFM；`TargetPlatformMinVersion` 是 `10.0.17763.0`，与它不同 |
| `RuntimeIdentifier` 默认 `win-x64`；`RuntimeIdentifiers` 默认 `win-x64;win-arm64;win-x86`（都带空值条件） | `RuntimeIdentifier` / `RuntimeIdentifiers` | 输出路径带 rid（`bin/Debug/net10.0-windows10.0.19041.0/win-x64/`） |
| `UseWinUI=true`、`WinUISDKReferences=false`、`EnableCoreMrtTooling=false` | 对应属性 | 关闭默认注入的 XAML 引用与 MRT 资源工具；demo 的 `WinUISDKReferences` 同为 false |
| `Nullable=enable`、`LangVersion 15.0`、`AllowUnsafeBlocks=true`、`EnableTrimAnalyzer`/`EnableAotAnalyzer`（net10 兼容） | 对应属性 | 模块里部分文件重复 `#nullable enable`（`ThemeValueConverters.cs`、`UIThreadInspector.cs`）是冗余 |
| 没有 `GenerateDocumentationFile`、没有 `NoWarn` | — | 不产 XML 文档；与 WPF 的 `NoWarn` 情形不同 |
| Debug `ProjectReference` / 非 Debug `PackageReference VeloxDev.Core` | `ProjectReference`/`PackageReference` | 双轨互斥，Release 用 csproj 的 `Version` |
| `GeneratePackageOnBuild=true`、`PackageIcon`、`PackageReadmeFile` | 对应属性 | 打包；版本以 csproj 为准 |

**条件编译**：`TransitionSystem/Transition.cs` 的 `#if !NETSTANDARD2_0` 包 `System.Numerics` 重载（`Vector2`/`Vector3`/`Vector4`/`Quaternion`）；当前 TFM 不带 netstandard，这组重载恒编入。同文件 `RectangleF` 重载用 `System.Drawing.RectangleF`（`System.Drawing.Primitives`），无守卫。加 `netstandard2.0` 会让 `System.Numerics` 组消失（Avalonia 的 TFM 含 netstandard2.0，其守卫有实际作用）。

**demo 耦合**：`Examples/Workflow/WinUI Trimmed/Demo/Demo.csproj`、`Examples/Transition/WinUI/Demo/Demo.csproj`、`Examples/Workflow/WinUI/Demo/Demo.csproj` 都用 `SetTargetFramework` 锁到 `net10.0-windows10.0.19041.0` 再引用本项目；demo 的 `Microsoft.WindowsAppSDK` 版本高于本项目的版本，两个版本在同一个进程里并存，升一侧前核对另一侧。

---

## 五、陷阱（带依据）

1. **参考实现 Trimmed 的 code-behind 是宿主接线**。`Examples/Workflow/WinUI Trimmed/Demo/Views/Workflow/TreeView.xaml.cs` 在 `DataContextChanged` 把树 `IInputEvents` 的 `KeyDown` / `PointerWheelChanged` 接到宿主（树级撤销/重做与 Shift 横滚）；`GetTempPath` / `DispatcherTimer` / `File.AppendAllText` 在该项目下无命中。`.xaml` 与 `.xaml.cs` 可按当前形状照抄。
2. **池化视图的几何订阅由 `ViewLayoutTracker` 持有并重校验**。`ViewArranger.Arrange` 每次按新 item 退旧订、摆几何、重订；`ViewContainer.Deactivate` / `Destroy` 释放。跨线程闭包落地先确认 `_entries[view].Source` 仍是该 item；回收复用后旧几何不会写到新宿主。入队被拒复位 `queued`。
3. **滚动热路径不是全量刷新**。`OnViewChanged` 中间帧走 `RefreshScrollFeedback`（`ApplyLayout(pushParts:false)` + `UpdateVisibleRegion`），落地帧走 `RefreshCore(resolveParts:false)`；`ResolveNamedControls` 在 `force:false` 且五个名字未变时短路；`SurfacePartBinding` 只在部件实例变化时退订/重挂。要加成本，先看 `RefreshCore` / `ApplyLayout` / `UpdateVisibleRegion`（每滚动帧都会跑）。`RefreshWheelBinding` 在滚动落地帧也会运行，但宿主引用不变时直接返回。
4. **模板缓存按 `Type` 键、跟随 system 生命周期**。`ViewFactory.FindTemplate` 读取短路在 `_templates.TryGetValue`；`DataTemplateSelector` 对同一类型的第二次不会被再次询问。换 selector 或 `ItemsSource` 走 `ViewPool.Rebuild` 建新 `ViewSourcePipeline`，新 `ViewFactory` 缓存为空；没有单独清缓存的 API。
5. **`WorkflowCanvasTransformBehavior.OnTransformChanged` 的注释与代码不符**。注释说节点/连线视图把 `RenderTransform` 绑到该属性，`WorkflowSurfaceBehavior.ApplyLayout` 实际把偏移同时写进 `Canvas.Translation`（注释：WinUI 子元素不把 RenderTransform 绑到 `CanvasTransformBehavior.Transform`），并把同一枚 `TranslateTransform` 写到宿主附着属性供参考/绑定。照注释去补 `RenderTransform` 绑定会和 `Canvas.Translation` 叠加成双倍位移；对应 `memory/modules/WorkflowSystem/adapters/winui.md` §四·P1。
6. **`IsSurfaceBlankInteraction` 的命中判定**：节点/插槽/连线都用 `DataContext` 契约类型（`IsWorkflowNodeOrSlotVisual` / `IsWorkflowLinkVisual`），只有 `ScrollContentPresenter` 用类型名字符串；新增 WinUI 内部类名不应进入硬编码字符串命中。
7. **`ViewPool` 的生命周期挂在 `Panel` 上**：`ConditionalWeakTable<Panel, ViewSourcePipeline>`（`ViewPool.Systems`）+ `panel.Unloaded`（`Rebuild` 订阅）；`Unloaded` 时 `Cleanup` 释放旧 system 并 `Systems.Remove`；`Rebuild` 在 `panel.DispatcherQueue` 为 null 时挂 `Loaded` 等就绪再建。`ItemsSource=null` 会走 `Rebuild` 清理；没有单独「拆下」API。
8. **小地图的 `RulerBand` 恒为 0，虚拟化 inset 读的是 `GridDecoratorName` 上的装饰器**。`WorkflowSurfaceBehavior.UpdateGridDecorator` → `SurfaceMetricsPush.PushGrid` → `tree.SetVirtualizeInset(left/top: decorator.RulerBand)`；把 `GridDecoratorName` 指到小地图会编译通过、不抛，inset 静默为 0（标尺带下节点被提前裁掉）。`MinimapOverlayName` 与 `GridDecoratorName` 独立解析。`ScrollViewerName` 无回调，晚设/重建后只有下一次 `Loaded` 或重载才重新解析。
9. **`ViewArranger` 对连线不写几何**。`ILinkComponent` 分支为空；Trimmed 用 offset frame，完整版用自身包围盒，两者自定位。往连线分支补 `Canvas.SetLeft/SetTop` 会抹掉自定位，整条线平移一个覆盖量；节点分支 `Size <= 0` 写 `NaN` 是刻意的（`Width=0` 在 WinUI 是真的 0 宽）。
10. **`WorkflowMinimapOverlay` 形状池 + 指纹**：`MappedNodes` 会被原地改写，不能用列表引用当版本；`DrawMinimap` 按内容指纹跳过形状写入；`DrawMinimap` 是 `protected virtual`，子类覆写并调 `base` 才能保留默认绘制。
11. **`RoutePointer` 的焦点目标**：悬停连线时 `ScrollViewer.Focus(FocusState.Pointer)`，不是 `host.Focus()`；`OnLinkKeyDown` 只吞 `Delete`、其余键转发给 `input.PointerTarget`；`state.PressRouted` 防止表面与组件行为对同一物理按下重复路由。

---

## 六、入口：我要改 X 先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 画布平移 / 缩放 / Ctrl+滚轮 / 空白判定 / 平移到边扩张 | `WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs`（数学在 Core `WorkflowSurfaceMath`） |
| 连线右键菜单 / 悬停焦点 / Delete / 视口恢复 | 同上（`WireLinkMenu`、`ShowLinkMenu`、`OnLinkKeyDown`、`RoutePointer`、`CaptureViewportRestore`、`QueueViewportRestore`） |
| 模型改完让视图重算 | 同上 `Refresh(UserControl)`；先看 §3.2 的滚动路径 |
| 节点拖拽落点与坐标宿主 | `WorkflowSystem/AttachedBehaviors/WorkflowNodeDragBehavior.cs` |
| 插槽锚点写回、刷新时机 | `WorkflowSystem/AttachedBehaviors/WorkflowSlotLayoutBehavior.cs` + Core `SlotLayoutPipelineCore`（`WinUiSlotPartLocator`） |
| 插槽两阶段连接命令 | `WorkflowSystem/AttachedBehaviors/WorkflowSlotConnectionBehavior.cs` |
| 视图池、`DataTemplate` 查找、分批 | `WorkflowSystem/ViewHosting/`（`ViewSourcePipeline`、`ViewFactory`、`ViewContainer`、`ViewScheduler`、`ViewArranger`、`ViewLayoutTracker`）+ `AttachedBehaviors/ViewPool.cs` |
| 小地图外观与导航 | `WorkflowSystem/AttachedBehaviors/WorkflowMinimapOverlay.cs` + Core `MinimapPipelineCore` + `ViewHosting/Minimap*.cs` |
| 模型事件接给宿主 sink | `WorkflowSystem/AttachedBehaviors/WorkflowEvents.cs`（转发在 Core `WorkflowEventRelay`） |
| 画布变换的值（写值处） | `WorkflowSurfaceBehavior.ApplyLayout`（不是 `WorkflowCanvasTransformBehavior.cs`，后者只有 DP + 空回调） |
| 输入键码/修饰键/鼠标键翻译 | `WorkflowSystem/Input/WinUiInputMapper.cs` |
| 线程、优先级、pacer、调度器、`Lifetime` | `TransitionSystem/`；差异见 `memory/modules/TransitionSystem/adapters/winui.md` |
| 让某个 WinUI 类型可动画 | `TransitionSystem/Samplers/` + `TransitionSystem/Interpolator.cs` 静态构造 |
| 主题字符串 → 值 | `DynamicTheme/ThemeValueConverters.cs`（`ThemeResourceLookup` 递归 `ThemeDictionaries` 与 `MergedDictionaries`） |
| 包结构、TFM、rid、双轨引用 | `VeloxDev.WinUI.csproj` |
| 宿主最小样本 | `Examples/Workflow/WinUI Trimmed/Demo/Views/Workflow/` 的 `TreeView.xaml`（画布宿主/装饰器/视图池/小地图）、`NodeView.xaml`（节点/插槽布局/拖拽）、`SlotView.xaml`、`LinkView.xaml`、`InfoOverlay.xaml`；code-behind 见 §五·1 |

---

## 七、这份文件没写的东西

- 七角色成员、`PART_*` 命名约定、角色职责表：`memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 与 `skills/veloxdev-create-workflow/references/practices/view-layer.md`。
- 本家平台硬限制、刻意背离、逐条坑（无 Preview、无公共 `OnRender`、`LayoutUpdated`、名称域只有 `FindName`、合成平移与 offset frame、优先级三档、WinRT 激活、类型名字符串命中测试）：`memory/modules/WorkflowSystem/adapters/winui.md`。
- 采样器逐项分析、`DispatcherQueueTimer` 帧 pacer、`Lifetime.SetAlive` 取舍：`memory/modules/TransitionSystem/adapters/winui.md`。
- 主题切换完整流向、两级缓存、生成器激活：`memory/modules/DynamicTheme/architecture.md`。
- 工作流宿主写法（`using:` 命名空间、`Clip="{x:Null}"`、offset frame 模板、`NodeView` 的 Viewbox 与 `PART_*` 摆位）：`skills/veloxdev-create-workflow/references/practices/gui/winui.md`。
- 验证线入口：`Src/Test/Functional/AutoTest/Samplers/VeloxDev.SamplerTest.csproj`、`Conformance/WinUiConformance.cs`、`LoadMode/WinUiLoadMode.cs`、`Drivers/WinUIDemoDriver.cs`。

---

## 八、Demo 工作台（示例侧，不是适配器）

`Examples/Workflow/WinUI/Demo/` 是完整四区外壳：活动栏（资源管理器 / 运行 / MCP 服务器）+ 侧栏 + 主区（流程图 / 输出两个标签）+ 右侧检查器（属性 / AI 助手）+ 状态栏。`Views/Workflow/TreeView.xaml` 是整壳；`TreeView.xaml.cs` 负责页签切换、运行列表与元素列表的选择同步（`_syncingRunSelection` / `_syncingElementSelection` 门），`RunTaskList` 绑 `Runs.Tasks`，运行状态变化经 `OnRunsPropertyChanged` 同步 `Selected`。`Themes/Tokens.xaml` 提供色板，`Views/Workflow/WorkbenchConverters.cs` 提供 `ZoomPercentConverter` / `DepthIndentConverter` / `ZeroToVisibilityConverter` / `HexColorToBrushConverter`，`Views/Workflow/BooleanToVisibilityConverter.cs` 提供 Bool 可见性转换，`WorkflowGridDecorator.cs` 绘制网格/标尺。`Examples/Workflow/WinUI Trimmed/` 是适配器最小参考实现；完整 demo 的页面与面板状态见上述文件。
