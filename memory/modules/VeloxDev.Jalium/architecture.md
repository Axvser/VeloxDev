# VeloxDev.Jalium — 架构

> 仓库内没有 `.jalxaml` 源：模板、demo 的宿主窗口与 HUD 全部由 C# 构造；适配器仍保留平台标记能力。角色机制与平台差异的落点以
> [WorkflowSystem/adapters/jalium.md](../WorkflowSystem/adapters/jalium.md) §一 与 §〇 为准。
>
> 代码：`Src/Adapters/VeloxDev.Jalium/`（`WorkflowSystem/AttachedBehaviors/` 是附着行为；`WorkflowSystem/Input/JaliumInputMapper.cs`；视图池与小地图管线在 `WorkflowSystem/ViewHosting/`；`TransitionSystem/` 有平台类型与 `Samplers/`；顶层 `GlobalUsings.cs`）。
>
> **本模块没有 `adapters/` 子目录**（模块名即平台）。各轴平台差异分别落在
> `memory/modules/TransitionSystem/adapters/jalium.md`、`memory/modules/WorkflowSystem/adapters/jalium.md`、`memory/modules/Templates/adapters/jalium.md`。

---

## 一、一个项目、两条轴（不是三条）

这个项目叫「Jalium 适配器」，只实现了两个 Core 模块的平台侧契约，彼此在程序集内互不引用：

| 轴 | Core 契约 | 本项目落点 | 平台差异记在哪 |
|---|---|---|---|
| TransitionSystem | 宿主 / 解释器 / 调度器 / 帧 pacer / 采样器 | `TransitionSystem/`（平台类型 + 一组采样器） | `memory/modules/TransitionSystem/adapters/jalium.md` |
| WorkflowSystem | 七个视图角色 | `WorkflowSystem/AttachedBehaviors/`（附着行为 + 自盒化助手 + 小地图 + 池挂点）、`WorkflowSystem/Input/JaliumInputMapper.cs`、`WorkflowSystem/ViewHosting/` | `memory/modules/WorkflowSystem/adapters/jalium.md` |

**第三条轴（DynamicTheme）在这一家是空的，与其余六家不同**：

- 全模块没有 `ThemeValueConverters.cs`；`IThemeValueConverter` 在本项目零命中。
- Jalium 也没有主题 demo：`Examples/Theme/` 下只有 `Avalonia` / `Avalonia Trimmed` / `WPF` / `WPF Trimmed`。
- `Interpolator.CreateScheduler` 在本仓库无人调用：调用者只有 Core `Src/Core/VeloxDev.Core/DynamicTheme/ThemeManager.cs`，而 `ThemeManager.SetPlatformInterpolator` 只在 Avalonia / WPF 接线。它是 DynamicTheme 的工厂接缝，与过渡轴的优先级无关。

**两条轴的命名空间都寄生在 Core 上**：`VeloxDev.TransitionSystem`（`TransitionSystem/*`）、`VeloxDev.WorkflowSystem.AttachedBehaviors`（附着行为与输入映射器）与 `VeloxDev.WorkflowSystem.ViewHosting`（池层与小地图管线层）。例外是采样器，它们在 `VeloxDev.Adapters.NativeSamplers` —— 与另外六家同名同命名空间，同时引用两家适配器的工程必然 CS0433。

**目录名与轴不对齐**：`AttachedBehaviors/` 只有 WorkflowSystem 一条轴。

---

## 二、`TransitionSystem/`：注册与工厂

### 2.1 两段静态链，都不需要宿主动手

| 要注册的东西 | 注册点 | 什么时候真的发生 |
|---|---|---|
| 全部采样器（含同一实例两条登记） | `Interpolator` 的静态构造（`TransitionSystem/Interpolator.cs`） | 第一次构造 `Transition<T>` 时：Core 的字段初始化 `protected TInterpolatorCore interpolator = new();` |
| 采样器所在的宿主 / 解释器 / 优先级 | `TransitionScheduler` 的类型实参（`TransitionSystem/TransitionScheduler.cs`） | 编译期写死 |
| DynamicTheme 的调度器工厂 | `Interpolator.CreateScheduler`（`Interpolator.cs`） | 宿主显式调 `SetPlatformInterpolator` —— 本仓库无人调（§一） |

