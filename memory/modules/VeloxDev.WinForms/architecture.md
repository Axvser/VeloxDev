# VeloxDev.WinForms — 架构

> 代码：`Src/Adapters/VeloxDev.WinForms/` —— `WorkflowSystem/AttachedBehaviors/`（表面行为、通用视觉 `ViewPool`、`WorkflowMinimapOverlay`、`WorkflowInfoOverlay`、`WorkflowEvents`、三个视图附着行为）、`WorkflowSystem/Input/WinFormsInputMapper.cs`、`WorkflowSystem/Platform/`（Win32 样式 + 小地图滚动契约）、`WorkflowSystem/ViewHosting/`（Core 视图管线的 WinForms 闭包）、`TransitionSystem/`、`DynamicTheme/`、`Compat.cs`。视觉 XAML 运行时在 Easel 子模块 `SubRepos/Easel/Src/Easel/`，生成器在 `SubRepos/Easel/Src/Generators/Easel.Generator/`。
> Easel 运行时/示例记忆在 `SubRepos/Easel/memory/modules/Easel/` 与 `SubRepos/Easel/memory/modules/Examples/`；只留集成指针。
> **单一 XAML 后端**：控件是 `Easel.Visuals.Controls` 下的 `VisualElement`，`VisualHost` 是单一 HWND；工作流表面是 `VisualHost` 上的附着行为。每个可见 item 由 `ViewPool` 经 Core 池物化为一个视觉元素，没有第二个 HWND。`Easel.Controls` 只留共享原语。
> **本模块没有 `adapters/` 子目录**：模块名本身即平台；三条轴的平台差异在 `memory/modules/{WorkflowSystem,TransitionSystem,Templates}/adapters/winforms.md`。

## 一、一个项目、三条轴、外加一层基类

| 轴 | Core 契约 | 本项目落点 | 平台差异 |
|---|---|---|---|
| WorkflowSystem | 七个视图角色 + 模型事件 | `WorkflowSystem/AttachedBehaviors/` + `ViewHosting/` | `memory/modules/WorkflowSystem/adapters/winforms.md` |
| TransitionSystem | 宿主/解释器/调度器/帧 pacer/采样器 | `TransitionSystem/`（平台类型 + `Samplers/`） | `memory/modules/TransitionSystem/adapters/winforms.md` |
| DynamicTheme | `IThemeValueConverter` | `DynamicTheme/ThemeValueConverters.cs` | DynamicTheme 模块记忆 |

结构事实：

1. **三条轴互不引用对方的类型**；`GlobalUsings.cs` 把 `VeloxDev.TransitionSystem` / `.Abstractions` / `VeloxDev.Threading` 灌进每个文件（与 WPF/WinUI 同一形状的 3 行），跨轴调用不会被编译期拦下。
2. **命名空间寄生在 Core 上**；例外只有采样器命名空间 `VeloxDev.Adapters.NativeSamplers`（`TransitionSystem/Samplers/*.cs`），与 Core 自己的 `VeloxDev.TransitionSystem.NativeSamplers` 不同。
3. **`VeloxDev.WorkflowSystem.AttachedBehaviors` 在 Core 里不存在**：七家各声明一份同名命名空间。XAML 平台靠 `assembly=VeloxDev.WinForms` 消歧，C# 宿主写全名或别名。
4. **DynamicTheme 在本家没有 demo**（`Examples/Theme/` 只有 Avalonia/WPF）；`DynamicTheme/ThemeValueConverters.cs` 由 headless `ThemeValueConverterTests` 覆盖。

## 二、表面给什么

