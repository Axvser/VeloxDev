# VeloxDev.Avalonia — 架构

> 代码：`Src/Adapters/VeloxDev.Avalonia/`，按 Core 模块分：`TransitionSystem/`（根 + `Samplers/`）、`DynamicTheme/ThemeValueConverters.cs`、`WorkflowSystem/`（`AttachedBehaviors/` + `Input/AvaloniaInputMapper.cs` + `ViewHosting/`）、`GlobalUsings.cs`。
> 三条 GUI 轴的平台差异在 `memory/modules/{TransitionSystem,WorkflowSystem,Templates}/adapters/avalonia.md`；七角色契约与附着属性注册位置在 `memory/modules/WorkflowSystem/extension.md`；「怎么用」在 `skills/`。

---

## 一、一个程序集，三条互不相干的轴

| 目录 | 面向的 Core 模块 | 消费方怎么接入 | 平台差异细节 |
|---|---|---|---|
| `TransitionSystem/` 根 + `Samplers/` | TransitionSystem | `Transition<T>.Create()`（编译期闭泛型，零引导） | `TransitionSystem/adapters/avalonia.md` |
| `DynamicTheme/ThemeValueConverters.cs` | DynamicTheme | `[ThemeConfig<XxxConverter, …>]` + 一次性 `ThemeManager.SetPlatformInterpolator(new Interpolator())` | §三.2 |
| `WorkflowSystem/AttachedBehaviors/` + `ViewHosting/` | WorkflowSystem | XAML 附着属性 + `PART_*` 名字解析 + `ViewPool` / `ViewSourcePipeline` | `WorkflowSystem/adapters/avalonia.md` |

三条轴没有互相引用对方的类型（`TransitionSystem/` 不 `using VeloxDev.WorkflowSystem`，`AttachedBehaviors/` 不引用 `TransitionSystem` 类型）；`ThemeValueConverters.cs` 没有 `using VeloxDev.*`（命名空间 `VeloxDev.DynamicTheme` 与 `IThemeValueConverter` 相同）。

**不解决什么：**

- **网格装饰器适配器不自带**：由消费方实现（demo：`Examples/Workflow/Avalonia/Demo/Views/Workflow/WorkflowGridDecorator.cs` 的 `WorkflowGridDecorator : Panel, IWorkflowGridDecorator`；trimmed demo 同形）；模板条目在 `Src/Templates/VeloxDev.Avalonia.Templates/working/content/workflow-grid-decorator/TemplateClass.cs`。本家自带小地图 `WorkflowMinimapOverlay`（可继承，改配色/行为由 demo 的 `MinimapOverlay.cs` 做）。
- **生成器侧**（`[ThemeConfig]`/`[VeloxProperty]` 生成什么）与平台无关，见 `memory/modules/VeloxDev.Core.Generator/architecture.md`。

---

## 二、注册与工厂：`Interpolator` 是 Core 泛型点名本家的地方

- **注册表在 Core**：`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/Interpolator.cs` 的静态 `Interpolators`；基类静态 ctor 先注册 `System.Drawing` / `System.Numerics` 类型。
- **本家补 Avalonia 类型**（`TransitionSystem/Interpolator.cs` 静态 ctor）：`IBrush` / `ITransform`（接口注册）、`Thickness`、`Point`、`CornerRadius`、`Size`、`PixelPoint`、`PixelSize`、`PixelRect`、`RelativePoint`、`RelativeRect`、`Color`、`BoxShadows`、`GridLength`，各配一个 `Samplers/*Sampler.cs`。
- **静态 ctor 的触发**：`Src/Core/VeloxDev.Core/TransitionSystem/Effects/Transition.cs` 的 `TransitionCore<…>` 有字段 `protected TInterpolatorCore interpolator = new();`，约束 `where TInterpolatorCore : InterpolatorCore, new()`。第一次构造 `Transition<T>` 即触发本家全部注册；纯主题路径不构造 `Transition<T>`，须在启动处显式调 `SetPlatformInterpolator(new Interpolator())`（§三.2）。
- 同一组泛型约束闭合了本家的薄壳：`Transition<T>` 闭合 `T, State, TransitionEffect, Interpolator, UIThreadInspector, TransitionInterpreter, DispatcherPriority`（`Transition.cs`）；`State` 只是 `StateCore` 的空壳，`Transition` 是非泛型库入口空壳，`TransitionEffects.Empty/Theme/Hover` 是三档预设。`TransitionCore<…>` 要求这些类型都有公开无参构造。
- **工厂**：`Interpolator.CreateScheduler`（`Interpolator.cs`）只在 `effect is ITransitionEffect<DispatcherPriority>` 时返回 `TransitionSchedulerCore<UIThreadInspector, TransitionInterpreter, DispatcherPriority>.FindOrCreate(target)`，其余情况返回 `null`。调用方是 `Src/Core/VeloxDev.Core/DynamicTheme/ThemeManager.cs` 的 `_interpolator.CreateScheduler(group.Target, effect)`；普通动画路径走 `TransitionSchedulerCore<…>.FindOrCreate` 的按目标缓存，不走这里。主题切换任一目标拿不到 scheduler 时整批退化为瞬时（`ThemeManager.cs` 的 `_interpolator is null` / `scheduler is null` 分支）。
- `TransitionScheduler<TTarget>`（`TransitionScheduler.cs`）是公开的泛型壳，仓内无调用者（WinUI 有同名同形的壳）。