**没有程序集级入口，也没有 `Initialize()`**：`ModuleInitializer` / `[assembly:` 零命中，只有 `Interpolator` 的静态构造。只用 `Transition<T>` 的宿主什么都不用做。

### 2.2 登记里的两条非常规写法

```csharp
// Interpolator 静态构造的注释：按精确类型查找 —— Brush 与 SolidColorBrush 都要注册
RegisterInterpolator(typeof(Brush), new BrushSampler());
RegisterInterpolator(typeof(SolidColorBrush), new BrushSampler());  // 同一个实例，两条登记
```

1. **`BrushSampler` 被登记两次**（两条 `RegisterInterpolator` 共享一个实例）。Core 的解析次序是「精确类型 → 最近基类 → 接口按名」，`SolidColorBrush` 的最近基类就是 `Brush`，第二条在基类回溯生效时冗余；它只为「属性声明成 `SolidColorBrush` 且路径不走基类回溯」保留，代价为零。这一家的姿态是所有要动画的类型都显式登记。
2. **`Transform3D` 用了全限定名**（`Jalium.UI.Media.Media3D.Transform3D`）—— `Jalium.UI.Media` 下同时有 `Transform`（2D）与 `Media3D.Transform3D`。两个都显式登记，**没有登记 `TransformGroup` / `TranslateTransform` 这些子类**。登记表当前包含 `Point` / `Rect` / `Thickness` / `CornerRadius` / `Size` / `Color` / `Brush` / `SolidColorBrush` / `Transform` / `Media3D.Transform3D`。

### 2.3 这家的平台类型

`TransitionEffect.Priority` 硬编码为 `DispatcherPriority.Render`，`UIThreadInspector.InternalPriority` 是 `Send` —— 两个优先级语义不同、刻意不同：前者是动画帧写入用的优先级，后者是「让回调插队到最前」用的。改成同一个会静默改变观感（帧晚一档）。

`UIThreadInspector.ThreadFor` 的兜底链是四级：target 自己的 `Dispatcher` → `Application.Current?.Dispatcher` → `Dispatcher.FromThread(CurrentThread)` → `Dispatcher.MainDispatcher`；整块包在 `try` 里，落空退 `ThreadRef.None`，后果只是这个目标没有 pacer。`PostCore` 另有两道闸：拿不到 dispatcher 返回 false，`HasShutdownStarted` 也返回 false。

`.Property(...)` 的流式重载集不属于 Core：Core 的 `TransitionCore<...>` 基类里一个 `Property` 都没有，重载全写在各家适配器里（Jalium 的在 `TransitionSystem/Transition.cs`）。⇒ **重载表就是这一家「能被 `.Property(...)` 顺滑写出来的平台类型」的清单**。`SolidColorBrush` 没有自己的重载（虽然它被登记了）—— 声明成 `SolidColorBrush` 的属性靠泛型 `Property<TValue>` 走。

`Property(Expression<Func<T, Transform?>>, ICollection<Transform>)` 是带分支的重载（`Transition.cs` 的 `Transform` 重载）：`Count == 1` 时把单个实例直接 `SetValue`，否则才包 `TransformGroup`。顺手「统一成总是包 TransformGroup」会让依赖具体变换子类类型的宿主静默失效。

---

## 三、`WorkflowSystem/`：附着行为 + 自盒化助手 + 池 + 小地图

表面挂在模板根上的附着行为（不是可继承的 `Canvas` 基类），与 WPF 逐项对齐；节点/连线的样子由模板的 `.cs` 视图类决定。

**附着行为（`AttachedBehaviors/`）**：

