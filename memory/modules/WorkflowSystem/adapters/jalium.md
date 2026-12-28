# WorkflowSystem — Jalium

> **基准：WPF**：类名、附着属性名、模板形态、装配方式逐项照 WPF；只有实测走不通的地方才不同，且每处带当场量到的依据。
> 契约、七角色与注册位置见 [../extension.md](../extension.md) §3.9 / §4.3；本家用法见 `skills/veloxdev-create-workflow/references/practices/gui/jalium.md`。
> 代码在 `Src/Adapters/VeloxDev.Jalium/WorkflowSystem/AttachedBehaviors/`（视图池各层在 `ViewHosting/`）与 `Src/Templates/VeloxDev.Jalium.Templates/working/content/`（条目都是代码优先的 `.cs` 视图类；本仓库的模板与 demo 都是 `.cs` 视图类，不包含 `.jalxaml`）。
> **输入映射**：平台到标准输入的翻译在 `Src/Adapters/VeloxDev.Jalium/WorkflowSystem/Input/JaliumInputMapper.cs`；`WorkflowSurfaceBehavior` 只留原生事件、命中与手势。

---

## 〇、平台能力边界（决定了为什么模板是代码优先）

实测基于真实窗口树 + `UpdateLayout()` 逐条断言（Debug 与 `PublishTrimmed` 发布版结论一致）。

- **可用**：`UserControl` 或 `Window` 作根、`x:Class` partial；根 name scope 的 `x:Name` + `FindName`；`ItemsControl` + `ItemTemplate` 真物化容器（`ContainerFromIndex` 返回 `ContentPresenter`，容器 `DataContext` 是条目）；跨程序集自定义附着 DP（含 `{Binding}` 值）；`Style` / `Setter` / `StaticResource`；`RelativeSource Self` / `AncestorType=<框架类型>` / `AncestorLevel`（`AncestorType=UserControl` 落在最近 UserControl，`AncestorLevel=2` 够到树根）；`ElementName` / 嵌套结构体路径绑定；颜色字形与 `PathGeometry`；`PublishTrimmed`。
- **不可用/不解析**：
  - `Foreground` 不向子 `TextBlock` 继承（漏写就是白底白字，无报错）⇒ 每个 `TextBlock` 显式写。
  - `ContextMenu` 不在视觉树里、继承不到 `DataContext` ⇒ 打开前 `menu.DataContext = link`。
  - **没有 `LayoutUpdated` 事件** ⇒ 槽布局重同步靠 `Loaded` / `SizeChanged` / 模型 `PropertyChanged` + 共享批次 `Schedule`（`DispatcherPriority.Render` 排一拍）。见 §三。
  - `DataTemplate` 内部的 `x:Name` 对根 `FindName` 不可见（与 WPF 同）⇒ 枚举器走 `ItemContainerGenerator.ContainerFromIndex(i)` + 视觉树后代搜索。
  - `RelativeSource AncestorType` 只认框架类型，自定义 `clr-namespace` 类型不解析（带不带 `{x:Type}` 都不行）。
  - **绑定路径里不解析括号附加属性路径**（`(behaviors:X.Y)`，且 `(Canvas.Left)` 这条框架类型自己的也不行）⇒ 卡的是括号语法本身。
  - `Visual.TransformToAncestor(ancestor)` 返回 `Jalium.UI.Point`（元素在祖先坐标系里的原点），不是 WPF 的 `GeneralTransform` ⇒ 要控件中心在画布上的位置，用 `TransformToVisual(ancestor).Transform(center)`（组合 Viewbox 缩放与节点 `CanvasTransform`）；`TransformToAncestor` 只给原点、半个尺寸不会跟着 Viewbox 缩放。

「Custom `AncestorType` 不解析」+「括号附加属性路径不解析」合起来毙掉了 WPF 那句「节点模板隔着 DataTemplate 读表面变换」：画布变换必须由表面代码推给池化视图（§2.4）。

---

## 一、这家实现的角色

| 角色 | 落点 | 形态 |
|---|---|---|
| 表面 | `WorkflowSurfaceBehavior` | `static` + 一组附着属性，按 `FindName` 解析模板声明部件 |
| 插槽 | `WorkflowSlotLayoutBehavior` | `static` + 附着属性；平台定位 + 交给 Core `SlotLayoutPipelineCore` 写 `slot.Anchor` |
| 节点拖拽 | `WorkflowNodeDragBehavior` | `static` + `IsEnabled` / `CoordinateHostName` / `CoordinateHostType` |
| 连线手势 | `WorkflowSlotConnectionBehavior` | `static` + `IsEnabled` |
| 模型事件 | `WorkflowEvents` | `static` + `Node` / `Slot` / `Tree` 三个 sink 附着属性 |
| 连线自盒化 | `WorkflowLinkBounds` | `static` 助手（**唯一刻意背离**，§2.1） |
| 小地图 | `WorkflowMinimapOverlay` | `FrameworkElement` + DP；`ScrollViewerName` 由模板给；绘制/交互经 Core `MinimapPipeline` |
| 视图池 | `ViewPool`（挂点）+ `ViewHosting/` 各层 | 挂点建 `ViewSourcePipeline`（Core 泛型组合根）；`ViewFactory` 走选择器 → 资源回退 + `DataTemplate.LoadContent()`，层拆分见 [../view-hosting.md](../view-hosting.md) |