---

## 三、三条轴怎么被宿主接上

1. **Transition：零引导，家在编译期选定。** 消费方写本家的 `Transition<T>`（`Transition.cs` 的基类列表），用法如 `private static readonly Transition<Rectangle> X = Transition<Rectangle>.Create()…`（`Examples/Transition/Avalonia/Demo/Views/MainWindow.axaml.cs`）；用哪家 = 引用哪个适配器程序集。控制面（`Exit`/暂停等）在 Core 的 `TransitionCore`。
2. **Theme：必须一次性引导，未引导时静默瞬切。** 启动处调 `ThemeManager.SetPlatformInterpolator(new Interpolator())`（demo：`Examples/Theme/Avalonia/Demo/App.axaml.cs` 的 `ThemeManager.SetPlatformInterpolator`）。它同时完成本家采样器注册并交给 Core 一个 `CreateScheduler` 实现（`ThemeManager.cs` 的 `SetPlatformInterpolator` remarks：which inspector, interpreter and dispatcher priority to animate with is the one thing Core cannot name）。没有它主题仍切换，只是无动画瞬切。属性侧是 `[ThemeConfig<ObjectConverter, Dark, Light>(nameof(Background), ["#1e1e1e"], ["#ffffff"])]`（`Examples/Theme/Avalonia/Demo/ThemeTile.cs`）。
3. **Workflow：XAML 附着属性 + 名字解析，无代码引导。** 根容器设 `IsEnabled`/`ZoomEnabled`/`ScrollViewerName`/`CanvasName`/`GridDecoratorName`/`PointerPressSourceName`/`MinimapOverlayName`/`LinkMenuKey`（`Examples/Workflow/Avalonia Trimmed/Demo/Demo/Views/Workflow/TreeView.axaml`），节点/插槽视图设自己的开关（`NodeView.axaml`、`SlotView.axaml`）；画布变换靠绑定根控件上的 `WorkflowCanvasTransformBehavior.Transform`（`WorkflowView.axaml` 的 `RenderTransform` 绑定）。宿主在数据/尺寸变化后调公开 `WorkflowSurfaceBehavior.Refresh(host)`（demo 多处调用，如 `WorkflowView.axaml.cs`）。
   - 命名空间是嵌套的：本家工作流文件在 `VeloxDev.WorkflowSystem.AttachedBehaviors`，Core 类型在父命名空间 `VeloxDev.WorkflowSystem` 及其子命名空间 `StandardEx`（`WorkflowSurfaceBehavior.cs` 的 `using VeloxDev.WorkflowSystem.StandardEx;` 给 `GetHelper()`）。
   - 宿主 XAML 写 `xmlns:behaviors="using:VeloxDev.WorkflowSystem.AttachedBehaviors"`。

---

## 四、`WorkflowSystem/AttachedBehaviors/` 的挂载模型

