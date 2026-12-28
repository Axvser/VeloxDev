# VeloxDev.WPF — 架构

> 代码：`Src/Adapters/VeloxDev.WPF/`（`WorkflowSystem/AttachedBehaviors/`、`WorkflowSystem/ViewHosting/`、`WorkflowSystem/Input/`、`TransitionSystem/` 含 `Samplers/`、`DynamicTheme/ThemeValueConverters.cs`、顶层 `GlobalUsings.cs`）。
> **本模块没有 `adapters/` 子目录**：模块名本身是一个平台。平台差异见 `memory/modules/WorkflowSystem/adapters/wpf.md`、`memory/modules/TransitionSystem/adapters/wpf.md`、`memory/modules/DynamicTheme/architecture.md`。

---

## 一、一个项目、三条轴、三份契约

项目同时实现三个 Core 模块的平台侧契约，三条轴在程序集内互不引用（`AttachedBehaviors/` 无 `Transition`/`Interpolator`/`ThemeManager`/`ISampler` 符号，`TransitionSystem/` 无 `Workflow` 符号）：

| 轴 | Core 契约 | 本项目落点 | 平台差异记在哪 |
|---|---|---|---|
| WorkflowSystem | 七个视图角色 + 模型事件桥 | `WorkflowSystem/AttachedBehaviors/`、`WorkflowSystem/ViewHosting/`、`WorkflowSystem/Input/` | `memory/modules/WorkflowSystem/adapters/wpf.md` |
| TransitionSystem | 宿主 / 解释器 / 调度器 / 帧 pacer / 采样器 | `TransitionSystem/`（平台类型 + 采样器） | `memory/modules/TransitionSystem/adapters/wpf.md` |
| DynamicTheme | `IThemeValueConverter` | `DynamicTheme/ThemeValueConverters.cs` | `memory/modules/DynamicTheme/architecture.md` |

**三条轴的命名空间寄生在 Core 上**：`VeloxDev.TransitionSystem`、`VeloxDev.WorkflowSystem.AttachedBehaviors`、`VeloxDev.DynamicTheme`。采样器例外：在 `VeloxDev.Adapters.NativeSamplers`。`System.Windows.Point/Size/Color` 与 Core 用 `System.Drawing` 注册的同名不同类型，见 `memory/modules/TransitionSystem/adapters/wpf.md` §一。

**`VeloxDev.WorkflowSystem.AttachedBehaviors` 在 Core 里不存在**：七家适配器各声明一份。宿主 XAML 写 `clr-namespace:…;assembly=VeloxDev.WPF`（`Examples/Workflow/WPF Trimmed/Demo/Views/Workflow/TreeView.xaml` 的 `xmlns:behaviors`）；写 `assembly=VeloxDev.Core` 找不到行为类型（完整版 `Examples/Workflow/WPF/Demo/Views/Workflow/WorkflowView.xaml` 的 `xmlns:workflow` 指向 VM 契约）。同时引用两家的项目里有同名类型歧义（`ViewPool`、`WorkflowSurfaceBehavior`、`ViewSourcePipeline` 等），`Src/Test/Functional/AutoTest/Samplers/WpfEntries.cs` 顶部用显式类型别名处理这一情况。

**不解决什么：**

