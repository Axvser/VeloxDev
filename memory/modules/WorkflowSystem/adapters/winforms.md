# WorkflowSystem — WinForms

> 契约、七角色与注册位置见 [../extension.md](../extension.md) §3.9 / §4.3；搭建指南见 `skills/veloxdev-create-workflow/references/practices/gui/winforms.md`。连线交互规则见 [../architecture.md](../architecture.md) §3.6。
> 代码在 `Src/Adapters/VeloxDev.WinForms/WorkflowSystem/AttachedBehaviors/`（下文裸文件名都相对这里）；视觉运行时在 Easel 子模块的 `SubRepos/Easel/Src/Easel`（记忆见 `SubRepos/Easel/memory/modules/Easel/`）。
> **输入映射**：平台到标准输入的翻译在 `Src/Adapters/VeloxDev.WinForms/WorkflowSystem/Input/WinFormsInputMapper.cs`；`WorkflowSurfaceBehavior` 只留原生事件、命中与手势。

---

## 一、这家写什么

**工作流表面整棵是视觉树**：宿主是 `VisualHost`，`Root` 是视觉 `UserControl`；`WorkflowSurfaceBehavior` 挂在视觉根上，由 Easel 的 `IVisualHostBehavior` 注入 `VisualHost`；缩放写 `Layout.Scale`，`PART_Canvas.Transform` 只带布局平移，`ViewPool` 按可见集物化节点/插槽/连线。网格装饰器与小地图是**模板角色**（适配器只留 `IWorkflowGridDecorator` / `IWorkflowMinimapOverlay` 契约与小地图基类）。

| 角色 | 这家的实现 | 形状 |
|---|---|---|
| 画布宿主 | `WorkflowSurfaceBehavior`（视觉根 `RegisterAttached` + `IVisualHostBehavior` 控制器；内部 `ConditionalWeakTable<Control, SurfaceState>`） | Easel 注入 `VisualHost` 后按 `VisualElement.Name` 解析 `PART_*`；折叠缩放与滚动、Core 输入路由、布局、视口持久化、小地图接线；DataContext 是树唯一来源 |
| 视觉画布 | `ViewPool`（同目录）+ `WorkflowSystem/ViewHosting/` | `PART_Canvas` 上按 `Helper.VisibleItems` 经 Core 池建视觉子元素；节点/插槽/连线由 `DataTemplate` 定位与绘制 |
| 小地图 / HUD | 模板派生 `WorkflowMinimapOverlay`（`VisualElement`）/ 直接用 `WorkflowInfoOverlay` | 与 `PART_SurfaceBorder` 同级进 tree 根 `Grid`；表面推标准 scroll/content/viewport，拖小地图经 `ViewportScrollRequested` 写入滚动偏移；`WorkflowInfoOverlay.Lines` 把 HUD 文本交给宿主（宿主自己做复制按钮，适配器不含剪贴板 UI） |
| 网格装饰器 | 模板条目实现 `IWorkflowGridDecorator`；刻度层 `Name = "PART_RulerOverlay"` | 视觉 `VisualElement`；标尺带 `RulerBand` 喂虚拟化 inset，并作为 `GridX`/`GridY` 的内容起点与画布平移的一部分；`EnsureParts` 末尾调用 `EnsureRulerOverlayHosted` 按名字找到刻度层并插进 ScrollViewer 默认 chrome 的 Grid，找不到槽位时裁剪刻度层兜底；无约定名刻度层时不裁剪装饰器（会连带剪掉内部 ScrollViewer 的滚动条） | net461/netstandard2.0 没有 `Math.Clamp`/`MathF`，刻度层插入索引与兜底裁剪宽度要用 `Math.Min`/`Math.Max`。
| item → 视图 | `VisualTemplateSelector` | 返回 `NodeView` / `SlotView` / `LinkView` 视觉元素 |
| 槽/拖动/连接 | `WorkflowSlotLayoutBehavior` / `WorkflowNodeDragBehavior` / `WorkflowSlotConnectionBehavior` | `VisualElement` 附着行为，由 `WorkflowSurfaceBehavior` 在每个视觉元素上 `Ensure`；自己测量槽、拖动节点、完成连接 |