**网格装饰器不在这里**：归模板（`workflow-grid-decorator`，`sealed class : Grid, IWorkflowGridDecorator`），适配器只留接口；与 WPF / Avalonia / WinUI / MAUI / WinForms 一致，Razor 是自制装饰器放进适配器的例外。刻度层 `Name = "PART_RulerOverlay"`；Jalium 的 `ScrollViewer` 没有模板根（视觉子级只有内容和两根 `ScrollBar`），`EnsureRulerOverlayHosted` 先走 `TryHostRulerOverlay`；失败走 `TryHostRulerOverlayInsideContent` 把刻度层放进 `ScrollViewer.Content` 的包装 Grid、按 `ScrollViewer` 尺寸排布并随滚动偏移反向平移；此时把 `ScrollViewer.IsOverlayScrollBarEnabled` 置为 true，让内容铺满整幅视口、覆盖式滚动条画在内容之上，避免滚动条收起成细线后刻度带在槽里缺一块。都失败时裁剪刻度层兜底；无约定名刻度层时不裁剪装饰器（会连带剪掉内部 ScrollViewer 的滚动条）。

---

## 二、平台硬限制与由此产生的做法

### 2.1 渲染器按 `RenderSize` 盒裁剪子元素，不按内容判交 —— 连线视图必须自盒化

`Visual.ShouldRenderChild(DrawingContext, UIElement, Point)` 是 `Private, Static, HideBySig`（反射可证）：拿子元素 `RenderSize` 做盒（只有 `Effect` 的 `EffectPadding` 会扩大），再经 `MapChildBoundsToCurrentDrawingSpace` → `Rect.IntersectsWith`。**内容画到盒子外面的部分被整块丢掉，且不报错**。自绘元素想画到哪里，就必须先把自己的盒挪/撑到那里。两个落点：

- **连线视图**：`WorkflowLinkBounds.Apply(view, points, out originX, out originY)`（`WorkflowLinkBounds.cs`）在每次端点折叠/移动后，把元素自身 `Canvas.SetLeft/Top` 与 `Width/Height` 设成这条线自己的 canvas-local 包围盒（`BoxPad = 6` 外扩）；调用方是模板产物 `workflow-link-view/TemplateClass.cs` 的 `Refresh()`（四个控制点一起进盒），随后 `UpdateGeometry()` 把每个点减去助手交回的原点 —— 定位与烘焙相消，视觉输出与画在 (0,0) 等价。助手 `<remarks>` 写明根因：「renderer culls a child entirely when its layout box misses the viewport clip and never looks at the drawn content」。删掉或滞后一帧，盒子陈旧，线会在深缩放下静默消失。这是「深缩放连线消失」谱系在 Jalium 的一环，与 Core 负侧 cover 无关。
- **节点视图**：定位由模板自己的 `NodeView` 写 —— `DataContextChanged` 与模型 `PropertyChanged` 里设 `Width` / `Height` / `Canvas.SetLeft/Top` / `Panel.SetZIndex`（`workflow-node-view/TemplateClass.cs` 的 `ApplyGeometry`）；没有绑定，也没有对应的适配器类型。

**拖拽预览跳过**：模板 `Refresh()` 用 `IsVirtual || IsVirtualLink(link)`，`IsVirtualLink(link) => link.Sender.Parent is null && link.Receiver.Parent is null`（`workflow-link-view/TemplateClass.cs`）；两端都还没落到卡片上的占位槽才跳过，脱了插槽的真实连线照样渲染。模板与 demo `LinkView` 都有 `IsVirtual` DP（模板绑定用）；没有 `IsDragPreview` / `PortCenter`。连线端点在 `Refresh` 里从 `Sender.Anchor` / `Receiver.Anchor` 同步，`slot.Anchor` 是量测结果（§2.3），不从模型几何反查端口中心。

### 2.2 标记与代码都走名字作用域

适配器包只依赖 `Jalium.UI.Controls`，`.jalxaml` 工具链来自消费方自己引用的 `Jalium.UI.Desktop` / `Jalium.UI.Build`。`FrameworkElement.FindName` 在模板 name scope 里按 `x:Name` 正常工作。**item template 是代码优先**：`Name` 赋值本身不进 namescope，视图类必须 `NameScope.SetNameScope` + `RegisterName` 后，表面与槽布局行为才能按名字取到部件（`workflow-node-view/TemplateClass.cs`、`workflow-tree-view/TemplateClass.cs`）。

两条边界见 §〇：`DataTemplate` 内部 `x:Name` 对根 `FindName` 不可见；`RelativeSource AncestorType` 只认框架类型、绑定路径不解析括号附加属性路径。

### 2.3 端口位置由槽控件实测写回