表面是 `WorkflowSurfaceBehavior`，附着属性挂在视觉根 `VisualElement` 上，经 Easel `IVisualHostBehavior` 控制器把 `VisualHost` 交给行为；宿主是 `VisualHost`，`Root` 是视觉树。部件按 `VisualElement.Name` 解析（`PART_Canvas` / `PART_ScrollViewer` / `PART_GridDecorator` / `PART_MinimapOverlay` / `PART_SurfaceBorder` / `PART_InfoOverlay`），行为接管缩放/滚动、输入、布局、视口持久化与 teardown；`DataContext` 是树的来源。缩放走 `Layout.Scale`，`PART_Canvas.Transform` 只带 `ActualOffset` + 标尺带的平移；`ViewPool` 在 `PART_Canvas` 上按 `Helper.VisibleItems` 建节点/插槽/连线视觉元素，模板自己绑定模型几何与绘制。

| 类型 | 形态 | 要点 |
|---|---|---|
| `WorkflowSurfaceBehavior` | 视觉根附着行为（`RegisterAttached`，目标 `VisualElement`）+ 内部 `WorkflowSurfaceController : IVisualHostBehavior` | 附着属性：`IsEnabled`、`ZoomEnabled`、`ScrollViewerName`、`CanvasName`、`GridDecoratorName`、`MinimapOverlayName`、`SurfaceName`、`PointerPressSourceName`、`VisualTemplateSelector`、`VisualTemplateSelectorKey`、`VisualLink{Color,Thickness,HoverColor,HoverThickness,VirtualColor,Glow}`、`LinkMenuBuilder`、`LinkMenuKey`。`DataContext` 变化经 `VisualHost.Post` 合并重绑；服务端方法 `Refresh`、`GetZoom`、`SurfaceToWorld`/`WorldToSurface`、`GetWorldViewport`/`SetWorldViewport`、`ProcessWheel`、`RouteHostPointerPressed/Moved/Released`。内部 `EnsureParts`/`EnsurePool`/`ApplyLayout`/`UpdateVisibleRegion`/`ZoomAroundViewportCenter`。 |
| `ViewPool` | 附着行为（薄壳，与工作流无关） | `PART_Canvas` 上设 `ItemsSource`/`TemplateSelector`；任一变化或 `Refresh` 重建 `ViewSourcePipeline`。一个 item 一个视觉子元素；按首次挂载时模板 `Panel.ZIndex` 插位（连线在节点前）；回收交 Core；`Changed` 每批一次；`GetActiveViewCount` 给出活动视图数。 |
| `ViewSourcePipeline` + `ViewHosting/` | Core `ViewSourcePipelineCore<VisualPanel,VisualElement,IWorkflowComponent,NonPriority,…>` 的闭包 | 工厂走 `VisualTemplateSelector`；容器 `ViewContainer` 留在画布上隐藏复用；调度器有句柄用 `BeginInvoke`、无句柄同步跑；默认 `AdaptiveViewPoolPolicy`，可套 `WinFormsViewPoolPolicy`。 |
| `WorkflowSlotLayoutBehavior` / `WorkflowNodeDragBehavior` / `WorkflowSlotConnectionBehavior` | `VisualElement` 附着行为 | 节点/插槽模板开 `IsEnabled` 并给 `CoordinateHostName`；槽测量写 `slot.Anchor`；标题行拖动；按下-释放在接收口连接。 |
| `WorkflowMinimapOverlay` | `VisualElement, IWorkflowMinimapOverlay, IWorkflowMinimapScrollSource` | 模板派生/实例化，给调色板；与 `PART_SurfaceBorder` 同级在根 Grid；推入偏移（setter 调 `pipeline.InvalidateViewport()`）、绘制、`ViewportScrollRequested` 事件；映射/放置/拖拽算术在 Core `MinimapPipelineCore`，`ViewHosting/MinimapPipeline` 闭合。 |
| `WorkflowInfoOverlay` | `VisualElement` | 模板实例化（`PART_InfoOverlay`），绑定 `PART_GridDecorator` 的偏移；六行 HUD，视口取 `PART_SurfaceBorder.Bounds`。 |
| `WorkflowEvents` | 附着属性桥 | `Node`/`Slot`/`Tree` 三个被动属性（`I*EventSink`），转发在 Core `WorkflowEventRelay`，订阅跟随 `DataContext`；`IVisualHostBehavior` 让回收视图自解。 |
| `VisualTemplateSelector` | Easel 的抽象基类（`SubRepos/Easel/Src/Easel/Visuals/VisualTemplateSelector.cs`） | 派生类按 item 类型返回 `NodeView`/`SlotView`/`LinkView`；`SelectTemplate(object?) → VisualElement?`。 |
| `IWorkflowGridDecorator` / `IWorkflowMinimapOverlay` | Core 契约 | 网格装饰器/小地图是模板角色；表面每次刷新推偏移。 |
| `NativeWindowStyleHelper` | Win32 样式辅助 | `WS_CLIPCHILDREN`/`WS_EX_COMPOSITED`、`BeginRedraw`/`EndRedraw`；DPI 由 `VisualHost.DpiScale` 提供。 |