**部件按名字交进来，不是按对象**：`FindVisualNamed` 递归视觉子树、`Ordinal` 比较 `VisualElement.Name`，取第一个命中；找不到静默跳过，不抛。

## 二、平台硬限制与由此产生的做法

### 2.1 接线靠附着属性、视觉部件名与 `ConditionalWeakTable`

- `WorkflowSurfaceBehavior` 的开关是视觉根上的 XAML 附着属性：`IsEnabled` / `ZoomEnabled` / `VisualTemplateSelector` / `VisualTemplateSelectorKey` / `LinkMenuKey` / 五个 `*Name` / 视觉连线颜色与宽度；树由视觉根 `DataContext` 提供（没有 `WorkflowTree` 属性或 `SetWorkflowTree` 别名）；`LinkMenuBuilder` 只用于动态菜单。状态放 `ConditionalWeakTable<Control, SurfaceState>`（内部宿主键）。**CWT 不可枚举**。
- 缩放、坐标与输入只暴露视觉根 API（`GetZoom` / `SurfaceToWorld` / `WorldToSurface` / `GetWorldViewport` / `SetWorldViewport` / `ProcessWheel` / `Refresh`）；宿主键实现是私有细节。
- tree 模板把选择器声明成资源 `x:Key="WorkflowTemplateSelector"`；`WorkflowSurfaceBehavior.VisualTemplateSelectorKey` 默认就是这个键，先从 tree 根的 `VisualElement.Resources` 找，再找 `VisualHost.Resources`，显式 `VisualTemplateSelector` 优先。宿主不 `new` 选择器，由模板/配置声明。
- **`x:Name` 同时写字段与 `VisualElement.Name`**；模板只写 `x:Name="PART_*"` 一次即可。
- 节点模板用 `WorkflowSlotLayoutBehavior` 声明 `SlotNames` / `SlotEnumeratorNames`（逗号分隔的视觉元素名）与 `CoordinateHostName`；标题行用 `WorkflowNodeDragBehavior`；插槽根用 `WorkflowSlotConnectionBehavior`。
- 行为挂在哪个元素上就只对那个元素（及后代）生效；`IsEnabled` 默认 `false`，没挂或没写就不测量、不拖动、不连接（没有整卡/全部插槽的回退）。`WorkflowSurfaceBehavior` 在 `EnsureAttachedBehaviors` 里遍历视觉树对每个元素调 `Ensure`。

### 2.2 指针走视觉根冒泡；按下在 `PreviewPointerPressed` 相路由，滚轮从 `VisualHost` 进入

- `WorkflowSurfaceBehavior` 在 `VisualHost.Root` 上订阅 `PreviewPointerPressed` 与 `PointerPressed/Moved/Released/Wheel/Exited`、`KeyDown/KeyUp`（由 `VisualHost` 冒泡）。**按下在预览相路由**（`OnPreviewPressed` → `RoutePressed`），句柄先落在表面里，节点拖动/插槽连接行为在自己的 `PointerPressed` 里读 `GetPressHandle`；命中后经 `canvas.PointFromSurface` 换成折叠画布局部坐标，再 `WorkflowInput.Route`。
- **滚轮**：`VisualHost.OnMouseWheel` → `ProcessPointerWheel` → 根视觉元素的 `PointerWheel` → `WorkflowSurfaceBehavior.HandleWheel`；水平滚轮走 `ProcessPointerHWheel` → `HandleWheel(..., horizontalWheel: true)`。`HandleWheel` 先路由 Core 并读 `PreventDefault`，再按 Ctrl 缩放（`ZoomAroundViewportCenter`）、Shift/横向滚轮横滚、默认竖滚。**画布上不挂 `MouseWheel`**。
- **路由出去的 `DeltaX`/`DeltaY` 是原始轮刻度（一格 120）**，与 `IWorkflowSurfaceScroller.ScrollBy` 同一单位 —— 不要在这里再除 120，宿主的 `ScrollBy(-e.DeltaY, 0)` 会因此再缩一次而几乎不动。**Shift+竖向滚轮仍按竖向事件路由**（带 Shift 修饰键），不要改写成 `ProcessPointerHWheel`：那样 `DeltaY` 会变成 0，宿主拦下默认动作后横滚量为 0。
- ⚠ 实测：`WM_MOUSEWHEEL` 在 `HKCU\Control Panel\Desktop\MouseWheelRouting = 2`（「悬停时滚动非活动窗口」开着）下按指针派发；关掉时是否退化为按焦点派发未验证。
- **表面子树外的指针进同一棵树的路由**：`WorkflowSurfaceBehavior.RouteHostPointerPressed` / `RouteHostPointerMoved` / `RouteHostPointerReleased`（三个 public static，参数 `VisualElement root` + `VisualPointerEventArgs args`）经 `ResolveState(root)` 定位表面状态，再调表面自己的 `RoutePressed` / `RouteMoved` / `RouteReleased`；侧栏工具树拖入画布这类起点在表面外的宿主手势由宿主在根部转发进来。