| 文件 | 角色 | 附着属性 |
|---|---|---|
| `WorkflowSurfaceBehavior.cs` | 表面（`static`）：用 `SurfacePartRegistry` 按名字认领模板部件、托管刻度层 `PART_RulerOverlay`（找不到槽位时裁剪兜底）、喂视口、平移、Ctrl+滚轮缩放、视口恢复、弹连线菜单、发布画布变换 | `IsEnabled` / `ScrollViewerName` / `CanvasName` / `GridDecoratorName` / `PointerPressSourceName` / `MinimapOverlayName` / `ZoomEnabled` / `CanvasTransform` / `LinkMenuKey` |
| `WorkflowSlotLayoutBehavior.cs` | 槽锚点的写回点：按 `SlotNames` / `SlotEnumeratorNames` 找控件、经 `TransformToVisual` 量中心、经 Core `SlotLayoutPipelineCore` 去重并写 `slot.Anchor` | `IsEnabled` / `SlotNames` / `SlotEnumeratorNames` / `CoordinateHostName` / `CoordinateHostType` / `State` |
| `WorkflowMinimapOverlay.cs` | 小地图（`FrameworkElement, IWorkflowMinimapOverlay`）：DP + 平台绘制 + 鼠标/原生指针输入；管线在 `ViewHosting/Minimap*` | `ScrollViewerName` 等 |
| `WorkflowLinkBounds.cs` | 自盒化助手（`static`）：`Apply(view, points, out originX, out originY)` 把连线元素的布局盒挪到曲线包围盒（`BoxPad = 6`）—— 渲染器按 `RenderSize` 盒裁剪，画到盒外会被静默丢弃；盒不是命中目标 | — |
| `WorkflowNodeDragBehavior.cs` | 标题栏拖拽 → `node.MoveCommand` | 若干附着属性 |
| `WorkflowSlotConnectionBehavior.cs` | 端口手势：按下送出、松开接收，并收拾失败（松回自己、落空 ⇒ 收回虚拟连线） | `IsEnabled` |
| `WorkflowEvents.cs` | 模型事件转给宿主 | `Node` / `Slot` / `Tree` |
| `ViewPool.cs` | 池挂点：`Panel` 上的 `ItemsSource` / `TemplateSelector`；任一变化重建 `ViewSourcePipeline`，`Unloaded` 清理、`Loaded` 重建 | `ItemsSource` / `TemplateSelector` |

`WorkflowSystem/Input/JaliumInputMapper.cs` 是平台输入到 Core 输入的翻译点（键码、修饰键、鼠标键、租借与路由）。

**池层与小地图层（`WorkflowSystem/ViewHosting/`）**：`ViewSourcePipeline` 闭合 Core `ViewSourcePipelineCore`（`ViewFactory` / `ViewContainer` / `ViewScheduler` / `ViewArranger` 等层，批策略默认 `AdaptiveViewPoolPolicy`）。`ViewFactory` 按「选择器 → 沿视觉树上溯的 `Resources`（按 `DataType`）→ `Application.Resources`」查找并按运行时类型缓存。`ViewContainer` 在 `Attach` 时入 `children` 并接上当前 `CanvasTransform`；`Deactivate` 先摘 `ItemsSource` 绑定再清 `DataContext`、`Visibility = Collapsed`；`Activate` 先恢复绑定再设 `DataContext` 与 `Visible`；`Destroy` 才摘树。小地图层 `MinimapPipeline` 闭合 Core `MinimapPipelineCore`，配 `MinimapRenderer`、`MinimapViewportHost`、`MinimapInputHost`。

### 3.1 表面与七个角色的边界

`WorkflowSurfaceBehavior` 持有表面状态：按名字认领模板部件并把可见集喂给 `ViewPool`。要点：

- 部件解析 `SurfacePartRegistry`（`PART_ScrollViewer` / `PART_Canvas` / `PART_GridDecorator` / `PART_SurfaceBorder` / `PART_MinimapOverlay`，可选 `PART_RulerOverlay`）；
- `UpdateViewport` 记账（未测量时退回整张画布；标尺厚度喂给 `SetVirtualizeInset`）；
- 缩放钉 `ZoomPin` + `ZoomPinLifetimeMs = 250`（主动到期定时器 `ZoomPinTimer`）—— 深缩放守卫在适配器里，宿主不参与；
- 平移挂具名按下源的预览相，缩放挂 `ScrollViewer.PreviewMouseWheel` + Ctrl 门控；
- 指针与按键经 `JaliumInputMapper` 翻译进 `WorkflowInput.For(tree).Route(...)`，右键菜单从输入路由里弹；
- 视口恢复状态机在 Core `SurfaceViewportRestoreCore`，本类提供捕获/排队与延迟落点。