| 不在模块内 | 实际归谁 |
|---|---|
| 七个角色的职责、附着属性名、`PART_*` 约定、注册位置 | `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 |
| 缩放/平移/虚拟化/槽位锚点数学 | Core `WorkflowSurfaceMath`、`WorkflowSlotUpdateGate`、`SlotLayoutPipelineCore`、`SurfaceScrollerCore`、`SurfaceMetricsPush`、`SurfaceViewportRestoreCore` |
| 契约成员、`FindOrCreate` 的使用 | `memory/modules/TransitionSystem/extension.md` |
| 主题定义与切换时机 | DynamicTheme 模块（转换器激活由生成器做，见其 `extension.md`） |
| 生成器 / 分析器 | 本项目不引用分析器包（csproj 只引 `VeloxDev.Core`），自身没有 `[VeloxProperty]` |
| 模板包 | `Src/Templates/VeloxDev.WPF.Templates/` 是纯内容包（`IncludeBuildOutput=false`、`EnableDefaultCompileItems=false`、无 `ProjectReference`）；装模板不带来 `VeloxDev.WPF` 依赖 |
| 网格装饰器本体 | WPF 适配器没有 `WorkflowGridDecorator` 实现；demo 有 `Examples/Workflow/WPF/Demo/Views/Workflow/WorkflowGridDecorator.cs`，模板包有 `workflow-grid-decorator` 内容项。契约 `IWorkflowGridDecorator` 的 `RulerBand` 由 `SurfaceMetricsPush.PushGrid` 转给 `SetVirtualizeInset` |

---

## 二、`TransitionSystem/`：注册、工厂与线程

### 2.1 三条注册路径，只有一条需要宿主动手

| 要注册的东西 | 注册点 | 发生时机 |
|---|---|---|
| 全部采样器 | `Interpolator` 的静态构造（`TransitionSystem/Interpolator.cs`） | 第一次构造 `Transition<T>` 时：Core 字段 `protected TInterpolatorCore interpolator = new();`（`Src/Core/VeloxDev.Core/TransitionSystem/Effects/Transition.cs`） |
| 采样器所在的宿主/解释器/优先级 | `TransitionScheduler` 的基类类型实参（`TransitionSystem/TransitionScheduler.cs`） | 编译期写死 |
| DynamicTheme 的调度器工厂 | `Interpolator.CreateScheduler` | 宿主显式调 `ThemeManager.SetPlatformInterpolator(new Interpolator())`（`Examples/Theme/WPF/Demo/App.xaml.cs`、`Examples/Theme/WPF Trimmed/Demo/MainWindow.xaml.cs`） |

没有程序集级入口，也没有 `Initialize()`；静态构造只有 `Interpolator` 的一处。只用 `Transition<T>` 的宿主不做事；只走 DynamicTheme 的宿主漏掉 `SetPlatformInterpolator` 会静默瞬切。

`CreateScheduler` 写的是 `TransitionSchedulerCore<…>.FindOrCreate(target)`，不是 `new`。只有 `FindOrCreate` 会把调度器按 target 归档到 `MutualSchedulers`；之后 `Pause`/`Seek`/`Exit` 靠 `Transition.CollectSchedulers` 找回 run（契约见 TransitionSystem 记忆）。

### 2.2 线程判定与调度器

`UIThreadInspector.ThreadFor` 整块包在 `try` 里：target 是 `DispatcherObject` 就取它自己的 `Dispatcher`，不是 `DispatcherObject` 时取 `Application.Current?.Dispatcher ?? Dispatcher.FromThread(Thread.CurrentThread)`；落空或异常返回 `ThreadRef.None`。`ThreadRef.None` 让该目标没有 pacer，动画照跑。`IsCurrentThread` 检查 `thread.TryGet<Dispatcher>(out var d) && d.CheckAccess()`。`InternalPriority` 是 `DispatcherPriority.Send`；`PostCore` 先看 `dispatcher.HasShutdownStarted` 再 `InvokeAsync(action, priority)`。`TransitionEffect.Priority` 默认 `DispatcherPriority.Render`；`TransitionInterpreter` 的 `DispatcherFramePacer` 继承 Core `DispatchedFramePacer`，到点后以 `Render` 优先级 `InvokeAsync`。

其余是壳：`State : StateCore`、`TransitionScheduler : TransitionSchedulerCore<…>`、`Transition : TransitionCore`、`Transition<T> : TransitionCore<…>`。`TransitionEffects` 是 `static class`，三个可写静态预设（进程级）；`Transition.cs` 的 `Property(...)` 重载组在 Core 之外提供 Expression 选择器入口。

---

## 三、`WorkflowSystem/AttachedBehaviors/`：角色、挂载与驱动

### 3.1 八种挂法与宿主门槛

| 角色 | 怎么挂 | 宿主类型门槛 | 每元素状态 | 需要谁的 `DataContext` |
|---|---|---|---|---|
| 画布宿主 `WorkflowSurfaceBehavior` | `IsEnabled="True"` + `ZoomEnabled` + `*Name` + `LinkMenuKey` | `UserControl`（`OnIsEnabledChanged` 的 `d is not UserControl`） | 私有附着 DP `State`，装 `SurfaceState` | 宿主自己的 DC 是 `ITreeComponent` |
| 插槽布局 `WorkflowSlotLayoutBehavior` | `IsEnabled="True"` + `SlotNames` / `SlotEnumeratorNames` / `CoordinateHost*` | `UserControl` | 私有附着 DP `State`，装 `LayoutState` | 被挂的 `UserControl` 的 DC 是 node VM |
| 节点拖拽 `WorkflowNodeDragBehavior` | `IsEnabled="True"` + `CoordinateHostName/Type` | `UIElement`（`d is not UIElement`） | 私有附着 DP `State`，装 `DragState` | 自己或任一祖先（`ResolveNode`） |
| 插槽连接 `WorkflowSlotConnectionBehavior` | `IsEnabled="True"` | `Control` | 无 | 必须是自己；`sender is Control { DataContext: ISlotComponent }` |
| 视图池 `ViewPool` | 赋 `ItemsSource` + 可选 `TemplateSelector` | `Panel` | `ConditionalWeakTable<Panel, ViewSourcePipeline>`（`ViewPool._systems`） | 不读；写 DC（`ViewContainer.Activate`） |
| 画布变换 `WorkflowCanvasTransformBehavior` | 不用挂：模板把节点/连线 `RenderTransform` 绑到宿主的附着属性 | `UIElement` | 无 | 不读 |
| 小地图 `WorkflowMinimapOverlay` | 继承它 + 赋 `WorkflowTree` / `ScrollViewerName` | 继承（`public class : FrameworkElement`，模块内可继承元素类） | 实例字段 | 不读 |
| 模型事件桥 `WorkflowEvents` | 绑 `Node` / `Slot` / `Tree` 到 sink | `FrameworkElement` | `ConditionalWeakTable<FrameworkElement, Attachment>`（`WorkflowEvents.Attachments`） | 订阅跟随元素 DC 与 `DataContextChanged` |

`IsEnabled`（含 `ZoomEnabled`）默认 false（`PropertyMetadata(false, …)`）；`ViewPool` 与 `WorkflowCanvasTransformBehavior` 没有 `IsEnabled`；`WorkflowSlotConnectionBehavior` 直接退订/重订，不经过 `Attach`/`Detach`；其余行为的 `Attach` 首行调 `Detach`，`Detach` 末尾 `ClearValue(StateProperty)`；重复置 `True` 不叠加订阅。插槽连接挂在插槽外层容器上，DC 不一致时静默不生效（节点拖拽会沿祖先找，两者不可互推）。

### 3.2 `Refresh` 重驱动路径

`WorkflowSurfaceBehavior.Refresh(UserControl)`：`!GetIsEnabled(host)` 直接返回；取/建 `SurfaceState`、`Host ??= host` → `ResolveNamedControls` → `EnsureRulerOverlayHosted` → `WireLinkMenu` → `CaptureViewportRestore` → `ApplyLayout(host, state, pushSurfaceMetrics: false)` → `UpdateVisibleRegion` → `QueueViewportRestore`。

`ResolveNamedControls` 把五个部件名与已解析状态比对；`state.PartsResolved` 且五个名字都没变时跳过 `FindName`；配置了名字却解析不到（模板未就绪）时保持 false，下一次 `Refresh` 再解析。`Parts` 是 Core `SurfacePartRegistry`，`SurfacePartBinding` 只在部件实例变化时退旧订新。

自动触发：`Attach` 里 `ResolveNamedControls` 后调 `Refresh`；`OnLoaded` 强制 `PartsResolved=false` 再 `Refresh`；`OnDataContextChanged` 同样强制后 `Refresh`；`OnScrollChanged` 仅在滚动偏移/视口/范围样本变化时 `Refresh`。`OnUnloaded` 置 `IsPanning=false` 并 `UnsubscribeMenu`（树订阅随 `Detach` / `UnwireLinkMenu` 释放）。demo 的 `Examples/Workflow/WPF/Demo/Views/Workflow/WorkflowView.xaml.cs` 多处调用 `Refresh(this)`，Agent 工具调用与 `VisualRefreshRequested` 经 `CoalescedRefresh` 合并。滚动由 `ScrollChanged`、树变更由 `DataContextChanged`/`Loaded` 驱动；模型几何变化后仍需调 `Refresh` 做重解析/重排。

### 3.3 连线交互全在表面

- **`LinkMenuKey` 是资源键**（`LinkMenuKeyProperty` 上方注释解释不能用 `{StaticResource}`：属性在根元素上，静态资源会在定义它的字典解析前求值）。`WireLinkMenu` 在每次 `Refresh` 重查资源，开合置/放 `state.Input.IsSuspended`；菜单 `DataContext` 是被点连线（`ShowLinkMenu`）；坐标从画布局部经 `WorkflowSurfaceMath.ToScroll` 与 `Canvas.PointToScreen` 换到设备坐标，再按 DPI 折算（`#if NETFRAMEWORK` 用呈现源设备变换，其余 `VisualTreeHelper.GetDpi`）。
- **指针事件统一经 `WpfInputMapper` / `RoutePointer` 转成标准输入**（`OnPreviewMouseMove`、`OnLinkPointerEntered/Exited/Pressed/Released/Wheel`、`OnPointerPressed`）；命中判 `HitTestVisibleLinks` 或 `ResolveTarget`（节点/插槽 DataContext，再回退连线命中）。`VirtualLink.IsVisible` 时移动事件不转发给连线悬停，但候选接收口仍走 `StandardSetPreviewReceiver`。
- **键盘焦点**：`FocusHoveredLink` 优先交给画出悬停连线的控件，不可聚焦时退回宿主（模板与 Trimmed 连线视图默认不可聚焦）；宿主 `Focusable=true` 由 `Attach` 设置。`OnLinkKeyDown` 用路由维护的 `input.PointerTarget` 转发任意键（`WpfInputMapper.KeyDown`），只吞 `Key.Delete`；走冒泡，聚焦输入框先处理 Delete。
- **视口恢复**：`CaptureViewportRestore` 只在新树时捕获，`QueueViewportRestore` 通过 `SurfaceViewportRestoreCore` 排队；`WpfViewportRestoreHost.DeferRestore` 在 `DispatcherPriority.Loaded` 执行；无待恢复时不建宿主。