`WorkflowSlotLayoutBehavior` 按 `SlotNames` / `SlotEnumeratorNames` 找模板里的槽控件，从控件 `DataContext` 取槽 VM，量中心，经 Core `SlotLayoutPipelineCore` 写回 `slot.Anchor` —— 端口命中与连线端点的唯一来源。不在 `node.Slots` 上枚举（卡片显示哪些槽是卡片的事）。

- **坐标系**：世界位移发布在宿主附着属性上、由表面推给池化视图的 `RenderTransform`（§2.4），位移在坐标宿主之内；`JaliumSlotPartLocator.CoordinateSpace` 报 `SlotCoordinateSpace.ScrollSpace`（`TransformToVisual` 到画布得「world + ActualOffset」），Core 调 `WorkflowSurfaceMath.SlotAnchorFromVisualCenter` 减去 `ActualOffset`。
- **测量中心**：`WorkflowSlotLayoutBehavior.cs` 的 `JaliumSlotPart.MeasureCenter` 用 `TransformToVisual(coordinateHost).Transform(localCenter)`；只用 `TransformToAncestor` 会给原点，半个尺寸在 Viewbox 缩放下不成立。
- **缩放提交时的时序**：`NotifyZoomCommitted` 在调用方 `UpdateLayout()` 之后同步 `SyncNow` 重测所有节点，再在 Render 优先级给连线视图补一次重绘；把测量排队到 Render 批次会让节点先动、连线晚一拍 —— 缩放中端点抖动。

### 2.4 画布变换：附着属性发出去，模板推给子视图

世界位移作为附着属性 `WorkflowSurfaceBehavior.CanvasTransform` 发布在宿主上。本家绑定读不到括号路径（§〇），模板改为代码分发：

- **树视图**（`workflow-tree-view/TemplateClass.cs`）把那个附着属性用一个 CLR 属性再暴露一次（`public static readonly DependencyProperty CanvasTransformProperty = WorkflowSurfaceBehavior.CanvasTransformProperty; public Transform? CanvasTransform => GetValue(CanvasTransformProperty) as Transform;`）。`OnPropertyChanged` 在 `CanvasTransformProperty` 变化时遍历 `Canvas.Children`，把同一个 `Transform` 赋给每个池化视图的 `RenderTransform`（`PushCanvasTransform`）。node / link 视图在 `DataContextChanged` / `Loaded` 时沿视觉树找祖先 `UserControl` 并读它（`ApplyCanvasTransform`），给变换变化之后才物化的视图补一次初值。同一个 DP 对象、同一个值、同一种通知，不走绑定。
- ⚠ **位移不能写在画布自己身上** —— 那样位移落在坐标宿主之上，逼着槽锚点用一个别家都不用的 `SlotAnchorFromCanvasLocal`（本家仍走 `ScrollSpace`）。

### 2.4.2 连线视图的 NaN 守卫

模板的连线视图不靠 XAML 绑定端点：`TemplateClass.cs` 的 `SyncEndpoints` 直接把 `Sender/Receiver.Anchor` 写进 `StartLeft` 等 DP，且订 `ISlotComponent` / 节点 / link 的 `PropertyChanged` 调 `Refresh`。仍要多一道守卫：

- **占位槽的锚点默认 `new(NaN, NaN, 0)`**，NaN 进盒子后渲染器会抛 `ArgumentException: Width and Height cannot be negative`（实测：不加守卫时应用直接退出）。`Refresh` 在算盒子之前用 `double.IsNaN(...)` 挡一道。
- DP 默认值是 0，与「还没送到」无法区分 ⇒ 「不画」靠模型 `IsVisible && IsRenderReady()` 守卫，几何用 DP；两道守卫要一起在。

**盒子在属性变更期摆，不在 `OnRender` 里摆**（渲染器按盒裁剪，§2.1）：DP 一变就重算几何并挪盒子，`OnRender` 只负责画。盒子要盖住四个控制点（曲线凸包），只盖两端点会把鼓出去的那段静默切掉。

### 2.4.3 两个相位的坑：按下要挂具名按下源、收尾要排在别的处理器之后