其余角色都只伺候这一个表面：节点/连线视图由 `ViewPool` 的 `ViewSourcePipeline` 池化到画布，网格装饰器由模板提供（适配器只按 `IWorkflowGridDecorator` 收），选择器是模板的 `DataTemplateSelector`。**改「画布怎么动」先打开 `WorkflowSurfaceBehavior.cs`；改「卡片/连线长什么样」在模板的 `.cs` 视图类里。**

### 3.2 模板与 Trimmed demo 是「单文件 C# 视图」

`workflow-{tree,node,slot,link}-view` 各产出一个 `.cs` 视图类：构造函数建树、`RegisterName` 登记 `PART_*`、挂附着行为、用 `SetVisualTree` 构造 `DataTemplate`。`workflow-grid-decorator`、`workflow-minimap-overlay`、`workflow-template-selector` 也是 `.cs`。逐个角色的形状见 `memory/modules/Templates/adapters/jalium.md`。

### 3.3 小地图的 `ScrollViewer` 由模板按名字接上

`WorkflowMinimapOverlay.ScrollViewer` 是普通自动属性；`ScrollViewerName` DP 变化或 `Loaded` 时 `ResolveScrollViewer()` 用 `FindName(name) is ScrollViewer viewer` 接上。模板在构造 minimap 时设 `ScrollViewerName = "PART_ScrollViewer"`（`workflow-tree-view/TemplateClass.cs`）就接上，宿主不必自己赋（Trimmed demo 的树也是代码构造）。非 Trimmed demo `Examples/Workflow/Jalium/` 走 `Minimap(viewer)` 构造器。

### 3.4 画布变换的通道：`CanvasTransform` 附着属性

视图池没有 `UpdateRenderTransforms` 这类镜像方法。画布变换的通道是附着属性：表面把世界位移作为 `WorkflowSurfaceBehavior.CanvasTransform` 发布在宿主上（`ApplyLayout` → `SetCanvasTransform` → `PushCanvasTransform`）。tree-view 把同一个 DP 用一个 CLR 属性再暴露一次（`workflow-tree-view/TemplateClass.cs` 的 `CanvasTransform => GetValue(CanvasTransformProperty)`），在 `OnPropertyChanged` / `DataContextChanged` 里把 `Transform` 推给 `Canvas.Children` 上每个池化视图的 `RenderTransform`；node / link 在 `DataContextChanged` / `Loaded` 时从祖先读一次同名属性；`ViewContainer.Attach` 也在新视图入树时接上当前变换。同一个 DP 对象、同一个值、同一种通知；不走绑定。

---

## 四、与 WPF 的对齐

**以 WPF 为基准。** 适配器只依赖 `Jalium.UI.Controls`，XAML 工具链来自消费方自己引用的 `Jalium.UI.Desktop`/`Jalium.UI.Build`；仓库内没有任何 `.jalxaml`，item template 与 demo 都走代码优先，不要求与另外六家同形：

| | 适配器 | 模板与 Trimmed demo |
|---|---|---|
| 表面 | `WorkflowSurfaceBehavior`（附着行为，按名字认领部件） | 构造函数里设 `WorkflowSurfaceBehavior.*`、`RegisterName` 登记部件 |
| 池化 | `ViewPool`（挂点）+ `ViewHosting/`（`ViewSourcePipeline` 闭合 Core 池；`ViewFactory` 三级回退） | 代码里 `ViewPool.SetItemsSource` / `SetTemplateSelector`，选择器同时放进 `Resources["WorkflowTemplateSelector"]` |
| 小地图 | `WorkflowMinimapOverlay`（可继承，`MinimapPipeline` 闭合） | 薄子类设四色；`ScrollViewerName` 接上（§3.3） |
| 节点 | `WorkflowNodeDragBehavior` + `WorkflowSlotLayoutBehavior` | 卡片是 `.cs` 的 `UserControl` |
| 连线 | `WorkflowLinkBounds`（自盒化助手） | 自己的控件 + 自己的 `OnRender` |
| 网格 | 只按 `IWorkflowGridDecorator` 收 | 整个渲染器在模板里（`sealed class : Grid`） |
| 端口 | `WorkflowSlotLayoutBehavior` 量测后写回 `slot.Anchor` | 代码里建 `PART_InputSlot` / `PART_OutputSlots` 并 `RegisterName` |