### 3.4 画布变换的值写在宿主上

`ApplyLayout` 把新的 `TranslateTransform` 写到宿主 `UserControl` 的附着属性（`WorkflowCanvasTransformBehavior.Apply(host, transform)`）；第一次新建变换并写宿主，之后复用同一枚变换改 `X`/`Y`（避免换 DP 值让每个视图重绑），宿主值被清掉时补写。节点与连线视图通过 `RelativeSource AncestorType` 把 `RenderTransform` 绑到该属性（`Examples/Workflow/WPF Trimmed/Demo/Views/Workflow/TreeView.xaml`，完整版同文件多处 `WorkflowCanvasTransformBehavior.Transform`）。`WorkflowCanvasTransformBehavior` 自身只有一个 DP 和空回调；改「画布怎么变换」改写值处。

### 3.5 小地图：基类 + Core 管线

`WorkflowMinimapOverlay` 是 `public class : FrameworkElement` 基类（实现 `IWorkflowMinimapOverlay`）；模板 `workflow-minimap-overlay` 是它空的子类。它持有 Core `MinimapPipeline`（渲染器 `MinimapRenderer`、视口 `MinimapViewportHost`、输入 `MinimapInputHost`），并把 `pipeline.Tree` 随 `WorkflowTree` / `Loaded` 设置；`MinimapPipelineCore` 负责树订阅、节点/连线/槽位变化、映射、放置与拖拽换算。