1. **按下的一切挂在具名按下源上**（`PointerPressSource.PreviewMouseDown` → `WorkflowSurfaceBehavior.OnPointerPressSourceDown`）。**宿主收不到的是「按下」，不是「一切」**：实测宿主 `PreviewMouseDown`（隧道，含 `handledEventsToo: true`）与冒泡 `MouseDown` 整场不触发，而同处注册的 `PreviewMouseMove` 照常触发 ⇒ 断在 Jalium 侧按下这条路径怎么搭，不是相位也不是 `Handled`。别再把按下路由挂回宿主（`WorkflowSurfaceBehavior.Attach` 注释）。
   ⚠ 这条相位结论只对「按下」成立：普通滚轮挂在**宿主预览相**（`Mouse.PreviewMouseWheelEvent`，`HookWheel`；处理器 `OnMouseWheel` 让开 Ctrl 支），实测收得到（三格三行）；改挂冒泡相（`Mouse.MouseWheelEvent`）也收到 2/2，但位置与目标取在滚动容器滚过之后；留在预览相。Ctrl+滚轮缩放挂 `ScrollViewer.PreviewMouseWheel`（`HookZoom`，只在 `ZoomEnabled` 时挂）。
   按下源比节点卡更浅、在隧道里更早跑，但不保证顺序；两边都防御：表面状态 `SurfaceState.RoutedPress` 存按下的事件对象本身（一次物理按下全程同一个 args 实例），表面与组件各自路由前比一次，谁都只路由一遍。
   **组件（`WorkflowNodeDragBehavior` / `WorkflowSlotConnectionBehavior`）订隧道相 `PreviewMouseDown`**，不能订 `PreviewMouseLeftButtonDown` —— 后者是隧道相翻译出来的 Direct 事件、args 另建一份（`UIElement.ReRaiseButtonEvent`），拿它就无法和按下源对是不是同一笔。`RouteComponentPress`（`WorkflowSurfaceBehavior.cs`）是组件交回按下、换回句柄的唯一入口（组件订 `PreviewMouseDown` 要自己判 `e.ChangedButton`）。
2. **兜底收虚拟连线不能无条件排在预览相**。宿主预览处理器早于槽自己的预览处理器，无条件 `ResetVirtualLinkCommand` 会在槽完成连接之前把橡皮筋收掉 —— 所有连线都连不成，表面一切正常（菜单能弹、端口能按）。只在松手没落到端口上时兜底；落到端口上的三种出口（连成 / 松回自己 / 落在接不了的口）由槽自己收尾。

两条都静默：没有异常、没有日志。

### 2.5 缩放/滚动的时序：`ScrollTo` 不保证同步落地，`ScrollChanged` 不可靠

- `SurfaceState.ZoomPin` + `ZoomPinLifetimeMs = 250` + `ZoomPinTimer`（`ArmZoomPin` / `ExpireZoomPin` / `UpdateViewport`）：提交缩放目标后记录 `(目标 X/Y, 提交时 viewer 的 Base X/Y, Ticks)` 并起 250ms 一次性的 `DispatcherTimer`；在此之前 `UpdateViewport(state)` 按来源判：
  - viewer 已到目标（±0.5）或超过 250ms → 清 pin，正常写回；
  - viewer 仍停在提交前的 Base（±0.5）→ 只能是缩放那次 `ScrollTo` 的陈旧回声，压住它，照写提交后的目标（防止陈旧窗口覆写 `Helper.Viewport`、下一次 `Virtualize` 把刚物化的连线裁掉）；
  - viewer 已离开 Base（滚轮 / 平移 / 小地图把它滚走）→ 清 pin，写真实位置。
  `OnMouseWheel` 进门也先 `state.ZoomPin = null`（用户主动滚动优先于陈旧回声）。`ExpireZoomPin` 到期即清 pin 并按真实位置重写视口 + overlay，不等下一次事件。
- **兜底**：`UpdateViewport(SurfaceState, …)` 里视口未测量时（`vw<=0`）退回整块画布；不然首次 `Virtualize` 在 0 尺寸视口空转，初始节点/连线全不出现。
- **宿主零调用者**：`NotifyZoomCommitted` 由表面内部在缩放提交后自己调（`OnZoomPreviewMouseWheel` 两支），demo 宿主一处都不调。

⇒ 这家「链接在深缩放下闪没」有两个独立成因：表面侧的视口竞态（本节，`ZoomPin`）与渲染侧的盒裁剪（§2.1，自盒化）；修一个不会修好另一个。

### 2.5.1 视口写回与恢复

- **无头夹具**必须像 Avalonia/WPF 那样显式把 `CanvasLayout.OriginSize` 设成场景尺寸（三家都测 8000×6000）；默认 1920×1080 会被表面撑成 2000×2000，远节点在 6000 处，小地图拖拽与 `Locate` 断言对不上（`Src/Test/Functional/Headless/VeloxDev.Jalium.Headless.Tests/Infrastructure/JaliumHeadlessSurface.cs`）。
- **写回**：`ScrollChanged` → `Refresh` → `UpdateViewport(state, h, v)`，其中 `SetVirtualizeInset`、`helper.Viewport`、`layout.ViewportOffset` 三者同源于一次 `WorkflowSurfaceMath.ViewportOffsetFromScroll(h, v, layout)`（世界坐标，单一换算点）。视口未测量（`<= 0`）时刻意不写回（写进去是假的 `(0,0)`，会被当成存档），只做 `SetVirtualizeInset` 与整块画布的 `Helper.Viewport`。
- **恢复**：`SurfaceViewportRestoreCore`（`state.Restore`，`JaliumViewportRestoreHost` 实现 `ISurfaceViewportRestoreHost`：`HorizontalMaximum/VerticalMaximum` 取 `ScrollableWidth/Height`，`ApplyOffset` 调 `ScrollToHorizontalOffset/ScrollToVerticalOffset`，`DeferRestore` 用 `Dispatcher.BeginInvoke(DispatcherPriority.Loaded, …)`）。`Refresh` 与 `BindTree` 两处都先 `CaptureViewportRestore`（`state.Restore.Capture(viewModel)`，按树去重与 `HasViewportRestore` 判据在 Core），再 `UpdateViewport`，最后 `QueueViewportRestore`；`BindTree` 在 `OnLoaded` 里比 `Refresh` 先跑，漏掉它会先写回把存档冲掉。恢复落地后再补一次 `UpdateViewport` + `UpdateOverlays`。
- **与 `ZoomPin` 不打架**：单参数 `UpdateViewport(state)` 在 pin 守卫处处理（陈旧 `ScrollChanged` 到不了会写回的重载），pin 期间走 `UpdateViewport(state, pin.X, pin.Y)`。
- 实测：滚三格 `ViewportOffset` 走 `(0,0)→(0,48)→(0,96)→(0,144)`；临时种 `ViewportOffset = (300,200)` 后捕获记 `has=True`、启动停在 `300,200`（13 秒后仍稳定）。启动瞬间先写一次 `(0,0)`、再被队列里的恢复盖掉（另外六家同形）。
- 适配器不做「没存档就居中」，居中是宿主的 UX 决定（[../extension.md](../extension.md) §3.9-10）。