画布变换也不是绑定：WPF 的模板用 `Path=(behaviors:…Transform)` 读附着属性，而本家的绑定读不到括号路径（§〇 实测：连 `(Canvas.Left)` 也不行）—— 于是 tree-view 把同一个 DP 用 CLR 属性再暴露一次，并在属性变化时把 `Transform` 推给池化子视图（§3.4）。

⇒ 剩下与 WPF 的差异只有实测挡住的那几条（括号路径、渲染器盒裁剪、没有 `LayoutUpdated`），清单与依据在 [`WorkflowSystem/adapters/jalium.md` §三](../WorkflowSystem/adapters/jalium.md)。

## 五、仓库里到底被消费了什么

引用 `VeloxDev.Jalium` 工程的宿主只有 `Examples/Transition/Jalium/Demo/`、`Src/Test/Functional/AutoTest/Samplers/VeloxDev.SamplerTest.csproj`（只反射）、`Examples/Workflow/Jalium Trimmed/Demo/`（代码优先视图 + 附着行为 + 池化）与 `Examples/Workflow/Jalium/Demo/`（只派生 `WorkflowMinimapOverlay`，不接池化）。过渡轴真被跑；Workflow 基类被 Trimmed demo 与模板真派生。

**`SlotTemplate` 只在模板参数 `includeSlotTemplate` 打开时才被 `workflow-tree-view` 设到选择器上**；仓库内两套 demo 只设 `NodeTemplate` 与 `LinkTemplate`（插槽不进池，端口由量测写回）。`workflow-template-selector/TemplateClass.cs` 的 `ISlotComponent` 分支在 `SlotTemplate` 未设时抛 `InvalidOperationException`。

---

## 六、`GlobalUsings.cs` 与 `VeloxDev.Jalium.csproj`

`GlobalUsings.cs` 三行，七个适配器逐字相同（`VeloxDev.TransitionSystem` / `…Abstractions` / `VeloxDev.Threading`）。`TransitionSystem/` 的文件除 `Jalium.UI*` 之外几乎不写 `using` 就能用 `InterpolatorCore`、`ISampler`；它不含 `VeloxDev.WorkflowSystem`，所以 Attached 文件各自写 `using VeloxDev.WorkflowSystem;`。`global using` 是编译期的，不随引用传给消费者。

csproj 里影响代码本身的条件（`VeloxDev.Jalium.csproj`）：

- **单 TFM、不带平台后缀：`net10.0`**。只用跨平台核心，不用 `net10.0-windows` 的 `Jalium.UI.Desktop` 入口包，服务 Windows / Linux / Android；改成 `net10.0-windows` 会让包不能服务 Linux / Android。
- Jalium 包引用只有 `Jalium.UI.Controls`（平台中立核心）；`Jalium.UI.Desktop` 由消费 demo 自己引，适配器包本身不带 `Jalium.UI.Build`。
- Debug → `ProjectReference`／非 Debug → `PackageReference VeloxDev.Core`：两条同时生效会报重复成员。
- `NoWarn` 为 `1573;1591`；`8605` / `8604` 没有触发点（模板值类型 DP 走泛型 `Read<T>`）。net10.0 打开 trim/AOT 分析器与 `GenerateDocumentationFile`。

---

## 七、陷阱（带依据）