三个要点：

- `ScrollViewerName` 是无回调普通 DP；`OnLoaded` 沿可视树上溯到最近 `UserControl` 再 `FindName`（`ResolveScrollViewer`）；`OnUnloaded` 清 `scrollViewer`、置 `pipeline.Tree = null`、释放指针状态。晚设或换模板后不在 `Loaded` 重解析就没有 `ScrollViewer`，导航被 `ApplyScrollOffsets` 的 `scrollViewer?.` 挡住。
- 绘制在 `OnRender` → `pipeline.Render(dc)` → 虚方法 `DrawMinimap(dc, context)`；节点用 `DrawingGroup` 缓存（`GetNodeLayer` 连续两帧同几何后建层并尽量 `Freeze`），视口块按偏移变化；`HitTestCore` 把命中限制在 `pipeline.MinimapRect`；鼠标按/移/放/失捕获喂 `MinimapInputHost`。
- `RulerBand` 硬编码返回 `0`，`RulerThickness` 从不被读；这条与不画连线的坑见 §五。

---

## 四、`GlobalUsings.cs` 与 `VeloxDev.WPF.csproj`

**`GlobalUsings.cs` 三行，七个适配器逐字相同**：`global using VeloxDev.TransitionSystem` / `VeloxDev.TransitionSystem.Abstractions` / `VeloxDev.Threading`。