### 2.5.3 滚轮：挂点 + 闸门 + 默认滚复用平移

- **挂点是画布冒泡相 + `handledEventsToo`**（`canvas.AddHandler(Mouse.MouseWheelEvent, handler, true)`，挂/摘共用 `state.MouseWheelHandler`）。画布在 `ScrollContentPresenter` 之前，冒泡相里 `Handled` 挡得住；不挂宿主隧道相（在隧道里置 `Handled` 会把整个冒泡相抹掉，卡片内层 `ScrollViewer` 就一次都滚不到）。实测：`sender=Canvas` 恒成立；没有双重滚动；Ctrl+滚轮缩放不受影响（同一笔 Ctrl 滚轮没有 `ScrollBy` trace，两支不重叠）。`OnMouseWheel` 入口先判 Ctrl 让开，再判内层闸门（`InnerScrollViewerHasRoom`，按原始 `Delta` 判、到边返回 false，内层有余量就 return 不置 `Handled`，让原生滚动链自己走），余下路由 + `e.Handled = true`，没人 `PreventDefault` 就 `Scroller.ScrollBy(0, e.Delta / 120d)`。本家 `MouseWheelEventArgs` 只有纵轴 `Delta`（没有 `DeltaX`），横轴恒 0。
- **「谁滚的」**：闸门 `ROUTE` 之后每一格都有 `ScrollBy` ⇒ 外层画布滚动都由适配器执行，平台链一次没参与（`Handled` 在画布处挡住 `ScrollContentPresenter`）。
- **边缘**：到边后画布 `1920×1080 → 1920×1242`（+162 = `DefaultPanExtendRatio` 0.15 × 1080），视口 `0,162`、视口(世界) `0,0`（指针底下世界点不动）；负向与正向边都能撑。
- **闸门的 `ROOM` 分支**：Trimmed demo 是 `Viewbox`+`Grid`，完整版走 `NodeEditorSurface`、根本不用适配器表面；另用注入的内层 `ScrollViewer` 验（与 Razor 同法、同一路径）：「不误伤」那半是指针压 NodeView 卡上滚一格画布照常 `0→48`；内层 `vOff 0→48→96→144→192→224(=vMax)` 时 HUD 视口(画布) 恒 `0,0`，第 6 格（内层到边）⇒ `ROUTE` ⇒ 画布 `0→48`。
- **深缩放的「连线瞬时闪没」**：用 `VisibleItems.CollectionChanged` trace 连续 26 格 Ctrl+滚轮缩到 `Scale 0.10`，期间 trace 一行未增（恒 3 节点 / 2 连线）；大幅平移做灵敏度对照立刻出现 `nodes=3→2→1→0` 离开序列。该数据规模下可见集在缩放中本就未变，只证明「本数据下无闪没」。
- **单轴写入**：与 Avalonia 同 —— 契约一致性已验证、无可区分 A/B（另一轴在 `[0,max]` 内时新旧数值相同）。

### 2.6 其余平台面的事实