**支撑件**：item 物化归 `ViewPool` + `WorkflowSystem/ViewHosting/`（Core 池），定位归模板绑定（`Anchor`/`Size`/`Panel.ZIndex` 的折叠值），缩放归 `Layout.Scale` 折叠；没有 `IWorkflowSurfaceNodeView` 或 `ModelChangeRelay`。

## 三、宿主怎么接起来

- XAML 侧用 DP/附加属性（`Xaml/DependencyProperty`）暴露接线面；适配器内部状态按宿主键存 `ConditionalWeakTable`（控制器/状态/宿主配置），视觉根状态里另持 `SurfacePartRegistry` 与 `PartBindings`。
- **名字是接线语言**：`FindVisualNamed` 递归遍历视觉子树、`Ordinal` 比较 `VisualElement.Name`，取第一个命中；找不到静默跳过。`x:Name` 同时写字段与 `VisualElement.Name`，模板写一次即可。
- **`Refresh(VisualElement root)` 是整树/部件变化后的重推入口**：仅在根有已附着控制器/宿主状态时生效；重新解析部件、装树、装池、捕获视口恢复、重排画布并推标准 metrics 给树与装饰器。`IsEnabled=false` 时控制器 `Detach`、释放部件并清滚动口。
- **平移/缩放**：平移把空白拖动换成 `ScrollViewer` 偏移（`ClampScrollOffset` 扩展画布）；Ctrl+滚轮写 `Layout.Scale` 并走五步提交链（`ZoomAroundViewportCenter`）；滚轮经宿主 `IMessageFilter`（`PreFilterMessage` 只接 `WM_MOUSEWHEEL`/`WM_MOUSEHWHEEL`）和根 `PointerWheel` 先路由 Core，再交 `SurfaceScrollerCore` 滚动。`ApplyLayout` 只在内容偏移变化时重写 `Canvas.Transform` 并失效画布，排版/拖动回调不会反复整面失效；绑定 ScrollViewer 部件时把它临时标为 `IsLayoutBoundary`（卸载还原），画布尺寸/偏移变化只重排滚动容器子树；Ctrl+滚轮经 `SurfaceState.RequestZoom` 按 60Hz 合并（首个立即提交，间隔内倍率相乘，定时器 `BeginInvoke` 刷新，无句柄立即执行），到 0.1/10 夹取边界时直接返回，跳过无变化的缩放提交；`UpdateVisibleRegion` 推标准 `SurfaceMetrics`；demo 的 `GridDecorator`、`FullSlotView`、`NodeSelectionOverlay` 缓存画笔/画刷与线程内 `GraphicsPath`，避免持续拖动/缩放时每帧新建 GDI+ 对象；工作台动态面板重建时经 `WorkbenchViewBase.ClearAndDispose` 释放旧子元素，避免旧的绑定/主题登记留在静态表里。
- **视图物化**：`EnsurePool` 把 `VisibleItems` 与解析出的选择器装到 `PART_Canvas`（`ViewPool.SetItemsSource` / `SetTemplateSelector`）；重建池期间 `state.RefreshingPool` 压住 `Changed`，`Refresh` 返回后统一扫一遍行为与连线样式。
- **小地图/HUD 在视觉树里**：表面把标准 metrics 推给 `WorkflowMinimapOverlay`/`WorkflowInfoOverlay`；拖小地图经 `IWorkflowMinimapScrollSource.ViewportScrollRequested` 写滚动偏移。`MinimapViewportHost` 直接报 overlay 上的 scroll/content offsets 与 `ActualSize − Viewport` 上限。