- 因此 TransitionSystem 文件不写 `using VeloxDev.TransitionSystem;` 仍能用 `InterpolatorCore`、`ISampler`。
- 不含 `VeloxDev.WorkflowSystem`；`AttachedBehaviors/`、`ViewHosting/` 下需要 WorkflowSystem 的文件各自写 `using VeloxDev.WorkflowSystem;`。
- `global using` 是编译期的，不随包或 `ProjectReference` 传给消费者；宿主要用 `Transition<T>` 仍需自己写 `using VeloxDev.TransitionSystem;`。

**csproj 里影响代码本身的条件**（`VeloxDev.WPF.csproj`）：

| 事实 | 锚点 | 后果 |
|---|---|---|
| `<TargetFrameworks>netframework4.6.1;net5.0-windows;netcoreapp3.0;net10.0-windows</TargetFrameworks>` | `TargetFrameworks` | 与 WinForms 同四元组；`netcoreapp3.0` 不带 `-windows`，配合 `UseWPF` 与 `SuppressTfmSupportBuildWarnings` |
| 四元组没有 `netstandard2.0` | — | `TransitionSystem/Transition.cs` 的 `#if !NETSTANDARD2_0`（`System.Numerics` 组重载）在本项目恒为真；Avalonia 的 `netstandard2.0` 让那条守卫有实际作用 |
| Debug `ProjectReference` / 非 Debug `PackageReference VeloxDev.Core` | `ProjectReference`/`PackageReference` | 双轨互斥；Release 用 csproj 里的 `Version` |
| `EnableTrimAnalyzer` / `EnableAotAnalyzer`（net10 兼容） | 对应属性 | 仅 net10.0-windows 打开 |
| `GeneratePackageOnBuild` + `GenerateDocumentationFile` | 对应属性 | 项目生成 XML 文档；`Nullable enable`、`LangVersion 15.0`、`ImplicitUsings enable` |
| `NoWarn` 写成一条 `1573;1591` | `NoWarn` 及上方注释 | 拆成两条同名属性时 MSBuild 后写覆盖前写，只剩后者生效 |
| 没有分析器包 | — | 自身不写 `[VeloxProperty]` |

**demo 耦合**：`Examples/Workflow/WPF/Demo/Demo.csproj` 与 `Examples/Workflow/WPF Trimmed/Demo/Demo.csproj` 都是 `net10.0-windows` 并引用 `VeloxDev.WPF.csproj`。