- `WorkflowMinimapOverlay : FrameworkElement, IWorkflowMinimapOverlay`，`RulerBand => 0`（它不是标尺，虚拟化 inset 为 0）；导航经 Core `MinimapPipeline`，`OnMiniMouseDown` 只把指针喂给 `pipeline.PointerPressed()`（单击即居中，不是拖才动，与 WPF 同款，不是背离）。
- `WorkflowMinimapOverlay.ScrollViewer` 仍是普通属性，但适配器里有赋值者：`ScrollViewerName` DP + `ResolveScrollViewer()`（`FindName(name) is ScrollViewer viewer`）⇒ 模板写 `ScrollViewerName="PART_ScrollViewer"`（`workflow-tree-view/TemplateClass.cs` 的 `MinimapOverlay` 元素）就接上；非 Trimmed demo 仍走 `Minimap(viewer)` 构造器。
- **小地图内容（节点缩略框 + 包围盒）由 Core `MinimapPipelineCore` 缓存**（`Src/Core/VeloxDev.Core/WorkflowSystem/Minimap/MinimapPipelineCore.Generic.cs` 的 `DrawContext` / `ContentBounds` / `ViewportBounds`、`IsDirty` / `Refresh` / `Invalidate`）：`Refresh` 只在 dirty 时重跑 `BuildDrawContext`（遍历 `tree.Nodes` 读 `node.Anchor`/`Size`，并订每个节点的 `Anchor`/`Size` 与每条 link 两端槽的 `Anchor`）。Jalium 侧 `WorkflowMinimapOverlay.MarkDirty` 只把 `InvalidateVisual` 排到 UI 线程；`OnVisualChanged` 对每个视觉 DP 调 `pipeline.Invalidate()`，滚动/内容偏移 DP 的 `OnOffsetChanged` 调 `pipeline.InvalidateViewport()`，surface 经 `SurfaceMetricsPush.PushMinimap` 推来的指标也在其中。
- 节点的 `Anchor`/`Size` 是「原值 ÷ `Layout.Scale`」的折叠值（`Src/Core/VeloxDev.Core/WorkflowSystem/Templates/ViewModels/NodeDefaultViewModel.cs` 的 `Anchor` / `Size` getter）；缩放变化由 `WorkflowNodeScaleTracker` 转成这两个属性的 `PropertyChanged`（同文件 `_scaleTracker` / `OnScaleDirty`）；`MinimapPipelineCore` 订这两个属性并置脏重算。
- `WorldPoint`（`WorkflowSurfaceBehavior.cs`）用 `e.GetPosition(state.Canvas)` 再减 `ActualOffset`；若滚动发生在 `Canvas` 之下（画布被外层滚动），world 点会偏，需改用装饰器 `ScrollOffset`/`ContentOffset` 换算。

---

## 三、与 WPF 的差异

| 差异 | 依据 |
|---|---|
| **有 `WorkflowLinkBounds`** | 渲染器按 `RenderSize` 盒裁剪子元素、内容画到盒外静默丢弃（§2.1 的 IL 级依据）。WPF 让连线视图铺满整块画布即可，本家那样做会在缩放里陈盒掉整层线 |
| **槽再同步靠 `Loaded`/`SizeChanged`/`DataContextChanged`/模型变更 + 共享批次 `Schedule`（`DispatcherPriority.Render` 排一拍）** | 本家没有 `LayoutUpdated` 事件（反射清点，一个都没有） |

这两条是「WPF 那么做在本家跑不起来」，不是「本家想不一样」。

---

## 四、坑（带依据）

