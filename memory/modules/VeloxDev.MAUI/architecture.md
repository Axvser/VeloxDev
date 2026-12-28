# VeloxDev.MAUI — 架构

> 代码：`Src/Adapters/VeloxDev.MAUI/`（`WorkflowSystem/AttachedBehaviors/`、`WorkflowSystem/Input/MauiInputMapper.cs`、`WorkflowSystem/ViewHosting/`、`TransitionSystem/` 及其采样器、`DynamicTheme/ThemeValueConverters.cs`、顶层 `GlobalUsings.cs`）。
>
> **本模块没有 `adapters/` 子目录，也不该有**：模块名本身就是一个平台，不存在平台轴。三条轴的平台差异分别记在
> `memory/modules/WorkflowSystem/adapters/maui.md`、`memory/modules/TransitionSystem/adapters/maui.md`、`memory/modules/DynamicTheme/`。

---

## 一、一个项目、三条轴、三份契约

这个项目叫「MAUI 适配器」，但实际同时实现了三个 Core 模块的平台侧契约：

| 轴 | Core 契约 | 本项目落点 | 平台差异记在哪 |
|---|---|---|---|
| WorkflowSystem | 七个视图角色 + 模型事件桥 | `WorkflowSystem/AttachedBehaviors/`、`ViewHosting/` | `memory/modules/WorkflowSystem/adapters/maui.md` |
| TransitionSystem | 宿主 / 解释器 / 调度器 / 帧 pacer / 采样器 | `TransitionSystem/`（平台类型 + 一组采样器） | `memory/modules/TransitionSystem/adapters/maui.md` |
| DynamicTheme | `IThemeValueConverter` | `DynamicTheme/ThemeValueConverters.cs` | `memory/modules/DynamicTheme/architecture.md` |

**目录名与轴不对齐**：`AttachedBehaviors/` 只有 WorkflowSystem 一条轴；TransitionSystem 与 DynamicTheme 混在 `TransitionSystem/` 里。与 WPF 同形。

### 1.1 三条轴的命名空间都寄生在 Core 上，Attached 一侧靠嵌套解析 Core 类型

三条轴各自占用 Core 的命名空间：`VeloxDev.TransitionSystem`、`VeloxDev.WorkflowSystem.AttachedBehaviors`、`VeloxDev.DynamicTheme`。采样器是例外，在 `VeloxDev.Adapters.NativeSamplers`。

**`VeloxDev.WorkflowSystem.AttachedBehaviors` 嵌套在 Core 的 `VeloxDev.WorkflowSystem` 里面**，于是这些文件不写 `using VeloxDev.WorkflowSystem;` 也能直接用 `ITreeComponent`、`Viewport`、`WorkflowSurfaceMath`。`WorkflowMinimapOverlay.cs` 的 `ITreeComponent` / `WorkflowTreeProperty` / `WorkflowTree` 都是裸名，而该文件的 using 里没有 `using VeloxDev.WorkflowSystem;`（只有 `Wf` 别名与 `ViewHosting` 等）。别名不引入命名空间，裸名靠命名空间嵌套解析。

推论：

- 若干 Attached 文件里的 `using VeloxDev.WorkflowSystem;` 是多写的（`WorkflowLinkOverlay.cs`、`WorkflowNodeDragBehavior.cs`、`WorkflowSlotConnectionBehavior.cs`、`WorkflowSlotLayoutBehavior.cs`、`WorkflowSurfaceBehavior.cs`、`WorkflowEvents.cs`），删掉不影响编译。必需的是 `WorkflowSurfaceBehavior.cs` 的 `using VeloxDev.WorkflowSystem.StandardEx;`（子命名空间，扩展方法必须显式引入；`StandardSetAnchor` 族在 `Src/Core/VeloxDev.Core/WorkflowSystem/StandardEx/WorkflowNodeEx.cs`）。
- **把 Attached 文件挪到别的命名空间（比如为省 CS0433 改名）会一次性打断所有对 Core 类型的引用**，报一整串「找不到类型」。

### 1.2 「同名类型」在本模块是硬约束，不是风格

`ViewPool` / `WorkflowSurfaceBehavior` / `WorkflowMinimapOverlay` 这些类型名在七家适配器里逐家各有一份，且都在 `VeloxDev.WorkflowSystem.AttachedBehaviors` 这一个命名空间下（Core 没有）。视图池的新分层（`ViewFactory`、`ViewContainer`、`ViewArranger`、`ViewSourcePipeline` 等）同名地住在 `VeloxDev.WorkflowSystem.ViewHosting`，同样是每家一份。后果：