## 四、`GlobalUsings.cs` 与 `VeloxDev.WinForms.csproj`

- `GlobalUsings.cs` 三行：`VeloxDev.TransitionSystem` / `VeloxDev.TransitionSystem.Abstractions` / `VeloxDev.Threading`；不含 `VeloxDev.WorkflowSystem`（需要 Core 契约的文件各写 `using`）。`global using` 不随包传给消费者。
- TFM：`netframework4.6.1;net5.0-windows;netcoreapp3.0;net10.0-windows`（与 WPF 同四元组）；`net10.0` 档开裁剪/AOT 分析器。四档一起编，新 BCL 调用须在 net461 与 netcoreapp3.0 存在；`Compat.cs` 在 `NETFRAMEWORK || NETCOREAPP3_0` 补 `IsExternalInit` 与 `UnconditionalSuppressMessageAttribute`。
- `Debug` 走 `ProjectReference`、非 Debug 走 `PackageReference`：Core 为 `VeloxDev.Core`；Easel 为 `PackageReference WinForms.Easel`（`Debug` 引 `SubRepos/Easel/Src/Easel/Easel.csproj`；nuget.org 上 `Easel` 这个 ID 被保留，包名是 `WinForms.Easel`）。发布顺序：Easel 的 `WinForms.Easel` / `WinForms.Easel.Generator` 先于 `VeloxDev.WinForms`，父仓 `publish.yml` 打包前等待 Easel 版本可下载。

**验证**：`dotnet test Src/Test/Functional/Headless/VeloxDev.WinForms.Headless.Tests/VeloxDev.WinForms.Headless.Tests.csproj`；`powershell -NoProfile -ExecutionPolicy Bypass -File Src/Test/Functional/Harness/verify-workflow-item-templates-all.ps1 -Strict`；构建 `Examples/Workflow/WinForms/Demo/Demo.csproj` 与 `Examples/Workflow/WinForms Trimmed/Demo/Demo.csproj`。headless 套件含 `WorkflowSurfaceHeadlessTests`、`SlotLayoutHeadlessTests`、`RenderingHeadlessTests`、`MinimapHeadlessTests`、`InfoOverlay*`、`EmbeddedSurfaceHeadlessTests`；模板 harness 证明七家生成/构建/无漂移，不证明绘制。

## 五、陷阱（带依据）