0. **`PropertyChanged` 的 `sender` 是模型，不是宿主控件。** `WorkflowSlotLayoutBehavior` 的模型变更回调若写成 `sender is not FrameworkElement control`（sender 是模型）会每次第一行返回；后果是节点移动后槽锚点从不重测，连线整条冻在拖动前的几何上，日志一个错都没有。模型 → 宿主的回指靠自己存（`ConditionalWeakTable<INotifyPropertyChanged, FrameworkElement>` 的 `s_owners`）。
1. **重做连线视图时最容易漏掉自盒化**：盒子必须每次端点折叠/移动都同步 `Canvas.SetLeft/Top` + `Width/Height` —— 调 `WorkflowLinkBounds.Apply`，且把几何减掉它交回的 `originX/originY` 再画（`workflow-link-view/TemplateClass.cs` 的 `UpdateGeometry()`）。漏任一半 = 深缩放静默消失或整条线画歪（依据：`WorkflowLinkBounds.cs` 的 `<remarks>` 与 §2.1 的 IL 判定链）。
2. **拖拽预览的跳过条件是 `IsVirtualLink(link) => link.Sender.Parent is null && link.Receiver.Parent is null`**（`workflow-link-view/TemplateClass.cs` 的 `IsVirtualLink`），并把 `CanRender` / `link.IsVisible` / `link.IsRenderReady()` 与 `_hasBounds` 的检查都留下（`Refresh()`、`OnRender`）。判据要点是「两端都还没落到卡片上」，脱了插槽的真实连线照样渲染。
3. **模板解析失败是「按类型记一次不支持」，不是抛异常。** `ViewPool` 只要 `ItemsSource` 非空就建 `ViewSourcePipeline`（`TemplateSelector` 可以为空，为空时 `ViewFactory` 直接走资源回退）。`ViewFactory.FindTemplate` 顺序：选择器 → 沿视觉树上溯 `Resources`（按 `DataType` 比）→ `Application.Resources`；三处都落空时 `CreateView` 返回 `null`，Core 池把它记进 `unsupportedTypes` 后静默跳过该运行时类型（`ViewPoolCore.Materialize`）⇒ 什么都不显示且无异常。诊断顺序：先确认 tree 代码执行了 `ViewPool.SetTemplateSelector`、`Resources[WorkflowSurfaceBehavior.TemplateSelectorKey] = selector`、`ViewPool.SetItemsSource`（`workflow-tree-view/TemplateClass.cs`），再确认选择器覆盖了该 ViewModel 类型。
4. **视图池按具体类型分桶，批大小归 Core 自适应策略。** Core 池回收桶用 `item.GetType()` 作键 ⇒ 两种 ViewModel 类型即使视图相同也各建一份；active 表与 pending 集按引用身份比较（`ViewReferenceComparer`）。默认 `AdaptiveViewPoolPolicy`（起始 64 个 / 8ms，收敛到 8/12/16ms 预算）；`Replace` 由 Core 处理（`Remove` + `Add`）。`ViewPool` 在面板 `Unloaded` 时 `Dispose` system，并监听 `Loaded` 重建（同一棵树重新挂回时 `ItemsSource` 同值不触发 DP 回调，画布会永久空白）。
5. **池化回收时 `Deactivate` 对视觉树里每个 `ItemsControl` 先 `BindingOperations.ClearBinding(ItemsSource)` 再置 `ItemsSource = null`，`Activate` 先按保存的 `BindingBase` 重建、`DataContext = item`、再恢复显示**（`ViewHosting/ViewContainer.cs` 的 `Deactivate` / `Activate` / `ReleaseItems` / `RestoreItems`；`Detach` 不摘树，只有 `Destroy` 从 `Children` 移除）。Jalium 的 `ClearValue` 和直接赋 null 都保留绑定表达式，`DataContext` 一变集合又推回来；只清 `DataContext` 时 20 个池化视图在模型存活下回收 0/20，按上述顺序回收 20/20。`JaliumSlotMeasurementHost` 只持 `WeakReference<FrameworkElement>` 与 `Dispatcher`，`WorkflowLayoutBatch` 缓存的 `Post` 委托不捕获视图。⇒ 视图里读 `DataContext` 的代码在池化回收后会看到 `null`，`DataContext is not null` 不代表已初始化；取模型靠 `DataContextChanged`（连线模板的 `OnDataContextChanged` 与 `Rebind` 里的 `DataContext as ILinkComponent`；槽/节点侧由 `WorkflowSlotLayoutBehavior.OnDataContextChanged` 重接）。
6. **哪些插槽显示由卡片刻画决定，命中与端点由适配器量测决定。** `WorkflowSlotLayoutBehavior` 不反射读模型：按 `SlotNames` / `SlotEnumeratorNames` 找具名控件（`FindName`），从控件 `DataContext` 取槽，量测后经 Core 流水线写回。⚠ 但 Core 的 `SlotLayoutPipelineCore.BuildWatchedPropertyNames` 硬编码了几个 watch 的属性名（`Anchor`、`Size` + 配置名 + `InputSlot`/`OutputSlot`/`OutputSlots`）—— 改节点 view-model 上这几个属性名会让重测静默丢失对应触发。`DrawCard` / `WorkflowPortGeometry` 不存在。
7. **csproj 的独有设定会咬人**（详见 `memory/modules/TransitionSystem/adapters/jalium.md` §2.6）：单目标 `net10.0` 无平台后缀（`Src/Adapters/VeloxDev.Jalium/VeloxDev.Jalium.csproj` 的 `TargetFramework`）⇒ 只能引用 `Jalium.UI.Controls` 这个平台中性包；`NoWarn` 是 `1573;1591` —— 1591 关「公开成员缺 XML 注释」、1573 关「参数缺 `<param>` 标签」，与平台包或 DP 拆箱无关（模板与适配器里值类型 DP 包装走泛型 `Read<T>`，不产生值类型拆箱告警）。

### 4.x 连线右键菜单：条目归模板资源，订阅/定位/开合归表面行为