---

## 五、陷阱（带依据）

1. **小地图不画连线，但连线订阅是活的。** 类文档写 "nodes, links, and the visible viewport"，`DrawMinimap` 只画节点矩形与视口框；`LinkBrush` 与 `LinkStrokeThickness` 只有 DP 注册与访问器、模块内无读取（`WorkflowMinimapOverlay.cs`）。`MinimapPipelineCore` 仍维护 `subscribedLinks`（`SubscribedLinkCount`、`SubscribeLink`、`OnLinksChanged`、`UnsubscribeLinkSlots`、节点/槽位/连线 `PropertyChanged`）；订阅链完整；要让连线出现在小地图里要补 `DrawMinimap`/`GetNodeLayer` 的对应绘制。
2. **`NoWarn` 是一条 `1573;1591`，`1573` 生效。** 拆成两条同名属性时只有后写的那条生效（同表 §四）。
3. **`ThemeValueConverters.cs` 的类名与 WPF 自带类型撞名**：`BrushConverter`、`ColorConverter`、`ThicknessConverter`、`CornerRadiusConverter` 在 `System.Windows.Media`/`System.Windows` 也有。文件里凡用 WPF 自带转换器都全限定：三处 `new System.Windows.Media.BrushConverter()`（`ColorConverter`、`BrushConverter`、`ObjectConverter`）。在这个命名空间新写转换器用短名会解析到本项目自己的类型。
4. **`ObjectConverter` 两处碰 `Application.Current`，只有 `ThemeResourceLookup.TryFindResource` 有 `is null` 守卫**。`ObjectConverter` 的 `try` 在 `catch (NotSupportedException)` 分支里直接 `Application.Current.TryFindResource(strValue)`；无 `Application` 的进程（控制台探针、单测）进入这个分支会抛 `NullReferenceException`，该异常在 catch 内抛出，后面的 `catch { return null; }` 接不住。其它转换器的失败路径返回 `null`。转换器的异常不逃逸姿态见 DynamicTheme 记忆。
5. **插槽布局的触发属性名由 Core 拼出**。`SlotLayoutPipelineCore.WatchedPropertyNames`（`BuildWatchedPropertyNames`）先放 `Anchor`、`Size`，再把 `SlotNames` / `SlotEnumeratorNames` 每个名字（含去掉 `PART_` 前缀的形式）塞入，兜底硬编码 `InputSlot` / `OutputSlot` / `OutputSlots`；`WorkflowSlotLayoutBehavior.OnNodePropertyChanged` 用 `pipeline.WatchedPropertyNames.Contains(e.PropertyName)` 过滤。节点 VM 用别的属性名发通知时，改那个属性的动画不会触发锚点重算；改锚点或尺寸才会。`OnConfigurationChanged` 重建流水线（`RebuildPipeline`）。
6. **小地图的 `ScrollViewer` 只在 `Loaded` 解析，且 `ScrollViewerName` 无回调**。晚设或换模板重建后没有 `_scrollViewer`，`ApplyScrollOffsets` 的 `scrollViewer?.` 挡住导航，小地图变成只看不动的图。demo 在 XAML 内联设名，`Examples/Workflow/WPF Trimmed/Demo/Views/Workflow/TreeView.xaml`。
7. **`ViewFactory` 的模板缓存按 `Type` 键，跟随 system 生命周期**。`FindTemplate` 先查 `_templates`，再问 `DataTemplateSelector`，再走面板父链与 `Application.Resources`（`TryFindInResources` 只认 `DataTemplate.DataType == contextType`）；命中后写入 `_templates[contextType]`。`DataTemplateSelector` 对同一类型的第二次不会被再次询问；按状态换模板的 selector 在池化复用下只生效一次。换 selector 走 `ViewPool.Rebuild`，新 `ViewSourcePipeline` / 新 `ViewFactory`，缓存清空。
8. **换 `ItemsSource` 是全部拆掉重建**：`ViewPool.Rebuild` 先 `Cleanup`（`system.Dispose` + `_systems.Remove` + 摘 `panel.Unloaded`），有源再建新 `ViewSourcePipeline` 并挂 `panel.Unloaded`；`panel.Unloaded` 触发 `Cleanup`。`ViewScheduler.BatchPriority = DispatcherPriority.Background`，`Schedule` 用 `_dispatcher.BeginInvoke(batch, priority)`；批大小/预算由 Core `AdaptiveViewPoolPolicy`（初始 64 个 / 8 ms，目标预算按待建规模 8/12/16 ms）。