### 2.3 缩放与画布坐标：共享的 `Layout.Scale` 折叠模型

- 缩放写 `Layout.Scale`（折叠因子，放大 = `Scale < 1`，夹 `0.1..10`）；`EnsureTree` 不改写树上的 Scale。节点/插槽/连线锚点是折叠画布局部坐标（世界 ÷ Scale），节点模板的 `Viewbox` 把固定设计栅格缩进折叠后的卡片框。
- `ApplyLayout` 把画布 `Width/Height` 设为 `Layout.ActualSize`，`PART_Canvas.Transform` 只是平移 `ActualOffset + 标尺带`，不含缩放矩阵；`PART_Canvas` 设 `UnboundedHitTest=true`，视觉裁剪交给 `ScrollViewer`。
- 输入：指针位置经 `canvas.PointFromSurface` 得到折叠画布局部坐标；节点拖动的 `StandardMove` 按 `Scale` 换回世界。`SurfaceToWorld` / `WorldToSurface` 做折叠↔世界换算，`GetZoom = 1 / Scale.Horizontal`。
- Ctrl+滚轮走五步提交链（`WorldAtViewportCenter` → `CollapsePivot` + `Scale` → `EnsureNegativeCover` → 排版 → `PivotCenterScroll` → `ClampScrollOffset`），保持视口中心下的世界点不动；`SyncLayout` 负责在读写滚动上限前让 Easel 排版跑完。
- 模板、模板镜像与两个 Demo 的 GridDecorator 调 `GridX`/`GridY` 时 `contentRect` 传 `RulerBand`（标准 metrics 的 `ContentOffset` 是 `ActualOffset`，不含标尺带）。

### 2.4 平移、滚动与视口持久化

- `PART_ScrollViewer` 走原生滚动（`IsExternalScroll=false`、`IsScrollInputEnabled=false` 由表面接管滚轮）：`ApplyLayout` 设画布尺寸，extent 由 presenter 测量；`ScrollChanged` 触发 `UpdateVisibleRegion`。滚轮经表面 `IMessageFilter` / `PointerWheel` → `HandleWheel` → Core `SurfaceScrollerCore`（`WinFormsSurfaceScrollHost` 报 `ScrollMax(Extent, Viewport)`、`ApplyOffset` 写 `HorizontalOffset`/`VerticalOffset`、`ExpandCanvas` 重排）。按在滚动条上的手势由 `IsOverScrollBar` 判给 `ScrollViewer`。
- 平移：空白处左键按下记 `PanStart` 与 `PanStartScroll`；移动时 `desired = startScroll − pointerDelta`，经 `ClampScrollOffset(..., extendRatio: DefaultPanExtendRatio)` 扩展画布后写滚动偏移，按 60Hz 合并且首格立即应用（`ApplyPanThrottled` / `FlushPan`）。小地图拖拽经 `ViewportScrollRequested` → `OnMinimapScrollRequested` 写滚动偏移。
- 表面每次刷新把标准 `SurfaceMetrics`（`ScrollOffset = ScrollViewer 偏移`、`ContentOffset = ActualOffset`、presenter 视口、标尺带、滚动条占位）推给网格、小地图、HUD 与树视口；`MetricsSampleMatches` 按读数变化跳过重复推送。视口与 `Layout.ViewportOffset` 走 `SurfaceMetricsPush.PushViewport`（`ViewportOffset = scroll − ActualOffset`）。
- 新树挂载时 `SurfaceViewportRestoreCore` 先 `Capture` 再排队恢复（`WinFormsViewportRestoreHost` 经 `BeginInvoke` 写滚动偏移并重推视口）；`DetachTree` 从当前滚动回写 `ViewportOffset`。
- 越界扩展画布只经 `EnsureNegativeCover` 与 `ClampScrollOffset`；画布 extent 只认 `Layout.ActualSize`，不并入节点世界包围盒。回归：`ScrollBars_AppearOnlyOnTheAxisWhoseCanvasOverflows`、`ScrollBars_FollowTheCanvasExtentAndStopAtTheContentEdge`、`ScrollBarThumbDrag_FollowsThePointerWithTheRulerBand`、`ScrollBarTrackPress_JumpsToThePointerAndStaysPutWhileHeld`。