- **条目由宿主的标记/代码声明。** tree-view 模板在 `UserControl.Resources` 里放一个 `<ContextMenu x:Key="LinkContextMenu">`（`workflow-tree-view/TemplateClass.cs` 的 `Resources["LinkContextMenu"] = new ContextMenu()`；demo 往里加一条 `Delete`），表面用附着属性 `LinkMenuKey="LinkContextMenu"` 按 key 取（`WorkflowSurfaceBehavior.cs` 的 `LinkMenuKeyProperty`；`OnLinkPointerPressed` 里的 `host.FindResource(menuKey)`）。存 key 而不是菜单对象：附着属性挂在表面自己的根上，`{StaticResource}` 会在定义它的字典之前求值。
- **订阅/定位/开合都在表面行为里。** `OnLinkPointerPressed` 挂在 Core 的 `Input.PointerPressed` 上，判右键 + 连线命中后：打开前 `menu.DataContext = link`（菜单不在视觉树、继承不到宿主 `DataContext`），先置 `input.IsSuspended = true`，再 `menu.Open(ToMenuPosition(host, e.Position))`；`menu.Closed`（`OnLinkMenuClosed`）里放开挂起并清状态。菜单处理器按菜单实例只挂一次；换树/拆表面时一并退订；不复订则复用的 `ContextMenu` 会留住上一棵树的闭包。
- **定位链**：`e.Position`（表面局部）→ `host.PointToScreen`（物理像素）→ **`root.PointFromScreen(...)`（根视觉局部）** → `menu.Open(...)`（`ToMenuPosition`）。最后一步不能省：`ContextMenu.Open` 把点直接写进 `Popup.HorizontalOffset/VerticalOffset`，而 `Popup` 按根视觉/窗口客户区解释它们；直接喂 `PointToScreen` 的结果，菜单整体偏移一个窗口原点。
- **线被别处删掉（Agent / Undo / …）时收菜单**：树 helper 在开着的菜单指着的那条线离开 `tree.Links` 时发 `LinkRemoved`（Core `Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Components/Helpers/ITreeHelper.cs` 的 `LinkRemoved`、`Templates/Helpers/TreeHelper.Generic.cs` 的 `LinkRemoved`）；表面只认自己这份菜单指着的那条（`ReferenceEquals(state.MenuLink, link)` → `state.LinkMenu?.Close()`：`WorkflowSurfaceBehavior.cs` 的 `OnLinkRemoved`），收起后照常报 `Closed`、挂起随之放开。平台不记任何账。
- Jalium 的 `MenuItem` 不会自己关菜单 —— 条目点完要显式 `menu.Close()` 再执行命令。模板产出的 `ContextMenu` 是空的（`workflow-tree-view/TemplateClass.cs` 的 `Resources["LinkContextMenu"]`），demo 往里放 `<MenuItem Header="Delete" Command="{Binding DeleteCommand}" />`（`Examples/Workflow/Jalium Trimmed/Demo/Views/Workflow/TreeView.cs` 的 `CreateLinkMenu`）；`DataContext` 由表面设成那条线，`{Binding DeleteCommand}` 解析得到。挂起由 Core 承担：`WorkflowInput.ApplyDefault` 在 `IsSuspended` 时直接返回（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Events/WorkflowInput.cs` 的 `ApplyDefault`）。完整 demo 的 `MouseLeave` 只清端口悬停 + 转发，收菜单走它自己那套（`NodeEditorSurface.cs`），与适配器无关。

### 4.y 裁剪：`ItemsPanelTemplate` 的 `VirtualizingStackPanel`

- 模板用 `ItemsPanelTemplate.SetVisualTree(() => new VirtualizingStackPanel())` 指定面板；裁剪分析报 IL2111（setter）与 IL2110（`_panelType` 字段）。生成视图类带 `[UnconditionalSuppressMessage("Trimming","IL2111")]` 与 `IL2110`，构造函数带 `[DynamicDependency(PublicParameterlessConstructor, typeof(VirtualizingStackPanel))]`（demo `Views/Workflow/NodeView.cs`、模板 `content/workflow-node-view/TemplateClass.cs`）。
- demo 的 `ILLink.Descriptors.xml` 用 `preserve="all"` 保留 `NodeViewModel` 与 `TreeView` 的 public 成员；`preserve="public"` 不是 ILLink 合法值。模板包不随包发 descriptor，消费者若裁剪需自行保留自己的 `Name` / `CanvasTransform`。

---

## 五、非 Trimmed demo 的落点

**`Examples/Workflow/Jalium/` 与适配器的耦合面只有小地图一个类**：它只派生适配器的一个类型（`Views/Workflow/Minimap.cs` 的 `Minimap : WorkflowMinimapOverlay`）；`NodeEditorSurface`（`Canvas, IWorkflowSurfaceNavigator, ISurfaceScrollHost`，`AttachInteraction` 把 `WorkflowInput.ScrollHost` 指向自身供组选越界管线使用）/ `NodeViewBase` / `NodePorts` / `PortGlyph` / `NodeChrome` 都是它自己的自绘代码。

## 六、这份文件没写的东西

- 适配器的成员列表、继承树、文件清单 —— IDE 里一按就有。
- 契约本身（七角色职责、绑定挂在哪、`Viewport` 谁写、渲染就绪门、滚轮方向、缩放提交顺序、注册位置表、模板约定）—— 在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 与 `skills/veloxdev-create-workflow/references/practices/new-adapter.md`。
- 这家怎么用（模板包怎么生成、demo 怎么跑、七个 GUI 页面对照）—— `skills/veloxdev-create-workflow/references/practices/gui/jalium.md` 与 `references/practices/view-layer.md`。
- 其余六家的差异 —— 同目录另外六份。

## 七、slot 测量的投递结果

`WorkflowSlotLayoutBehavior` 的 `JaliumSlotMeasurementHost.Post` 先看 `dispatcher.HasShutdownStarted`，再捕 `BeginInvoke` 的 `InvalidOperationException`，失败返回 false；UI 线程回调里若 owner 仍有 `IsLoaded` 先 `UpdateLayout()`（池化视图复用时，测量排在布局帧之前会读到上一张卡的 `VisualBounds`）再 `flush()`；Core `WorkflowLayoutBatch.scheduled` 据此复位，不会永久闩住（`SlotMeasurementHostConcurrencyHeadlessTests.MeasurementHost_PostReturnsFalseWhenTheDispatcherIsShutDown`）。