---

## 六、入口：我要改 X 先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 画布平移 / 缩放 / Ctrl+滚轮 / 空白判定 / 平移到边扩张 / 视口恢复 | `WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs`（数学在 Core `WorkflowSurfaceMath` / `SurfaceScrollerCore`） |
| 连线右键菜单 / 悬停焦点 / Delete / 视口恢复 | 同上（`WireLinkMenu`、`ShowLinkMenu`、`FocusHoveredLink`、`CaptureViewportRestore`、`QueueViewportRestore`） |
| 节点拖拽落点与坐标宿主 | `WorkflowSystem/AttachedBehaviors/WorkflowNodeDragBehavior.cs` |
| 插槽锚点写回、刷新时机 | `WorkflowSystem/AttachedBehaviors/WorkflowSlotLayoutBehavior.cs` + Core `SlotLayoutPipelineCore` |
| 插槽两阶段连接命令 | `WorkflowSystem/AttachedBehaviors/WorkflowSlotConnectionBehavior.cs` |
| 视图池、`DataTemplate` 查找、分批 | `WorkflowSystem/AttachedBehaviors/ViewPool.cs` + `WorkflowSystem/ViewHosting/`（`ViewSourcePipeline`、`ViewFactory`、`ViewContainer`、`ViewScheduler`、`ViewArranger`） |
| 小地图外观与导航 | `WorkflowSystem/AttachedBehaviors/WorkflowMinimapOverlay.cs` + Core `MinimapPipelineCore` |
| 把模型事件接给宿主 sink | `WorkflowSystem/AttachedBehaviors/WorkflowEvents.cs`（转发在 Core `WorkflowEventRelay`） |
| 画布变换的值（写值处） | `WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs` 的 `ApplyLayout`，不是 `WorkflowCanvasTransformBehavior.cs` |
| 线程、优先级、pacer、调度器 | `TransitionSystem/` 那组类型；差异与坑见 `memory/modules/TransitionSystem/adapters/wpf.md` |
| 让某个 WPF 类型可动画 | `TransitionSystem/Samplers/` + `TransitionSystem/Interpolator.cs` 静态构造 |
| 主题字符串 → 值 | `DynamicTheme/ThemeValueConverters.cs` |
| 包结构、TFM、双轨引用 | `VeloxDev.WPF.csproj` |
| 宿主最小样本 | `Examples/Workflow/WPF Trimmed/Demo/Views/Workflow/TreeView.xaml`（八种挂法一次看全）；完整版 `Examples/Workflow/WPF/Demo/Views/Workflow/WorkflowView.xaml` |

---

## 七、这份文件没写的东西