### 2.5 Win32 样式与 HWND 岛

- `WorkflowSurfaceBehavior.Attach` 对 `VisualHost` 调 `NativeWindowStyleHelper.EnsureClipChildren`/`EnsureComposited`。`WS_CLIPCHILDREN` 与 `WS_EX_COMPOSITED` 同值 `0x02000000`，写向不同 index；顶层子窗口超过 `CompositedMaxControlCount = 100` 就不合成。
- `NativeElement`（`<native:…>`）与 `NativeControlHost` 是原生岛；视觉 `TextBox` 聚焦时用私有岛做 IME/无障碍。子 HWND 永远浮在视觉树之上；活体不能变换/混色，需要时用 `IsSnapshot`。
- 小地图/HUD 是视觉树里的同级部件；它们共享单个 `VisualHost` 与同一套折叠坐标，表面推标准 metrics。

### 2.6 连线：选择器给每条 link 一个 LinkView

- `ViewPool` 通过 tree 的 `LinkTemplate` 为每条 link（含 virtual link）实例化一个视图；`DataTemplate` 把 `StartLeft/StartTop/EndLeft/EndTop` 绑到 `Sender.Anchor.*` / `Receiver.Anchor.*`，把 `CanRender` 绑到 `IsVisible`（模板与两个 demo 的 XAML 同形）；表面 `ApplyLinkStyles` 再写 `LineColor`/`LineThickness`/`HighlightColor`/`HighlightThickness`/`IsVirtual`（视图 DP 与附着属性同型 `float`，缺属性就跳过）。视图 `OnRender` 画 cubic 并 `PublishCurve`。
- **Full 与 Trimmed 的 LinkView 脏区策略不同**：
  - Full 的 `GetInvalidationBounds` 取 `_bodyPath.GetBounds()` 外扩 16；`RefreshGeometry` 把 NaN 端点挡在 `Path` 之外，并在 `Dispose` / 池化时用 `_disposed` / `IsRenderReady` 拦住迟到绑定；不拦会让 GDI+ `GraphicsPath` 进入无效状态，之后连 `Reset` 都会抛 `ArgumentException`。
  - Trimmed 的 `LinkView` 在构造里设 `UnboundedHitTest = true`（Easel 的 `IntersectsRenderDamage` 按 `Bounds` 剔除子树，画布尺寸的盒子会漏掉整个负世界象限，表现是虚拟连线只在 x>0,y>0 渲染；该开关让 cull 放行，命中仍由 `IsHitTestVisible = false` 关着）。其 `GetInvalidationBounds`：普通线脏区 = 新曲线包围盒（从四个控制点算出，外扩 12）∪ 上一帧包围盒（只按新曲线算，旧线段留在脏区外，缩放后靠近端口的段会被切成缺口直到整面重画）；虚拟连线脏区 = 整视图 ∪ 曲线包围盒（它每指针帧都在动且可跨到负坐标，只返回整视图 local `0..Width` 会截掉负象限）；隐藏/解绑时回退到基础盒 ∪ `_lastInvalidationBounds`（松手重置虚拟连线时当前几何已没了，旧虚线会留在屏上）。