1. **`ViewPool` 的 `Unloaded` 清理后在 `Loaded` 重建**：`OnPanelUnloaded` 调 `Cleanup` 并挂 `OnPanelLoadedForRebuild`；同一面板重新进树时 `ItemsSource` 的同值不会再触发 DP 回调，靠这条 Loaded 重建（`ViewPool.Rebuild`）恢复视图。删掉这条 Loaded 重建就是「画布永久空白、无异常」。重新设一次 `ItemsSource` 或走完整重绑也能重建。
2. **重设 `ItemsSource` 或 `TemplateSelector` 是「全拆重建」而不是增量对齐。** 两个 DP 共用 `OnChanged`（`ViewPool.OnChanged`），`Rebuild` 第一行是 `Cleanup`（`Dispose` 旧系统）⇒ 改其中一个，所有池内视图都会隐藏并清 `DataContext`，再按新配置重新物化。
3. **`ViewPool` 只要 `ItemsSource` 非空就建系统，`TemplateSelector` 可以为空**（`ViewPool.Rebuild`）；为空时 `ViewFactory` 走资源回退（沿视觉树 `Resources` → `Application.Resources`）。表面先写选择器、后写 `ItemsSource`（`BindTree`）：第一次变化做一次 `Cleanup` 空转，第二次才建系统。
4. **Core 池的回收桶按 `item.GetType()` 键，active/pending 按引用身份**（`ViewPoolCore` 的 `ViewReferenceComparer`）⇒ 同一集合里放两个引用相同的 item 只会得到一个视图。`ViewContainer.Deactivate` 把 `Visibility` 置 `Collapsed`、`DataContext` 置 `null`、摘掉 `ItemsSource` 绑定后入池，`Activate` 先恢复绑定再赋 `DataContext`。
5. **槽是按登记的名字认领的**：`WorkflowSlotLayoutBehavior` 只认 `SlotNames` / `SlotEnumeratorNames` 列出的控件名（`FindName`），槽自己从控件的 `DataContext` 取；位置经 `TransformToVisual` 到坐标宿主后按 `SlotCoordinateSpace.ScrollSpace` 由 Core 减掉 `CanvasLayout.ActualOffset`。改掉 `RegisterName` 的名字而不改那两个字符串，端口就不会被量测（`slot.Anchor` 保持旧值，命中与连线端点一起错位），且不报错。
6. **回收视图的 `ItemsSource` 绑定会被摘掉**（`ViewContainer.ReleaseItems`）：`Deactivate` 时所有 `ItemsControl` 的 `ItemsSource` 绑定被保存并清除，局部值直接置空；`Activate` 时按保存的 `BindingBase` 恢复。视图里读 `DataContext` 的代码在池化回收后会看到 `null`。
7. **单 TFM `net10.0` 无平台后缀** ⇒ 只能引用 `Jalium.UI.Controls` 这个平台中性包；`NoWarn` 为 `1573;1591`。

---

## 八、入口：我要改 X 先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 画布平移 / 缩放 / 指针路由 / 命中 / 右键菜单 / 刻度层宿主 / 视口恢复 | `WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs`（表面行为，`static` 类 + 若干附着属性）；输入翻译见 `WorkflowSystem/Input/JaliumInputMapper.cs` |
| 节点拖拽 | `WorkflowSystem/AttachedBehaviors/WorkflowNodeDragBehavior.cs` |
| 插槽连接手势 | `WorkflowSystem/AttachedBehaviors/WorkflowSlotConnectionBehavior.cs` |
| 槽的锚点（量测写回 `slot.Anchor`） | `WorkflowSystem/AttachedBehaviors/WorkflowSlotLayoutBehavior.cs` + Core `SlotLayoutPipelineCore` |
| 模型事件转接（node / slot / tree sink） | `WorkflowSystem/AttachedBehaviors/WorkflowEvents.cs`（转发在 Core `WorkflowEventRelay`） |
| 网格线与标尺的数学 / 刻度 / 标签 | 模板 `Src/Templates/VeloxDev.Jalium.Templates/working/content/workflow-grid-decorator/TemplateClass.cs`（`sealed class : Grid, IWorkflowGridDecorator`，整个渲染器都在里面） |
| 卡片长什么样 | 模板 `workflow-node-view/TemplateClass.cs`（`UserControl` + `WorkflowSlotLayoutBehavior` / `WorkflowNodeDragBehavior`） |
| 连线的几何与自盒化 | 自盒化助手 `WorkflowSystem/AttachedBehaviors/WorkflowLinkBounds.cs` + 模板 `workflow-link-view/TemplateClass.cs`（`Refresh` 摆盒、`UpdateGeometry` 烘焙、`OnRender` 画） |
| 端口在哪、怎么命中 | 适配器 `WorkflowSlotLayoutBehavior.cs`（量测写回 `slot.Anchor`）+ Core `WorkflowSurfaceMath` |
| 视图池、每元素视图的创建/复用/回收 | `WorkflowSystem/ViewHosting/`（`ViewSourcePipeline.cs` 闭合 Core 池；挂点 `WorkflowSystem/AttachedBehaviors/ViewPool.cs`；`DataTemplate` 由模板产出） |
| 「item 类型 → 视图」的模板分派 | 模板 `workflow-template-selector/TemplateClass.cs`（`sealed class : DataTemplateSelector`）+ `ViewPool.TemplateSelector` |
| 小地图外观、绘制与导航 | `WorkflowSystem/AttachedBehaviors/WorkflowMinimapOverlay.cs` + `WorkflowSystem/ViewHosting/Minimap*.cs`（模板只是 `MinimapOverlay` 薄派生设四色） |
| 线程、优先级、pacer、调度器 | `TransitionSystem/` 那组短文件 + `TransitionSystem/UIThreadInspector.cs` |
| 让某个 Jalium 类型可动画 | `TransitionSystem/Samplers/` + `TransitionSystem/Interpolator.cs` 静态构造的登记表 |
| 流式 `.Property(...)` 支持哪些类型 | `TransitionSystem/Transition.cs`（重载表） |
| 包结构、TFM、双轨引用 | `VeloxDev.Jalium.csproj` |
| **宿主怎么接上适配器** | 全部代码：tree 构造函数设 `WorkflowSurfaceBehavior.*`（具名部件 + `ZoomEnabled` + `LinkMenuKey`），`ViewPool.SetItemsSource/TemplateSelector` 给画布，小地图构造时设 `ScrollViewerName`。缩放与视口由表面自己管；宿主不需要 `AttachScrollViewer` / `SetTree` / `NotifyZoomCommitted` 这些调用 |