1. **宿主 XAML 必须写 `assembly=`**：`xmlns:behaviors="clr-namespace:VeloxDev.WorkflowSystem.AttachedBehaviors;assembly=VeloxDev.MAUI"`（`Examples/Workflow/MAUI Trimmed/Demo/Controls/Workflow/TreeView.xaml`）。写成 `assembly=VeloxDev.Core` 一个行为类型都找不到。
2. **同时引用两家适配器的 C# 项目会 CS0433**。代价的真实样貌见 `Src/Test/Functional/AutoTest/Samplers/MauiEntries.cs` 的 `Entry<TValue>`：它按程序集 `GetType($"VeloxDev.Adapters.NativeSamplers.{samplerName}", throwOnError: true)` 反射取类型。
3. **给某个公开类型改名 = 跨七家的决定**，且漏改的项目只在「同时引两家」时才炸 —— 见 `extension.md` §四。

### 1.3 不解决什么（常被误以为在这里）

| 不在模块内 | 实际归谁 |
|---|---|
| 七个角色的职责、附着属性名、注册位置 | `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 |
| 缩放/平移/虚拟化/槽位锚点的数学 | Core `WorkflowSurfaceMath`、`WorkflowSlotUpdateGate`、`SurfaceMetricsPush`、`SlotLayoutPipelineCore` 等 —— 本家只调用 |
| 契约需要哪些成员、`FindOrCreate` 为什么必须用 | `memory/modules/TransitionSystem/extension.md` |
| 「主题是什么」「切换什么时候发生」 | DynamicTheme 模块 |
| 生成器 / 分析器 | 本项目不引用分析器包，自己一行 `[VeloxProperty]` 都没有 |
| 装饰器（网格/标尺） | 本家不提供实现，由模板/demo 写（`Examples/Workflow/MAUI Trimmed/Demo/Controls/Workflow/WorkflowGridDecorator.cs`、完整 Demo 同目录）。本家只喂它，见 §3.5 |
| `dotnet new` 模板包 | `Src/Templates/VeloxDev.MAUI.Templates/working/VeloxDev.MAUI.Templates.csproj` 是纯内容包（`IncludeBuildOutput=false`、`EnableDefaultCompileItems=false`、无 `ProjectReference`）⇒ 装模板不带来 `VeloxDev.MAUI` 依赖，宿主必须自己引 |

---

## 二、`TransitionSystem/`：注册与工厂

### 2.1 三条注册路径，只有一条需要宿主动手

| 要注册的东西 | 注册点 | 什么时候真的发生 |
|---|---|---|
| 一组采样器 | `Interpolator` 的静态构造（`TransitionSystem/Interpolator.cs`） | 第一次构造 `Transition<T>` 时：Core 的字段初始化 `protected TInterpolatorCore interpolator = new();`（`Src/Core/VeloxDev.Core/TransitionSystem/Effects/Transition.cs` 的 `new()` 约束） |
| 采样器所在的宿主/解释器/优先级 | `Transition<T>` 的类型实参（`TransitionSystem/Transition.cs`）与 `TransitionScheduler`（`TransitionScheduler.cs`） | 编译期写死 |
| DynamicTheme 的调度器工厂 | `Interpolator.CreateScheduler`（`TransitionSystem/Interpolator.cs`） | **宿主必须显式调** `ThemeManager.SetPlatformInterpolator(new Interpolator())` |

**没有程序集级入口，也没有 `Initialize()`**：`ModuleInitializer` / `[assembly:` 零命中，只有 `Interpolator` 的静态构造。只用 `Transition<T>` 的宿主什么都不用做；只走 DynamicTheme 的宿主漏掉 `SetPlatformInterpolator` 会静默瞬切。

`Examples/Transition/MAUI/Demo/MauiProgram.cs` 与 `Examples/Workflow/MAUI Trimmed/Demo/MauiProgram.cs` 都没有 `SetPlatformInterpolator`：本仓库没有 MAUI 主题 demo（`Examples/Theme/` 只有 Avalonia 与 WPF）。工厂走 `FindOrCreate`，按 target 归档调度器，`Pause`/`Seek`/`Exit` 靠这张表找回动画。

### 2.2 采样器注册

`Interpolator` 静态构造里有本家独有的类型对：MAUI 同时提供单精度的 `Microsoft.Maui.Graphics.PointF/SizeF/RectF` 与 Controls 的 `Point/Size/Rect/Thickness`；成对注册（`Point:PointF`、`Size:SizeF`、`Rect:RectF`），另加 `CornerRadius`、`Shadow`、`Color`、`Brush`、`Transform`。展开在 `TransitionSystem/adapters/maui.md` §一/§三·3。

**`Interpolator.cs` 与采样器文件**一个都不 `using System.Drawing`；裸名 `PointF`/`SizeF`/`RectF` 一律绑到 MAUI 一侧，与注册键一致（`RectFSampler` 不 import `System.Drawing`，见 §五·1）。

### 2.3 `Property(...)` 重载表由本家自己写，Core 一个都没有

Core 的 `TransitionCore` 不提供 `Property(...)`。本家的是 `TransitionSystem/Transition.cs` 的 `Transition<T>.Property` 重载组：

- 第一个是泛型 `Property<TValue>` 兜底；
- 其余分三组：MAUI 类型、`System.Drawing.*`（全部逐字全限定）、`System.Numerics`（在 `#if !NETSTANDARD2_0` 里）。

**语义不同的是 `Transform` 重载**：单个 transform 直接赋值以保留运行时类型，多个才包 `TransformGroup`（包成 group 会改变运行时类型，破坏 `((TranslateTransform)x.RenderTransform).X` 这类嵌套路径）。其余都是「`state.SetValue` + 可选 `state.SetOptions`」两行。

⇒ 加一个新可动画类型要动：`Samplers/` 一个类 + `Interpolator` 静态构造一行注册 +（若要表达式的编译期重载）`Transition.cs` 一段。步骤见 `extension.md` §三·1。

---

## 三、`WorkflowSystem/AttachedBehaviors/`：每个角色的入口与挂载方式

### 3.1 挂法与门槛

| 角色 | 怎么挂上去 | 宿主类型门槛 | 每元素状态存哪 | 需要谁的 `DataContext` |
|---|---|---|---|---|
| 画布宿主 `WorkflowSurfaceBehavior` | `IsEnabled="True"` + 若干 `*Name` + `ZoomEnabled` + `LinkMenuKey` | `ContentView`（`Refresh`/`Attach` 的形参） | 私有附着 DP `State`，装 `SurfaceState` | 宿主自己，沿宿主→Canvas→ScrollViewer→GridDecorator→PointerPressSource 逐级试探（`ResolveTreeViewModel`） |
| 插槽布局 `WorkflowSlotLayoutBehavior` | `IsEnabled="True"` + `SlotNames`/`SlotEnumeratorNames`/`CoordinateHost*` | `ContentView`（`Attach`/`Refresh` 的形参） | 私有附着 DP `State`（`LayoutState`） | 被挂的 `ContentView` 自己 |
| 节点拖拽 `WorkflowNodeDragBehavior` | `IsEnabled="True"` + `CoordinateHost*` | `View`（`Attach` 的形参） | 私有附着 DP `State`（`DragState`） | 自己或祖先（`ResolveCoordinateHost` 的 `FindByName` → 祖先类型回退） |
| 插槽连接 `WorkflowSlotConnectionBehavior` | `IsEnabled="True"` | `View`（`Attach` 的形参） | 私有附着 DP `State`（`ConnectionState`） | 自己；坐标宿主与画布靠遍历祖先现找，见 §3.2 |
| 视图池 `ViewPool` | 赋 `ItemsSource`（附着 DP）+ `TemplateSelector`（附着 DP） | `Layout`（`Ensure`/`Cleanup` 检查 `is not Layout`） | `ConditionalWeakTable<Layout, ViewSourcePipeline>`（`Systems`） | 不读；它是写 DC 的一方 |
| 小地图 `WorkflowMinimapOverlay` | 不用挂：继承它 + 赋 `WorkflowTree`（或作 `PART_MinimapOverlay`） | 继承（`Grid, IDrawable, IWorkflowMinimapOverlay`；`public class`，本模块的非 `sealed` 类） | 实例字段 + Core `MinimapPipeline` | 不读，自己订阅 Core 模型（`OnTreeChanged` 起） |
| 链接层 `WorkflowLinkOverlay` | 不用挂：XAML 里绑它的偏移 DP | `GraphicsView` 子类（sealed） | 实例字段 | 不读 |
| 模型事件桥 `WorkflowEvents` | 绑 `Node`/`Slot`/`Tree` 到 sink | `VisualElement` | `ConditionalWeakTable<VisualElement, Attachment>` | 订阅跟随 `BindingContext`（转发在 Core `WorkflowEventRelay`） |

**`IsEnabled` 默认 false**，各开关注册时给的都是 `false`，必须显式打开。`ViewPool` 没有 `IsEnabled`（靠赋值触发，`OnTemplateSelectorChanged` 无条件 Cleanup → Ensure，不看开关）。

每个 `OnIsEnabledChanged` 都先 `Detach` 再 `Attach`（`WorkflowSurfaceBehavior.Attach` 的第一行就是 `Detach`），重复置 `True` 不会叠加订阅；`Detach` 里 `ClearValue(StateProperty)` 顺带丢状态。

### 3.2 坐标宿主有两套约定，连接行为不属于任何一套

另两个行为用 `CoordinateHostName` + `CoordinateHostType` 附着属性（`WorkflowSlotLayoutBehavior.cs`、`WorkflowNodeDragBehavior.cs`），解析方式是「先 `FindByName`，再沿祖先找第一个可赋成 `hostType` 的，默认 `AbsoluteLayout`」（`WorkflowNodeDragBehavior.ResolveCoordinateHost`）。

**`WorkflowSlotConnectionBehavior` 没有任何 `CoordinateHost*` 属性**（DP 只有 `IsEnabled` 和私有的 `State`）。它走两条固定规则：

- 坐标宿主 = 最近的祖先 `AbsoluteLayout`（`FindCoordinateHost`）；
- 画布 = 最近的祖先 `ContentView` 且 `GetIsEnabled` 为真（`FindSurface`）。

⇒ 给它挂 `CoordinateHostName` 是静默无效的（在 XAML 里根本不解析）；把插槽放在非 `AbsoluteLayout` 的宿主里、又没让 `CoordinateHost` 指对，另两个行为能救、这一个救不回来。见 `extension.md` §二·3。

### 3.3 两个 overlay 的不对称：一个被推、一个自己绑

- `WorkflowMinimapOverlay` 实现 `IWorkflowMinimapOverlay`，由表面推数据：`ApplyVisibleRegion` → `SurfaceMetricsPush.PushMinimap` 写偏移、视口、`WorkflowTree` 与可用区；内部用 `MinimapPipeline`（Core `MinimapPipelineCore` 的 MAUI 闭合）绘制/命中/导航。它是两个 `GraphicsView` 的 `Grid`：全表面 `_drawView`（`InputTransparent`）+ 只盖小地图矩形的 `_inputView`；支持层在 `ViewHosting/Minimap*.cs`。
- `WorkflowLinkOverlay` 不实现 `IWorkflowGridDecorator` 或任何 Core 接口（`GraphicsView` 子类）。偏移/标尺 DP 与网格装饰器同名同义（`ScrollOffsetX/Y`、`ContentOffsetX/Y`、`RulerThickness`），另有 `WorkflowTree`、`InteractionSource`、`LinkLineColor`/`VirtualLineColor`/`StrokeWidth`/`LinkFlowEnabled`。它只画静息线；命中、`Delete`、右键转发经 `InteractionSource` 走几何命中；悬停高亮由宿主订阅 `IInputEvents` 叠层（demo 的 `LinkHighlightLayer` 沿 `ILinkHitTestable.Curve` 画，从 GridDecorator 实例绑，`Examples/Workflow/MAUI Trimmed/Demo/Controls/Workflow/TreeView.xaml`）。

⇒ 装饰器是链接层偏移的源；只喂装饰器不喂链接层时链接层停在 0 偏移。

### 3.4 `Refresh` 是重驱动入口，被两道闸挡着

`WorkflowSurfaceBehavior.Refresh(ContentView)` 重解析命名部件 → `ApplyLayout` → `UpdateVisibleRegion`。两道闸在最前：

1. `if (!GetIsEnabled(host)) return;` —— 没打开开关时调它什么也不做。
2. `if (state.IsRefreshing) return;` —— 重入守卫（画布扩张级联多次 Refresh，正反馈减速螺旋）。

另有 `RequestRefresh(ContentView)` 把同一轮内的请求合并成一次主线程冲刷（`MainThread.BeginInvokeOnMainThread` 后 `Refresh`）。

插槽布局那边同名的 `Refresh(ContentView)` 走 `Measure(control, SlotLayoutTrigger.Viewport)`，是**合并一次的 16 ms 延后**，与上面的「立刻做完」不是一回事 —— 两条同名 API 别互推。

### 3.5 谁写 Core 模型：只有一处

写 Core 模型状态的是 `ApplyVisibleRegion`：写 `viewModel.GetHelper().Viewport = new Viewport(...)` 与 `viewModel.Layout.ViewportOffset`。上游 `UpdateVisibleRegion` 用 `MainThread.BeginInvokeOnMainThread` 把一帧内的多次请求合并成一次（守卫 `IsVisibleRegionUpdateQueued`，回调里再验一次状态身份）。写进去的是世界坐标；`CaptureViewportRestore` 在三处入口读取存档，`RequestViewportRestore` 与 `TryGetViewport` 是配套的公开入口（`WorkflowSystem/extension.md` §3.9-10）。

装饰器/小地图的偏移是另一条路：`ApplyLayout` 在每次 Refresh 里从 `ScrollViewer.ScrollX/Y` 写一遍，`ApplyVisibleRegion` 又写第二遍（`SurfaceMetricsPush.PushGrid` / `PushMinimap`）。第二次写是免费的（overlay 合并重绘），第一遍保证平移途中网格与内容同帧一致。

### 3.6 视图池的层

`ViewPool` 的 `Ensure` 只在 `ItemsSource` 与 `TemplateSelector` 都非空时建 `ViewSourcePipeline`；`OnItemsSourceChanged` 在旧源非空时 Cleanup、新源非空时 Ensure；`OnTemplateSelectorChanged` 无条件 Cleanup + Ensure；`Layout.Handler` 变 null 时 Cleanup（`OnLayoutHandlerChanged`）。`ViewSourcePipeline` 组合 `ViewFactory`、`ViewContainer`、`ViewArranger`、`ViewScheduler`、`ViewDiagnostics` 等层（都在 `WorkflowSystem/ViewHosting/`）。`ViewFactory` 只问 `DataTemplateSelector`（没有资源回退），选择器异常/返回 null 记为 `_unsupportedTypes` 并返回 null。`ViewContainer` 把隐藏视图留在 `Layout.Children` 里（`Deactivate` 写 `BindingContext=null`、`IsVisible=false`、`ZIndex=-100`，并释放 `ViewArranger` 订阅），只有 `Destroy` 才摘树。

---

## 四、不变量：谁拥有状态，什么必须成对

1. **每个附着行为的每元素状态只住在私有附着 DP `State` 里**，`Detach` 时 `ClearValue`。没有全局注册表（例外：`ViewPool` 的 `ConditionalWeakTable` `Systems`，状态天然按 `Layout` 归档）。
2. **两处进程级静态是刻意的**：`WorkflowNodeDragBehavior.IsDraggingNode` 与 `WorkflowSlotConnectionBehavior._activeConnection` / `IsDraggingConnection`。它们表达「全局同一时刻只允许一次节点拖拽 / 一次连线拖拽」。`IsDraggingNode` 被平移逻辑读（`WorkflowSurfaceBehavior` 的多处平移锚点计算），删掉会连累平移；跨行为的读法只有这几处。
3. **`Attach` 必须先 `Detach`**；`Detach` 必须可重入（先 `-=` 再清状态）。所有 `OnIsEnabledChanged` 都依赖这一点。
4. **视图被隐藏时留在 `_layout.Children` 里**：`ViewContainer.Detach` 是空的，`Deactivate` 写 `IsVisible=false` + `ZIndex=-100` + `BindingContext=null` 并释放 `ViewArranger` 订阅，只有 `Destroy` 移除；移除会触发昂贵的 MAUI 重排 ⇒ 遍历子元素时不能假设「看不见 = 不在」。
5. **窗口增长方向是单向的**：`ApplyLayout` 里 `WidthRequest/HeightRequest` 只增不减（两个 `if` 都带 `<` 判定），尺寸还有 `Math.Max(1, ...)` 下限。
6. **`ApplyVisibleRegion` 的 NaN 提前返回是硬前提**。`NaN <= 0` 在 C# 里是 `false`，Core 的守卫抓不到；放进去会让 `Viewport → Virtualize → 空间索引` 把整批 `VisibleItems` 清空（注释明写「links permanently disappear」）。`IsUsableViewport` 与 `ActualOffset` 的 `double.IsFinite` 一起守门。

---

## 五、陷阱（带依据）

1. **注册键与采样器实现必须是同一个 `RectF` —— 这个名字在不同 using 下会解到不同类型。**
   - `TransitionSystem/Interpolator.cs` 的 `RegisterInterpolator(typeof(RectF), new RectFSampler());`：该文件只 `using` 了 `Microsoft.Maui.Controls.Shapes` 与 `VeloxDev.Adapters.NativeSamplers`，没有 `System.Drawing`；而 `System.Drawing` 里没有叫 `RectF` 的类型（它叫 `RectangleF`）。MAUI 的隐式 using 里有 `global using Microsoft.Maui.Graphics;`（生成物 `obj/.../VeloxDev.MAUI.GlobalUsings.g.cs`）⇒ 这个 `RectF` 只能是 `Microsoft.Maui.Graphics.RectF`。
   - 采样器那侧（`Samplers/RectFSampler.cs`）一旦 `using System.Drawing;`，就会解成 `System.Drawing.RectangleF` —— 与键解到的不是同一个 `Type`（本模块的采样器都不 import `System.Drawing`）。
   - **后果**：声明为 `Microsoft.Maui.Graphics.RectF` 的属性走注册表解析（精确类型命中，Core `InterpolatorCore.TryGetInterpolator`；`RectF` 是 struct，基类链走到 `ValueType`/`object` 就没了，没有别的回退），**第一帧抛 `InvalidCastException`**；`SamplerSet.ApplyCore` 的 `catch` 接住，报一条 `ErrorStage.Sampling` 诊断，`CancelQuietly()`，返回 —— 整条 run 被取消，不是静默降级。
   - **不受这条键影响的**：`System.Drawing.RectangleF` 由 Core 注册（`InterpolatorCore` 静态构造里的 `RectangleFSampler`）；`Microsoft.Maui.Graphics.Rect` 走同一个静态构造里的 `RectSampler`。
   - **对齐方式**：名字 / 键 / 实现三处都解 `Microsoft.Maui.Graphics.RectF`（改采样器体，不留 `System.Drawing` 的 using）。不能把键改成 `typeof(System.Drawing.RectangleF)`：那会经 `AddOrUpdate` 顶掉 Core 的 `RectangleFSampler`（last-writer-wins，`InterpolatorCore.RegisterInterpolator`）。同名从来不是问题（键是 `Type`），同一个 `Type` 才是。
   - 测试：`SamplerCoverageTests` 对的是采样器类型集合，不是 `(键, 采样器)` 配对；`Src/Test/Functional/AutoTest/Samplers/SamplerKeyTests.cs` 拿真实注册表问「条目声明的类型解析到谁」，`EveryEntry_ValueTypeResolvesToTheSamplerItNames` 比采样器类型、`EveryEntry_SamplerTheRegistryResolves_AcceptsAValueOfThatKey` 跑一帧看接不接得住。

2. **模板查找只有「`TemplateSelector` 选中」这一条路**：`ViewFactory.SelectTemplate` 只问 `DataTemplateSelector`，没有从 resources 按 key 找模板的第二条路 —— 与 `ViewPool.Ensure` 要求 `GetTemplateSelector(layout) is not null` 正好印证。`Resources` 里放 `DataTemplate` 不会被选中。

3. **`WorkflowMinimapOverlay.RulerBand => 0`**，宿主只把网格装饰器的 `RulerBand` 转发给虚拟化 inset（`WorkflowSurfaceBehavior.ReadMetrics` → `SurfaceMetricsPush` → `SetVirtualizeInset`）。小地图自己的标尺带不参与 inset。

4. **`#if WINDOWS` 在本家会编出两个不同的程序集**。csproj 的 TFM 是 `net10.0;net10.0-windows10.0.19041.0`，七家里只有本家是「平台中立 + windows」一对。**多处 `#if WINDOWS`**（Surface、Minimap、LinkOverlay、NodeDrag、SlotLayout、SlotConnection 各有多处）在两个 TFM 下是两份不同的实现，而它们在 `TransitionSystem/` 里一处也没有（Transition 轴只有与 TFM 无关的 `#if !NETSTANDARD2_0`）。

   MAUI demo 的 Windows TFM 是条件的 —— `Examples/Workflow/MAUI Trimmed/Demo/Demo.csproj` 用 `Condition="$([MSBuild]::IsOSPlatform('windows'))"` 才追加 `net10.0-windows10.0.19041.0`（`Examples/Workflow/MAUI/Demo/Demo.csproj` 是固定 TFM 列表）。在非 Windows 机器上这些分支不参与编译。Windows 上跑起来的 exe 路径在 `Src/Test/Functional/AutoTest/Drivers/MauiDemoDriver.cs`。

5. **`Microsoft.Maui.Graphics.RectF` 与 `System.Drawing.RectangleF` 在本模块里共存**，凡是新写采样器都要先问「键是哪一侧」。反面教材是坑 1；正面做法是 `PointFSampler.cs`（不 import `System.Drawing`），而 `Transition.cs` 里那组 `System.Drawing.*` 重载是逐字全限定写的。**绝不要在 `Interpolator.cs` 顶部加 `using System.Drawing;`**：`RegisterInterpolator(typeof(PointF), ...)` 与 `RegisterInterpolator(typeof(SizeF), ...)` 会静默改指 `System.Drawing`，变成注册 Core 的类型。

6. **`GlobalUsings.cs` 不传给消费者**。它内容（`VeloxDev.TransitionSystem`、`...Abstractions`、`VeloxDev.Threading`，七家逐字相同）是编译期的；宿主要用 `Transition<T>` 仍得自己写 `using VeloxDev.TransitionSystem;`。它也不含 `VeloxDev.WorkflowSystem` —— 但见 §1.1，Attached 文件大多不需要那一行。

7. **`obj/` 里有陈旧产物，别拿它当事实**。`obj/Debug/net10.0-windows10.0.17763.0/` 里的 `VeloxDev.MAUI.GlobalUsings.g.cs` 没有 MAUI 的隐式 using；当前 TFM 目录里的才是另一份。别按 `obj/` 推当前 TFM 或当前 API。

8. **模板选择器对同一个 VM 类型只会被问一次**：`ViewFactory` 把结果按 `Type` 缓存（`_templates`，命中即短路，未命中才写入），字典在系统生命周期内不清空。系统在换 `ItemsSource`/`TemplateSelector` 或 `Layout.Handler` 变 null 时 `ViewPool.Cleanup` → `Systems.Remove(layout)`，缓存才跟着没。selector 里写「按状态换模板」的逻辑在一次系统生命周期里只生效一次。

9. **`ViewFactory` 会「探测」它没法物化的 item**：选择器抛异常或返回 null 时，该运行时类型记进 `_unsupportedTypes`、返回 null，而不是让整批炸。选择器「按 item 类型分派、不认识的返回 null」是受支持的写法；跳过是静默的。

10. **小地图的可用区取 surface 的视口读数，不取 `MinimapOverlay.Width/Height`。** 同一趟布局里 `ScrollView` 先 arrange、同级浮层后 arrange；表面在 `ScrollView.SizeChanged` 里 `Refresh` 时读浮层尺寸拿到的是上一次的，窗口每 resize 一次小地图就慢一档。`WorkflowSurfaceBehavior.ReadMetrics` 只用传入的视口宽高与装饰器的 `RulerBand`，结果经 `SurfaceMetricsPush.PushMinimap` 写 `AvailableRight/Top/Bottom`，`WorkflowMinimapOverlay.RefreshPipelineSettings` 只读这些推来的值。

---

## 六、`GlobalUsings.cs` 与 `VeloxDev.MAUI.csproj`

**`GlobalUsings.cs`** 见 §五·6。

csproj 里影响代码本身的非显然条件（`VeloxDev.MAUI.csproj`）：

- **Windows TFM 下限 `10.0.19041.0`**：MAUI 10.0.x 只为 `net10.0-windows10.0.19041`（和 20348）发 Windows 资产；低于它时构建静默退回平台中立 `net10.0` 程序集，`#if WINDOWS` 需要的 Windows 专属类型全没有（csproj 顶部注释）。
- **`MauiVersion` 必须等于工作负载的 `$(MauiVersion)`**：低于消费 app 解析到的版本会让 app 的 `pri.resfiles` 同时列出两个版本的 `Microsoft.Maui.pri`，报 PRI175 / PRI277。改它 = 改整个 Windows 分支能不能编译。
- **Windows TFM 必须显式引 `Microsoft.WindowsAppSDK`**（条件 `ItemGroup`）：app 从 MAUI SDK 拿到它，类库必须自己引用；版本取消费 app 中 MAUI 解析到的那个，低于它报 NU1605。这是 `#if WINDOWS` 里能写 `Microsoft.UI.Xaml.*` 的前提。
- **`SupportedOSPlatformVersion`/`TargetPlatformMinVersion` 的 `Condition` 覆盖 ios / maccatalyst / android / windows / tizen**：这些平台标识符有一半不在 `TargetFrameworks` 里（没有 android/ios TFM），条件不成立即为死条件。windows 的 min-version 是 `10.0.17763.0`，低于 TFM 的 19041 ⇒ `obj/` 里会看到 `net10.0-windows10.0.17763.0` 目录（见 §五·7）。
- **`NoWarn` 只有 `CA1416`**（平台兼容性）。
- **`AllowUnsafeBlocks`** 在本模块无消费者（全模块 `unsafe` 零命中），是模板残留。
- **Debug → `ProjectReference` / 非 Debug → `PackageReference`**：与生成器双轨同形；包只依赖 `VeloxDev.Core`。
- **`GeneratePackageOnBuild` 打开**，且不生成 XML 文档（XML 注释不进 `.xml`）。

---

## 七、入口：我要改 X 先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 画布平移 / 缩放 / 捏合 / Windows 的 Ctrl+滚轮 / 平移到边时的扩张 | `WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs`（数学在 Core `WorkflowSurfaceMath`） |
| 可见区、装饰器与小地图的喂值、`Viewport` 写回 | 同上，`UpdateVisibleRegion` / `ApplyVisibleRegion` / `ReadMetrics`；Core `SurfaceMetricsPush` |
| 平台输入 → Core 输入 | `WorkflowSystem/Input/MauiInputMapper.cs` |
| 连线右键菜单 / 视口恢复 | 同上（`WireLinkMenu`、`RequestViewportRestore`、`CaptureViewportRestore`） |
| 节点拖拽的落点与坐标宿主 | `WorkflowSystem/AttachedBehaviors/WorkflowNodeDragBehavior.cs` |
| 插槽锚点写回、重同步信号源 | `WorkflowSystem/AttachedBehaviors/WorkflowSlotLayoutBehavior.cs`（Core `SlotLayoutPipelineCore`） |
| 插槽两阶段连接命令 | `WorkflowSystem/AttachedBehaviors/WorkflowSlotConnectionBehavior.cs` |
| 视图池、模板查找、分批 | `WorkflowSystem/ViewHosting/`（`ViewSourcePipeline` 组合各层；挂点 `WorkflowSystem/AttachedBehaviors/ViewPool.cs`） |
| 小地图外观、绘制、输入与管线 | `WorkflowSystem/AttachedBehaviors/WorkflowMinimapOverlay.cs`、`WorkflowSystem/ViewHosting/Minimap*.cs` |
| 链接层绘制、裁剪、光带、命中 | `WorkflowSystem/AttachedBehaviors/WorkflowLinkOverlay.cs` |
| 把模型事件接给宿主的 sink | `WorkflowSystem/AttachedBehaviors/WorkflowEvents.cs` |
| 某个 MAUI 类型可动画 | `TransitionSystem/Samplers/` + `TransitionSystem/Interpolator.cs` 的静态构造 + `Transition.cs` 的 `Property` 重载组 |
| 线程、优先级、pacer、调度器 | `TransitionSystem/UIThreadInspector.cs`、`TransitionInterpreter.cs` —— 差异与坑见 `TransitionSystem/adapters/maui.md` |
| 主题字符串 → 值 | `DynamicTheme/ThemeValueConverters.cs`（仓库内无消费者，见 §八） |
| 包结构、TFM、双轨引用、MAUI 版本钉法 | `VeloxDev.MAUI.csproj` |
| **宿主怎么把这些接起来（最小可读样本）** | `Examples/Workflow/MAUI Trimmed/Demo/Controls/Workflow/TreeView.xaml`（附着属性 + 链接层绑定一次看全）；节点/插槽侧看同目录的 `NodeView.xaml`、`SlotView.xaml` |

---

## 八、这份文件没写的东西（以及为什么）

- 七个角色职责、`PART_*` 约定 —— `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 与 `skills/veloxdev-create-workflow/references/practices/view-layer.md`。
- 本家的平台硬限制、刻意背离与逐条坑（16k 纹理上限、托管 `SizeChanged` 是 arrange 途中、原生 extent 异步重测、Windows 上原生 `ScrollViewer` 降级为被动容器等）—— `memory/modules/WorkflowSystem/adapters/maui.md`。
- TransitionSystem 侧采样器逐条分析、`IsRepeating` 与 WinUI 的对立、`IsAlive` 用窗口数 —— `memory/modules/TransitionSystem/adapters/maui.md`。
- **`ThemeValueConverters.cs` 在本仓库没有消费者**：全仓没有任何 `.cs` / `.xaml` 引用它，`Examples/Theme/` 也没有 MAUI 主题 demo。改它跑不出症状；它不属于 Transition/Workflow 契约（`TransitionSystem/adapters/maui.md` §四·4 同结论）。
- 人面向的「怎么用模板搭 MAUI 工作流视图」—— `skills/veloxdev-create-workflow/references/practices/gui/maui.md`。
- **验证线**：Transition 轴有自动验收（`Src/Test/Functional/AutoTest/` 的 `Drivers/MauiDemoDriver.cs`、`Conformance/MauiConformance.cs`、`Samplers/MauiEntries.cs`）；Workflow 轴没有自动验收 —— `Examples/Workflow/` 下没有 `AUTO TEST` 目录，执行样本是 `Examples/Workflow/MAUI Trimmed/Demo/`。

## Demo 工作台外壳（示例侧）

`Examples/Workflow/MAUI/Demo/Controls/Workflow/WorkflowView.xaml` 根是 `Grid RowDefinitions="32,*,24"`；工作区 `WorkbenchGrid` 列是 `48,272,1,*,1,348`（活动栏/侧栏/分隔/主区/分隔/检查器）。侧栏三页（资源管理器 / 运行 / MCP）由 `ShowSidebarPage` 切；元素列表是同一张 `CollectionView` 换 `ItemsSource`（`SelectElementKind`）；运行页绑 `Runs.Tasks` + `Runs.Selected`；检查器两页由 `ShowInspectorPage` 切；主区页签由 `SelectMainTab` 切。运行状态、编译段数、元素计数与缩放只在状态栏和运行页出现。

**数据是共享 `TreeViewModel` 的那一份**：`Runs`（`WorkflowRunCatalog`）、`SelectedElement`、`CompiledStructure`、`ExecutionLog` 都来自 `Examples/Workflow/Common/Lib`。运行任务直接调 `WorkflowRunTaskViewModel` 的 `Pause()/Resume()/Stop()/Start()`，可见性绑 `Can*`。

色板在 `Resources/Styles/CardTheme.xaml`：节点卡用 `Card*`，外壳用 `WorkPanel*` / `WorkBorder*` / `WorkAccent*` / `Workbench*` Style；节点视图只引用 `Accent*` 键，`InfoOverlay.xaml` 的 HUD 颜色就地写。MAUI 的 `Border` 没有 `BorderThickness`（只有统一 `StrokeThickness`），只描底边的分隔用 1px `BoxView`。

### 这层壳上踩过的 MAUI 事实

1. **点行里的 `Label` 不会让 `CollectionView` 选中该行**（Windows 上实测）。元素列表与运行页在 DataTemplate 根上各挂一个 `TapGestureRecognizer`（`OnElementRowTapped` / `OnRunRowTapped`），行内文字 `Label` / 左侧 `VerticalStackLayout` 设 `InputTransparent="True"`，右侧按钮保持可点。
2. **`StaticResource` 缺键编译期不报**：SourceGen 只校验类型与属性，`{StaticResource …}` 缺失要等运行时 `InitializeComponent` 抛 `XamlParseException`。WinUI 宿主已有的 `UnhandledException` 处理器会把它标成 handled，症状可能只是「窗口起来但内容空白/直接退出」。另：MAUI 控件名是 `Switch`（`IsToggled` / `Toggled`），不是 Avalonia 的 `ToggleSwitch`。
3. **MAUI 没有可放在布局里的菜单栏，`Button` 也只有文本、没有点击弹出的 `Flyout`**（`FlyoutBase` 在本版本只有 `ContextFlyout`）。标题条的文件/编辑/视图/帮助与命令中心走 `Page.DisplayActionSheetAsync`（`ShowMenuAsync` / `ExecuteMenuCommand`）；命令中心本体是 `Border` + `TapGestureRecognizer`。窗口最小化/最大化/关闭交给操作系统标题条（`Shell.NavBarIsVisible="False"` 后仍保留）。
4. **`CollectionView.ScrollTo` 对隐藏/未测量的列表不生效**：运行结束后才切到输出页时，一次滚到底会落空。`SelectMainTab("output")` 再调 `ScrollExecutionLogToEnd`，先 `MainThread.BeginInvoke` 一次，再用 `Dispatcher.DispatchDelayed(80ms)` 补一次。

构建用 `-f net10.0-windows10.0.19041.0` 验最快；其它 TFM 需要对应 workload。