| 类型 | 宿主/挂点 | 公开面与要点 |
|---|---|---|
| `WorkflowSurfaceBehavior` | `UserControl` 根 | `IsEnabled` / `ZoomEnabled` / `ScrollViewerName` / `CanvasName` / `GridDecoratorName` / `PointerPressSourceName` / `MinimapOverlayName` / `LinkMenuKey`；`Refresh(UserControl)`；internal 的 `RefreshSlotLayouts`（缩放后强测节点视图）与 `GetPressHandle`。部件解析结果存 `SurfaceState.Parts`（Core `SurfacePartRegistry`），订阅经 `BindParts` 的 `SurfacePartBinding<T>` 挂在部件上，`ReleaseParts` 统一退订。 |
| `WorkflowSlotLayoutBehavior` | `UserControl` 节点视图 | `IsEnabled` / `SlotNames` / `SlotEnumeratorNames`（逗号分隔，可为多个）/ `CoordinateHostName` / `CoordinateHostType`（默认 `Canvas`）；`Refresh(UserControl)`；测量交给 Core `SlotLayoutPipelineCore`，Avalonia 侧报告 `SlotCoordinateSpace.ScrollSpace` 并扣 `CanvasLayout.ActualOffset`。 |
| `WorkflowNodeDragBehavior` | `InputElement` 拖拽手柄 | `IsEnabled` / `CoordinateHostName` / `CoordinateHostType`；只认左键（`OnPointerPressed`）；坐标宿主经 `ResolveCoordinateHost` 按名或类型取，缺省 `Canvas`；拖动经 `INodeDeltaMove`（`node.GetHelper()`）写回。 |
| `WorkflowSlotConnectionBehavior` | `Control` 插槽视图 | `IsEnabled`；`OnPointerPressed` / `OnPointerReleased` 两阶段；按下先看表面隧道相留下的 `WorkflowSurfaceBehavior.GetPressHandle(control)?.PreventDefault`，置位则跳过这一次连接。 |
| `ViewPool` | `Panel` 节点容器 | 两个附着属性 `ItemsSource`（`INotifyCollectionChanged`）与 `TemplateSelector`（`IDataTemplate`）；任一属性变化 `Cleanup` 旧 `ViewSourcePipeline` 后按新值重建；`DetachedFromVisualTree` 时清理。 |
| `WorkflowCanvasTransformBehavior` | `Control` 画布 | `TransformProperty`（`ITransform?`）+ 内部 `Apply`；`OnTransformChanged` 有意留空，属性只作通知载体，节点/连线视图各自绑到它。 |
| `WorkflowMinimapOverlay` | 模板内具名控件 | `Control, IWorkflowMinimapOverlay, ICustomHitTest`；样式属性（偏移、视口、可用角 `AvailableRight/Top/Bottom`、样式画刷）；渲染/拖拽算术在 Core `MinimapPipelineCore`，`ViewHosting/MinimapPipeline.cs` 闭合；表面把偏移推给它（`UpdateMinimapOverlay`）。 |
| `WorkflowEvents` | 模型事件桥 | `AvaloniaObject`；`Node` / `Slot` / `Tree` 三个附着属性（`I*EventSink`）；订阅跟随 `DataContext`（池化视图换上下文会重接），转发由 Core `WorkflowEventRelay` 做，`DetachedFromVisualTree` 自解。 |

**成对不变量**：`IsEnabled=false` 与重挂都走 `Detach` → `ReleaseParts` 解绑全部部件订阅并释放 `BindParts` 里的 `SurfacePartBinding`；新增部件/订阅要进 `BindParts` 的配对，或进 `ResolveNamedControls` 的缓存集合，漏掉会在重挂后留下旧订阅或让名字变化不刷新。

---

## 五、程序集级约束：一个进程只能装一家

七家适配器把同名类型放在相同的 Core 命名空间（`VeloxDev.TransitionSystem.*`、`VeloxDev.WorkflowSystem.AttachedBehaviors.*`、`VeloxDev.Adapters.NativeSamplers.*`），同时引用两家时直接写类型名会 CS0433。

- 本家采样器中与别家撞名的（Brush / Color / CornerRadius / GridLength / Point / Size / Thickness / Transform）在测试里走 `Src/Test/Functional/AutoTest/Samplers/AvaloniaEntries.cs` 的 `CrossAdapter("XxxSampler")`（按程序集反射），本家独有的（BoxShadows / PixelPoint / PixelRect / PixelSize / RelativePoint / RelativeRect）直接写类型名。

---

## 六、采样器机制与缺口