- **曲线在折叠画布局部空间**：端点绑定槽位 `Anchor` 的折叠值，画布平移对节点与连线同时生效；`Start/End` 与发布给 Core 命中测试的是同一条曲线。
- 命中在折叠画布局部空间按半径判：半径取 `WorkflowInput.HitRadius`（demo 设 `LinkHitRadius = 6f`）。节点卡不透明，压在下面的那段线不画、也不应答，端口附近除外。
- **WinForms 的 ViewPool 是 Core 池的闭包**：`Src/Adapters/VeloxDev.WinForms/WorkflowSystem/ViewHosting/` 组合 `ViewSourcePipelineCore<Panel,VisualElement,IWorkflowComponent,NonPriority,…>`；`ViewFactory` 直接调 `VisualTemplateSelector`，`ViewContainer` 把视图留在画布上（`Deactivate` 清 `DataContext` + `Collapsed`，复用后重新 `Activate`），回收桶、批大小、`Replace` 归 Core（默认 `AdaptiveViewPoolPolicy`；批完成通知由 `WinFormsViewPoolPolicy` 包一层调 `ViewPool.Changed`）。新视图先挂父级再写 `DataContext`，`ElementName`/祖先绑定才能解析；首次挂载按模板 `Panel.ZIndex` 插位（连线 -1 在节点前）。有句柄且消息循环在跑时调度用 `BeginInvoke`，无句柄/无头宿主同步排空（批次内再排下一批入队不递归）；`Changed` 每批一次。
- **基准**：`Src/Test/Performance/Benchmarks/VeloxDev.Adapters.Benchmarks/WinFormsViewPoolBenchmarks.cs`、`WinFormsVisualFrameBenchmarks.cs`，运行 `dotnet run --project ... -c Debug -p:Optimize=true -- --filter "*WinForms*" --job short --inProcess`。ShortRun+400 卡：冷建约 80ms/15MB；半视口 churn 回收后约 123ms/10.3MB；视觉层 15/50 卡静态帧约 4/7ms，400 卡重绘约 108ms（1200×800）。真实 Demo 2000×1292 节点移动帧 p50 约 18ms。
- **平移 60Hz 节流的首个手势**：`_panClock` 是 `Stopwatch`，首次拖动前未启动时 `Elapsed` 恒为 0；只比较帧间隔会让首个手势全程 pending，直到 `MouseUp` 的 `FlushPan` 才跳一下。`ApplyPanThrottled` 必须先判 `!IsRunning` 并立即 `ApplyPan` + `Restart`。回归：`FirstCanvasDrag_ScrollsBeforeTheRelease`。
- **HUD 内建复制按钮**：`WorkflowInfoOverlay.CopyButton` 是 HUD 的视觉子控件（HUD 本体仍 hit-test 透明，按钮是唯一可交互区域），文本绘制右侧预留 66（`lineBounds` 的 `width - 20 - 66`）；`CopyFeedback` 供宿主写状态栏。Demo 不添加原生覆盖层；位置由 HUD 的 `MeasureOverride`/`ArrangeOverride` 决定，HUD 的实际边界/DPI 不由宿主复制常量。
- **Full/Trimmed demo 的交互对齐**：Full 的节点右键自动布局菜单走共享 `WorkflowLayoutDemo`，链接样式旋钮（厚度/悬停厚度/虚拟色/glow）由 `ApplyLinkStyles` 推到 LinkView，窗口级 Ctrl+S/O/Z/Y/Shift+P 走 `Form.ProcessCmdKey`；`RulerThickness=28`；HUD 复制是 demo-local 按钮，item template 不带剪贴板 UI。模板的 tree item 默认 `LinkContextMenu` 为空（`Src/Templates/VeloxDev.WinForms.Templates/working/content/workflow-tree-view/TemplateClass.xaml` 的 `<VisualContextMenu x:Key="LinkContextMenu" />`）；Demo 在 tree 资源里加 `VisualMenuItem`（Delete，`CommandPath="DeleteCommand"`）并通过根上的 `LinkMenuKey` 打开（`Examples/Workflow/WinForms/Demo/Views/Workflow/WorkflowSurfaceView.xaml`、Trimmed `TreeView.xaml`）。
- **流光由 demo 的 LinkView 自己驱动**：`LinkView` 静态构造函数向 `WorkflowFlowClock.RegisterDriver` 注册一个线程池 `System.Threading.Timer` 驱动（`Examples/Workflow/Common/Lib/ViewModels/Workflow/WorkflowFlowClock.cs`），按树共享 30fps；tick 投递到 UI 线程后调 `WorkflowFlowClock.Sample()`。时钟按真实时间算相位，每次绘制都会采样并把 `BandHead`/`BandIntensity` 抄到视图；拖动/平移的重绘本身就让彗星前进。流光只重画旧/新彗星尾段的包围盒，不每帧刷整面；定时帧用 `VisualHost.PaintCount`/`LastPaintWasClockDriven` 区分拖动重绘与定时重绘：上一拍是拖动重绘就让位，没有新重绘时照常推进，按住不动仍走 30fps。**不用 `Transition`**：它的 `await` 续体会把帧 Post 回 `WindowsFormsSynchronizationContext`，句柄状态变化时会在线程池上抛未处理异常；投递失败要吞掉（关闭中）。
- **拖动时每帧重画是主要成本**：`InvalidateArrange` 不失效测量；`Arrange` 在尺寸不变且子树未失效时跳过 `ArrangeOverride`，`Canvas.Left/Top` 只让父级重排，节点拖动不重排每张卡内部。节点拖动按约 60Hz 合并位移，画布平移按 60Hz 合并（`ApplyPanThrottled`）：排队的一格由一次性定时器在帧间隔到期后 `BeginInvoke(FlushPan)` 送达，指针停住也照常落地；松手 `FlushPan` 再兜一次。`OnLayoutUpdated` 只跑 `RefreshSurfaceGeometry`（`ApplyLayout` + `UpdateVisibleRegion`，读数没变就跳过），行为检查与连线样式在 `ViewPool.Changed` 后合并到一拍，不对每个视图各扫一遍整树。
- **滚动范围跟着画布走**：`PART_Canvas.Width/Height` 是 `Layout.ActualSize`；`ScrollViewer` 默认模板是 `ScrollContentPresenter` + 两条占 Auto 轨道的 `ScrollBar`，extent 由 presenter 测量内容得到。模板里的 `ScrollViewer` 显式写 `HorizontalScrollBarVisibility="Auto"`、`VerticalScrollBarVisibility="Auto"`（`ScrollViewer` 默认横向 Disabled）。拖/滚越界时 `ClampScrollOffset` 改 `PositiveOffset`/`NegativeOffset` 让画布长大，extent 随之变化；只长不回，换树重置。
- 右侧菜单：tree 根上 `LinkMenuKey="LinkContextMenu"`；**模板只声明空 `VisualContextMenu`**，Demo 在资源里加 `VisualMenuItem` 条目；`SetLinkMenuBuilder` 只用于动态/纯代码菜单（给 `ContextMenuStrip` 加项）。**不挂 `Control.ContextMenuStrip`**。