- 七角色成员、`PART_*` 命名约定、角色职责表：`memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 与 `skills/veloxdev-create-workflow/references/practices/view-layer.md`。
- 平台硬限制、刻意背离、逐条坑（`UserControl` 边界、名字作用域、三连 `UpdateLayout()`、`MouseUp` 的 `handledEventsToo`、缩放提交顺序等）：`memory/modules/WorkflowSystem/adapters/wpf.md`。
- TransitionSystem 侧采样器逐项分析、pacer 与 `HasShutdownStarted`、`Property` 重载表：`memory/modules/TransitionSystem/adapters/wpf.md`。
- 主题切换流向、两级缓存、`Current` 所有权：`memory/modules/DynamicTheme/architecture.md`。
- 人面向的 WPF 工作流视图搭法：`skills/veloxdev-create-workflow/references/practices/gui/wpf.md`。

---

## 八、Demo 工作台外壳（示例侧，不是适配器）

`Examples/Workflow/WPF/Demo/` 的宿主外壳参考 Scribalix 工作台（自定义标题条、活动栏 + 左右面板 + 状态栏），不属于 `Src/Adapters/`。

- **样式源**：`Demo/Themes/Tokens.xaml`（色板 / 字体 / 圆角）、`Demo/Themes/Styles.xaml`（具名控件样式 + 隐式控件样式）、`Demo/Themes/CardTheme.xaml`（节点卡）；`App.xaml` 合并三者。WPF 没有 Avalonia 的 class selector，卡片用 `Style="{StaticResource ...}"` 取具名样式。
- **自定义窗口**：`MainWindow` 用 `WindowStyle="None"` + `WindowChrome CaptionHeight=0`；标题条在 `WorkflowView.xaml` 的 `TitleBarHost`，拖动/双击最大化在 `WorkflowView.xaml.cs` 的 `OnTitleBarMouseLeftButtonDown`，按钮与菜单按祖先排除。
- **图标字体**：`Tokens.xaml` 的 `IconFontFamily` 是 `Segoe MDL2 Assets`（`Segoe Fluent Icons` 在这家画出来是方块）。隐式 `TextBlock` 样式只设 `Foreground`，不设 `FontFamily`/`FontSize`，避免盖掉 `ContentPresenter` 从按钮继承的图标字体；字号字体由 `Window` 继承，按需在各具名样式里写。
- **Aero2 深色化**：`Tokens.xaml` 覆盖 `SystemColors.*` 键（`Menu*` / `Window*` / `Control*` / `Highlight*`）；`ListBox` 仍需显式设 `Background="{DynamicResource PanelBackgroundBrush}"`。
- **滚动条和页签自带模板**：`Styles.xaml` 有 `ScrollBar` 模板（12px 槽 + `WorkbenchThumbStyle` 圆角 Thumb），以及 `TabControl` / `TabItem` 模板（`TabPanel + ContentPresenter`）。
- **四区外壳**：活动栏切换 Explorer / Run / MCP 页，主区切流程图 / 输出，右侧属性 / AI 助手检查器，底部状态栏；`WorkflowView.xaml.cs` 的 `ShowSidebarPage` / `ShowInspectorPage` / `SelectMainTab` 控制可见性。
- **运行管理器与输出**：与 Avalonia 共用 `TreeViewModel.Runs`（`WorkflowRunCatalog`）。手动编译/运行经 `WorkflowDemoSession.ConfigureSession`；Agent 运行经 `ConfigureAgentSession`（`AgentHelper.SessionConfigurator`）；`WorkflowRunCatalog.AttachSession` 包住会话 Observer 与 LogWriter；选中行镜像进 `TreeViewModel.ExecutionLog`。`RunTaskList` 的 `ItemsSource="{Binding Runs.Tasks}"` 且 `SelectedItem="{Binding Runs.Selected, Mode=TwoWay}"`。
- **列表选择用事件 + 守卫**：`ElementListView` 的三个 `ListBox` 都由 `OnSelectionChanged` 写 `TreeViewModel.SelectedElement`，`SyncSelection` 只读回；`_syncingSelection` 防互相清空成回路。
- **换树先释放旧会话**：`WorkflowView._session` 在 `LoadNetworkDemo` / `SelectWorkflow` 里 `Dispose()` 后再建；`WorkflowDemoSession` 用一个 `TextWriterLogWriter` 开 `pycache/workflow.log`（`FileShare.Read`），第二个写者开同一文件会失败；载入文件用 `WorkflowDemoSession.FromTree(result)`。
- **列表项不订阅每个节点的 `PropertyChanged`**：WPF `CollectionView` 会因 item 的 `PropertyChanged` 反复重整。刷新走 `TreeViewModel.RefreshElementDetails(node)`（`ControllerViewModel` 与 `WorkflowRunCatalog` 的调用点）。