- **Core 只覆盖非 toolkit 的取值类型**：`System.Drawing` 的 `Point`/`PointF`/`Size`/`SizeF`/`Color`/`Rectangle`/`RectangleF` 与 `System.Numerics` 的 `Vector2`/`Vector3`/`Vector4`/`Quaternion`（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/Interpolator.cs` 的 `RegisterInterpolator`）。工具包自己的同名类型是别的类型，各家分别注册。
- 本家多出来的注册项对应 Avalonia 的值类型：`PixelPoint`/`PixelSize`/`PixelRect`（窗口/屏幕坐标）、`RelativePoint`/`RelativeRect`（相对单位）、`BoxShadows`（阴影集合）、`GridLength`、`Thickness`、`CornerRadius`；接口注册 `IBrush`/`ITransform` 覆盖面比基类注册大。
- **已知缺口**：本家有 `Avalonia.Rect` 与 `Avalonia.Vector`（`WorkflowSlotLayoutBehavior.cs` 读 `control.Bounds`），但 `Interpolator.cs` 没有注册它们；对这俩属性做动画会走 Core 的 `Warn(WarnStage.Unsampled, …)` 跳过。该不该补见 `TransitionSystem/adapters/avalonia.md` §二.7。

---

## 七、`GlobalUsings.cs` 与 csproj

- `GlobalUsings.cs`：`VeloxDev.TransitionSystem`、`VeloxDev.TransitionSystem.Abstractions`、`VeloxDev.Threading`（七家同一形状）；不含 `VeloxDev.WorkflowSystem` 与 `VeloxDev.DynamicTheme`，工作流靠命名空间嵌套、主题文件各自写。
- TFM `netstandard2.0;net6.0;net10.0`（七家里只有本家声明 `netstandard2.0`）；`net10.0` 设 `IsAotCompatible`；`#if !NETSTANDARD2_0` 条件编译只在 `Transition.cs`（`System.Numerics` 重载组）。
- `AvaloniaVersion`（csproj 属性，`11.1.0`）供三条 `PackageReference` 共用；`AvaloniaUseCompiledBindingsByDefault=true`（XAML 绑定按编译期绑定解析）；csproj 的 `AvaloniaResource Include="Assets\**"` 在项目目录下没有对应的 Assets 目录，是空 glob。
- `Debug` 走 `ProjectReference`，非 Debug 走 `PackageReference VeloxDev.Core`（`VeloxDev.Avalonia.csproj`），与七家同形。
- 本家有裁剪 demo `Examples/Workflow/Avalonia Trimmed/`，而适配器自身没有 `IsTrimmable`/`DynamicDependency`/`RequiresUnreferencedCode` 标注（反射点只有 `#pragma warning disable IL2075`）；裁剪下该反射点的行为未实测。

---

## 八、陷阱（这个项目级）

1. **模板解析失败是静默的。** `ViewFactory.CreateView` 找不到模板返回 `null`；Core 池按 ViewModel 类型缓存该类型并跳过。模板按「面板 → 沿 `Parent` 链 → `Application.Current.DataTemplates`」三级找（`ViewFactory.FindTemplate`）；换模板要重建池（`ViewPool` 属性变化或 `Refresh`）。
2. **私有框架字段反射 + 一次自摘。** `WorkflowSurfaceBehavior.OnScrollViewerLayoutUpdated` 取 `ScrollContentPresenter.GestureRecognizers` 的私有 `_recognizers` 列表移走 `ScrollGestureRecognizer`（触屏平台会在拖拽中抢指针捕获），成功后立刻 `viewer.LayoutUpdated -= OnScrollViewerLayoutUpdated`；`GestureRecognizerCollection` 只公开 `Add`。取不到字段时静默跳过。
3. **`Refresh(UserControl)` 是整树重推入口**：`GetIsEnabled` 为 false 时直接返回；开启时重解析部件、重连 `LinkMenu`、捕获取景恢复、`ApplyLayout`、`UpdateVisibleRegion`、`SurfaceMetricsPush.PushViewport`（写 `TreeHelper.Viewport` 与 `Layout.ViewportOffset`），并 `QueueViewportRestore` 排到 `DispatcherPriority.Loaded`。宿主不另写 `Viewport`/`ScrollViewer.Offset`，也不另存视口。`Refresh` 会跳过「树、偏移、视口、extent、内容偏移都没变」的调用。
4. **`ViewPool` 两个属性任一变化都 `Cleanup` 旧 `ViewSourcePipeline` 并重建**；`ItemsSource` 是 `INotifyCollectionChanged`，`TemplateSelector` 是 `IDataTemplate`。
5. **构建绿不代表程序集可用。** 一次失败的 XAML 编译可能让 Avalonia 构建服务/驻留 MSBuild 节点载着旧 `Demo.dll`；之后增量构建不报错却不产出编译 XAML，启动即抛 `XamlLoadException: No precompiled XAML found for <App>`。解法与实测过程见 [pitfalls.md](pitfalls.md) §三。
6. **demo 的 WebView2 子进程残留与工作台外壳约定**见 [pitfalls.md](pitfalls.md) §四。

---

## 九、Demo 工作台外壳（示例侧，不是适配器）

本节记 `Examples/Workflow/Avalonia/Demo/` 的宿主外壳（`Examples/Workflow/Common/Lib/` 的 `TreeViewModel`/`WorkflowDemoSession`/`WorkflowRunCatalog` 被多家共享）。参考 Scribalix 工作台：深色、自定义标题栏、活动栏 + 左右面板 + 状态栏。