### 2.7 插槽锚点写在坐标宿主的局部坐标里

`WorkflowSlotLayoutBehavior` 在布局后遍历 `SlotNames` / `SlotEnumeratorNames`，把命名部件的中心经 `PointToSurface` / `PointFromSurface` 换算到坐标宿主（`CoordinateHostName`，默认最近的视觉 `Canvas`，再退到树根）后交给 Core `SlotLayoutPipelineCore` 写 `slot.Anchor`（locator 报 `SlotCoordinateSpace.CanvasLocal`，Core 调 `SlotAnchorFromCanvasLocal`）。适配器不直接调 `SlotAnchorFrom*` 函数。

## 三、与其它六家的刻意背离

| # | 这里的做法和其他家不一样的理由 | 依据 |
|---|---|---|
| 1 | **启用表面顺手改 Win32 窗口样式（七家里唯一）**：`Attach` 给 `VisualHost` 上 `WS_CLIPCHILDREN`、给顶层窗体上 `WS_EX_COMPOSITED` | `WorkflowSurfaceBehavior.Attach` 里 `EnsureClipChildren` / `EnsureComposited` |
| 2 | **滚轮从 `VisualHost.OnMouseWheel` 进入视觉 `PointerWheel`**：先路由 Core 再按 Ctrl 缩放 / Shift 横滚 / 默认竖滚 | `VisualHost.OnMouseWheel` → `WorkflowSurfaceBehavior.HandleWheel` |
| 3 | **Ctrl 判定是位测试**：`(modifiers & Keys.Control) != 0`，Ctrl+Shift+滚轮也缩放；单独 Shift 时横滚 | `HandleWheel` |