1. **行为要求视觉根解析得到 `VisualHost`**：附着属性挂在视觉根上，根在树里解析不出 `VisualHost` 就不回调 `Attach`；挂到没有宿主的视觉子树不报错，界面空着。
2. **部件名找不到静默跳过**：`FindVisualNamed` 不抛不报，漏名时对应能力静默缺失。
3. **小地图的推入偏移必须自己标脏**：`WorkflowMinimapOverlay` 的 `ScrollOffsetX/Y`、`ContentOffsetX/Y`、`ViewportWidth/Height` 不在 `MinimapMetrics` 里，`Metrics` 的相等比较看不出变化；setter 漏掉 `pipeline.InvalidateViewport()` 时表面在滚/缩放、小地图视口块不动（`UpdateVisibleRegion` 的 `InvalidateVisual` 只重画、不重算映射）。这六个值只用 `InvalidateViewport`，全量 `Invalidate` 会重走全部节点映射。
4. **`ThemeValueConverters.cs` 的类名与 `System.Drawing` 撞名**：用 GDI+ 那个必须全限定（`System.Drawing.ColorConverter` / `FontConverter`）。
5. **`NativeWindowStyleHelper` 里 `WS_CLIPCHILDREN` 与 `WS_EX_COMPOSITED` 同为 `0x02000000`**，却写向不同 index（`GWL_STYLE` / `GWL_EXSTYLE`）；不要按值合并。`CompositedMaxControlCount = 100` 后跳过 composited。
6. **缩放方向**：Ctrl+滚轮时上滚放大 `Scale /= 1.1`，下滚 `Scale *= 1.1`，夹在 `0.1..10`（`ZoomAroundViewportCenter`）。改完 `Scale`/画布尺寸后读滚动上限前先 `SyncLayout`（Easel 排版是惰性的）。
7. **池化视图被移除后留在画布上**：`ViewContainer.Deactivate` 清 `DataContext` 并设 `Collapsed`，`Detach` 不摘树 ⇒ `Canvas.Children.Count` 是「物化过的视图数」，活动视图数看 `ViewPool.GetActiveViewCount`。管道销毁时 `ViewSourcePipeline.Dispose` 经 `ReleaseAll` 才移除并释放。
8. **`Panel.ZIndex` 不是活动排序**：`ViewContainer.Attach` 只在首次挂载时按当前 `Panel.ZIndex` 插位（连线 -1 落在节点前），之后模板改 `Anchor.Layer` 不会重排；`SetZOrder` 是空实现，避免覆盖模板绑定。
9. **Easel 动画由 Easel 直接驱动**：Easel 自带引擎（`Easel.Animation` 的内部 scheduler/run/interpreter/property/sampler），`VisualTransition` 与触发器动作直接驱动。`VeloxDev.WinForms` 只提供 workflow/MVVM 能力；不存在 `XamlAnimation` 模块、`EaselAnimationBootstrap` 或 `AnimationRuntime.Animator` 注册。
10. **`SurfaceName` 只选子树，不换宿主**：输入/命中用宿主坐标，模型坐标经 `canvas.PointFromSurface`/`PointToSurface` 在可视树上换算，不手工补原点差。名字留空且 `host.Root != root` 时控制器取 `root.Name`；名字写错时部件、输入、视口按整棵根树解析（`WorkflowSurfaceBehavior.EnsureParts`）。
11. **Easel 运行时布局/坐标细节**见 `SubRepos/Easel/memory/modules/Easel/architecture.md` 与 `pitfalls.md`。
12. **`WorkflowSurfaceBehavior.Refresh` 不按 `IsEnabled` 早退**：`Refresh(VisualElement)` 只检查有无控制器与宿主状态；禁用时状态已 `Detach` 移除，禁用下调用是 no-op；启用时调用会重写 `Viewport`/`ViewportOffset`，宿主不另写一份。

## 六、入口：我要改 X 先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 表面：部件解析 / 平移 / 缩放 / 视口 / 小地图接线 | `Src/Adapters/VeloxDev.WinForms/WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs` |
| 缩放链/滚动、输入路由、折叠↔世界换算、连线样式 | `Src/Adapters/VeloxDev.WinForms/WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs`、`Src/Adapters/VeloxDev.WinForms/WorkflowSystem/Input/WinFormsInputMapper.cs` |
| item → 视图物化（池、z 序、回收） | `WorkflowSystem/AttachedBehaviors/ViewPool.cs` + `WorkflowSystem/ViewHosting/` |
| 槽测量 / 标题拖动 / 插槽连接 | `WorkflowSystem/AttachedBehaviors/WorkflowSlotLayoutBehavior.cs` / `WorkflowNodeDragBehavior.cs` / `WorkflowSlotConnectionBehavior.cs` |
| 小地图 / HUD / 事件桥 | `WorkflowMinimapOverlay.cs` / `WorkflowInfoOverlay.cs` / `WorkflowEvents.cs` |
| 网格/标尺调色板与间距 | 模板条目 `workflow-grid-decorator/TemplateClass.cs` |
| item → 视图选择器 | `Easel.Visuals.VisualTemplateSelector` + 模板派生类 |
| Win32 样式、100 控件阈值 | `WorkflowSystem/Platform/NativeWindowStyleHelper.cs` |
| DPI 换算 | `VisualHost.DpiScale`（`SubRepos/Easel/Src/Easel/Visuals/VisualHost.cs`） |
| 视觉运行时、DP、绑定、样式、模板 | `SubRepos/Easel/Src/Easel/`（`Easel.Visuals`） |
| 包结构、TFM、双轨引用 | `VeloxDev.WinForms.csproj` |