- **设计源**：`Demo/Theme/Tokens.axaml`（色板/字体/圆角）、`Demo/Theme/Styles.axaml`（控件与外壳）、`Demo/Views/Workflow/CardTheme.axaml`（只叠节点卡）；颜色走 `DynamicResource` token，图标 `IconFontFamily` = `Segoe Fluent Icons`，logo 用 `Demo/Assets/veloxdev-logo.png`。
- **版式**：`WorkflowView.axaml` 根 Grid `32,*,24`（标题条/工作台/状态栏）；`WorkbenchGrid` 列 `48,272,4,*,4,348`（活动栏/侧栏/分隔条/主区/分隔条/右侧检查器）；主区 `32,*`（编辑器标签/画布或输出）。
- **状态切换集中点**：`WorkflowView.axaml.cs` 的 `ShowSidebarPage`、`ShowInspectorPage`、`SelectMainTab`；侧栏/检查器显隐走 `SetSidebarVisible` / `SetInspectorVisible`（同时改列宽）。活动栏、右侧标签、菜单、命令中心都调这几个方法。
- **自定义窗口**：`MainWindow.axaml` 的 `WindowDecorations="BorderOnly"`；标题条拖动/双击在 `OnTitleBarPointerPressed`（排除祖先 `Button`/`MenuItem`），最小化/最大化/关闭在 `OnMinimizeWindow`/`OnMaximizeWindow`/`OnCloseWindow`。
- **标签字体**：`Styles.axaml` 显式把 `TabItem` 字号压到 12px 才和外壳一致（Fluent 默认偏大；对齐 Avalonia 12 的观感）。
- **工具栏与运行管理器**：`TreeViewModel.Runs`（`WorkflowRunCatalog`）统一收手动与 Agent 的编译/运行任务。手动配置由 `WorkflowDemoSession.ConfigureSessionWith` 安装；Agent 运行由 `AgentHelper.SessionConfigurator` 指向同一个 `ConfigureSession`（`WorkflowDemoSession.ConfigureAgentSession`）；`WorkflowRunCatalog.AttachSession` 包住会话的 `Observer` 与 `LogWriter`，轨迹不靠轮询；选中行镜像进 `TreeViewModel.ExecutionLog`。
- **属性页只留选中元素与编译结构**：`TreeViewModel.SelectedElement`（`[JsonIgnore]`，不进存档）、`WorkflowElementEntry.DetailText` 活读、`RefreshElementDetails` 由编译完成/节点驱动触发并广播 `ElementDetailsInvalidated`。运行状态/元素计数/缩放归状态栏，小地图开关归资源管理器，运行控制归运行管理器。
- **会话生命周期**：`WorkflowView._session` 在 `LoadNetworkDemo` / `SelectWorkflow` 里旧会话 `Dispose()` 后再建新的（`WorkflowDemoSession.Create()` / `FromTree(result)`）；`WorkflowDemoSession` 用 `TextWriterLogWriter.For` 开 `<scratch>/workflow.log`（`FileShare.Read`），同一路径第二个写者会失败。载入文件必须走 `WorkflowDemoSession.FromTree(result)`，漏走则新树没有会话配置。
- **对话面板**：`ConversationMarkdownStream.cs` 直接读写 `MarkdownView` 的转录增量（正文 `AppendStreamAsync`，推理/工具调用 `UpsertStepAsync` 步骤块，推理初始 `expanded: false`）；`TreeViewModel.ConversationMarkdownOptions` 的 `ChatFences` 只作用于 `ConversationMarkdown` 标量；`WorkflowView.OnConversationReady` 用 `MarkdownThemeViewModel` 固定侧栏深色（`MarkdownView` 默认跟随系统主题，浅色下会露白底）。`choice` 围栏两路：Agent 的 `RequestSelection` 由 `ShowSelectionDialogAsync` 在对话内联呈现并 `await WaitForChoiceAsync`；模型写的 choice 由 `WorkflowView.OnChoiceSubmitted` 作为下一轮用户消息发回（`selection-` 前缀的宿主选择题只由 `ShowSelectionDialogAsync` 消费）。
- **列表刷新**：`TreeViewModel.RefreshElementDetails` 是显式刷新入口；`WorkflowElementCatalog` 不订阅每个节点的 `PropertyChanged` 重建列表（WPF 的 `CollectionView` 会反复重整，实测让 WPF demo 启动窗口不显示）。