## 四、坑

### 4.1 部件名找不到静默跳过

`FindVisualNamed` 不抛不报；`PART_Canvas` 名字写错时表面启动但一个节点都没有。

### 4.2 控制器只认 Easel 注入的 `VisualHost`

行为挂在视觉根上，宿主由 `IVisualHostBehavior.Attach(host)` 传入；`AttachCore` 仍要求 `host is VisualHost`。没有视觉表面（未挂到 `VisualHost`）时部件、池、滚动状态都不存在，界面空着。

### 4.3 视觉子树文字必须走 `VisualText.Draw`

`TextRenderer` 直接写 HDC、不认 world transform；嵌套平移后文字画到表面原点。

### 4.4 改画布尺寸或 `Scale` 后先同步排版再读滚动上限

Easel 排版是惰性的：改完 `canvas.Width/Height`（或 `Scale` 后的 `ActualSize`）直接读 `ExtentWidth/ViewportWidth` 或写 `HorizontalOffset/VerticalOffset` 会撞上旧上限，缩放枢轴与平移被旧 extent 夹掉。凡是要读上限或写偏移之前，先 `SyncLayout`（`VisualHost.FindElementAt(-1,-1)` 触发 `EnsureLayout`）。

### 4.5 视图几何在 `VisualHost` 的 DPI 下

`VisualHost` 按 `DeviceDpi/96` 物理渲染；模型、滚动偏移、装饰偏移是逻辑 DIP。物理客户区/标尺/小地图/滚动条宽经 `DpiScale` 换算。`VisualHost.LogicalClientSize` 是除回后的逻辑尺寸。

### 4.6 鼠标捕获只由宿主释放

`SurfaceState.OnHostMouseUp` 只在本适配器启动平移时清 `VisualHost.Capture`。`VisualHost.OnMouseUp` 先触发 WinForms `MouseUp` 事件、再调 `ProcessPointerUp`；在 `MouseUp` 处理器里无条件清 Capture 会触发 `OnMouseCaptureChanged` 清掉 `_capture`，按下时捕获的元素（`ScrollBar` 等拖动控件）收不到 `Released`，停在拖动高亮。回归：`WorkflowSurfaceHeadlessTests.ScrollBarDrag_ReleasedOutsideThroughHostMouseUp_EndsTheDrag`。

## 五、InfoOverlay 的线程边界

`WorkflowInfoOverlay.CountVisible` 先对 `VisibleItems` 取 `ToArray`，Nodes/Links 计数同刻读入 `_nodeCount`/`_linkCount`，快照失败就保留旧值并在下一帧重试；模型/集合通知经 `RequestInvalidate` 回到 UI 线程（`InvokeRequired` 时 `BeginInvoke`）。判别测试 `InfoOverlayConcurrencyHeadlessTests.InfoOverlay_SurvivesVisibleItemsChangingDuringTheCountScan`。

## 六、外部参照

- 坐标与缩放数学：`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Math/WorkflowSurfaceMath.cs`（七家共用）。
- 视觉运行时：Easel 子模块的 `SubRepos/Easel/Src/Easel`；记忆见 `SubRepos/Easel/memory/modules/Easel/`。
- WPF 对照：`memory/modules/WorkflowSystem/adapters/wpf.md`。