---

## 九、这份文件没写的东西

- 七个角色各自的职责、`PART_*` 约定、契约本身 —— `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3；Jalium 侧的角色机制都在适配器附着行为里，模板是单文件 C# 视图类。
- 这一家的平台硬限制与刻意背离（`Visual.ShouldRenderChild` 按 `RenderSize` 盒裁剪 ⇒ `WorkflowLinkBounds` 自盒化；`IsVirtualLink` 跳过拖拽预览；`CanvasTransform` 通道与括号路径限制；`ZoomPin` 的来龙去脉）—— `memory/modules/WorkflowSystem/adapters/jalium.md`。
- 过渡轴侧采样器逐一分析、`TransformSampler` 的端点短路与草稿实例类型守卫、`BrushSampler` 为什么只能混一个代表色 —— `memory/modules/TransitionSystem/adapters/jalium.md`。
- 模板侧：各条目产出什么形状、标尺 36 的单一来源在模板的 `workflow-grid-decorator` —— `memory/modules/Templates/adapters/jalium.md`。
- 主题切换的完整流向 —— 这一家没有这条线（§一），见 `memory/modules/DynamicTheme/architecture.md`。
- 人面向的「怎么用这套模板搭一个 Jalium 工作流视图」—— `skills/veloxdev-create-workflow/references/practices/gui/jalium.md`。

## Demo 工作台外壳（示例侧）

`Examples/Workflow/Jalium/Demo/MainWindow.cs` 是代码搭的壳：32px 标题条 + 48 活动栏 + 272 侧栏 + 4 分隔 + 主区（`流程图`/`输出` 两个 Tab）+ 4 分隔 + 348 检查器（`属性`/`AI 助手`）+ 24 状态栏。节点卡色板与度量全在 `Views/Workflow/CardPalette.cs`，外壳/标题行/幽灵按钮在 `NodeChrome.cs`，改色只改 `CardPalette`。标题条/状态条用外层单列 `Grid` 包住内层三列 `Grid`，跨列不加在内层根上。

- **运行管理器没有绑定**：`Runs.Changed` 时重建行，并延后一个 dispatcher 轮次再换按钮（点「暂停」时不能在按钮自己的点击栈里把按钮换掉）。行内容照 `WorkflowRunTaskViewModel` 的 `SourceText`/`RootLabel`/`StateText`/`StartedText`/`ElapsedText`/`ProgressText` 与 `Can*` 属性。
- **`WindowStartupLocation.CenterScreen` 在这版 Jalium 上会静默退出**（进程消失、无异常），壳里没有设它；1500×900 窗口的默认位置在 150% DPI 下可能把右边推出屏幕，挪一下窗口即可。
- **Agent 对话是纯文本列表**：Jalium 没有 Avalonia 那种 `MarkdownView`，工具调用以转录行出现，不折成 chat 围栏。
- 小地图仍是适配器自带的 overlay，主区窄时会盖住一块画布。