## 七、这份文件没写的东西

- 七个角色、附着属性名、`PART_*` 命名约定 —— `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3。
- 平台硬限制与逐条坑 —— `memory/modules/WorkflowSystem/adapters/winforms.md`。
- TransitionSystem 侧 —— `memory/modules/TransitionSystem/adapters/winforms.md`。
- 模板形状 —— `memory/modules/Templates/adapters/winforms.md`。
- 搭建指南 —— `skills/veloxdev-create-workflow/references/practices/gui/winforms.md`、`winforms-xaml.md`；动画 —— `skills/veloxdev-create-animation/references/practices/winforms-xaml.md`；Easel UI 指南 —— `SubRepos/Easel/skills/easel-build-winforms-xaml-ui/SKILL.md`。

## Demo 工作台外壳（示例侧）

`Examples/Workflow/WinForms/Demo` 是全视觉工作台：`App.Main` 的 `Application.Run(new MainForm())` 起 `MainForm : Easel.Visuals.Window`（`VisualForm` 自带 dock-filled `VisualHost`），根是 `Views/Workbench/WorkbenchView.xaml`（标题条/`VisualMenu`、活动栏、侧栏、编辑器标签、检查器、状态栏、`DialogOverlay`）。工作流表面是同树中的 `Views/Workflow/WorkflowSurfaceView.xaml`，表面行为声明在该视图根上（控制器按根的 `Name` 从宿主根定位表面）；`WorkbenchView` 设 `WorkflowSurface.DataContext = tree` 再 `WorkflowSurfaceBehavior.Refresh(WorkflowSurface)`，`SurfaceName` 留空即取 `root.Name`；部件/输入/视口按该子树解析；输入点经 `canvas.PointFromSurface` 换成折叠画布局部坐标，不手工补原点差。

- 节点卡与端口经 `DataTemplate` + `CustomTemplateSelector` 物化（`ControllerView` / `TimerNodeView` / `PythonNodeView` / `EnumSelectorNodeView` / `WorkflowNodeCard`、`FullSlotView`、`LinkView`），网格/小地图在 `GridDecorator.cs` / `MinimapOverlay.cs`。节点右键自动布局/布局容差在 `WorkbenchView.OnSurfacePointerPressed` / `EnsureNodeMenu`；元素表是 `ElementListView`。
- 连线流光在 `LinkView.xaml.cs`：静态构造函数向 `WorkflowFlowClock.RegisterDriver` 注册按树共享的 30fps **线程池 `Timer` + UI 投递**驱动（不是 `Transition`，避免 async 续体投回 WinForms 同步上下文）；时钟按真实时间采样，绘制路径也采样。
- `LinkView` 与 `NodeSelectionOverlay` 构造都置 `UnboundedHitTest`，`GetInvalidationBounds` 覆盖自身绘制范围（`NodeSelectionOverlay` 的 `_drawnBounds` 含负象限的节点/组选框）：它们按 `Bounds`（`0..Width`）铺在画布上，但缩放下曲线与组选边框会落入画布局部坐标的负象限，Easel 按非无界元素的 `Bounds` 剔除会让负象限脏区整块跳过绘制。
- 模态对话框是根树里的 `DialogOverlay`（半透明背景 + 内容），不是 `VisualPopup`，因此能盖住画布与全部外壳。
