# WorkflowSystem — WPF

> 契约、七角色共性、注册位置与联动清单见 [../extension.md](../extension.md) §3.9 / §4.3；连接/视图层逐角色做法见 `skills/veloxdev-create-workflow/references/practices/view-layer.md` 与本家 `references/practices/gui/wpf.md`。连线交互规则见 [../architecture.md](../architecture.md) §3.6。
> 代码在 `Src/Adapters/VeloxDev.WPF/WorkflowSystem/AttachedBehaviors/`；下文裸文件名都相对这里，引用别处写全路径。
> **输入映射**：平台到标准输入的翻译在 `Src/Adapters/VeloxDev.WPF/WorkflowSystem/Input/WpfInputMapper.cs`；`WorkflowSurfaceBehavior` 只留原生事件、命中与手势。

---

## 一、七个视图角色

| 角色 | 这家的实现 | 要点 |
|---|---|---|
| 画布宿主 | `WorkflowSurfaceBehavior` | 附着属性入口，持有 `SurfaceState` |
| 画布变换 | `WorkflowCanvasTransformBehavior` | 只是值载体（见 §三·6） |
| 视图池 | `ViewPool` + `ViewSourcePipeline`（`WorkflowSystem/ViewHosting/`） | 挂点在 XAML 上要能写；池、分批、复用归 Core，见 [../view-hosting.md](../view-hosting.md) |
| 节点拖拽 | `WorkflowNodeDragBehavior` | |
| 插槽连接 | `WorkflowSlotConnectionBehavior` | 只做两阶段命令派发 |
| 插槽布局 | `WorkflowSlotLayoutBehavior` | 平台定位 + 交给 Core `SlotLayoutPipelineCore` |
| 网格装饰器 / 小地图 | 小地图 `WorkflowMinimapOverlay`；装饰器由模板/demo 提供，被 cast 成 `IWorkflowGridDecorator`（`WorkflowSurfaceBehavior.UpdateGridDecorator`） | |

**视图池平台层**（`WorkflowSystem/ViewHosting/`）：`ViewFactory` 按选择器 → 可视树 `Resources` → `Application.Resources`，`LoadContent()`，按运行时类型缓存；`ViewContainer` 回收时 `Visibility.Collapsed` + `DataContext = null`，视图留在 `panel.Children`；`ViewArranger` / `ViewMeasureHost` 为 no-op（模板绑 `Canvas.Left/Top/Width/Height`）；`ViewScheduler` 用 `Dispatcher.BeginInvoke(DispatcherPriority.Background)`；`ViewLayerPolicy` 恒 0；`ViewLinkLayer` 不激活。默认策略是 Core 的 `AdaptiveViewPoolPolicy`，没有固定参数的 `ViewPoolPolicy`。

这家不另设交付/渲染宿主：连线视图自己 `OnRender` 画（`Examples/Workflow/WPF Trimmed/Demo/Views/Workflow/LinkView.xaml.cs`）。视图池两层与 Avalonia 逐文件同构；六个表面角色与 WinUI 逐文件同构，其余五家的差别见各自 `adapters/<平台>.md`。

---

## 二、平台硬限制与由此产生的做法

### 2.1 一切以 `UserControl` 为界；不是就静默无效

宿主行为直接 cast `UserControl`，或从事件/视觉源往上找最近的 `UserControl`（`WorkflowSurfaceBehavior.cs` 的 `OnZoomPreviewMouseWheel`、`OnPointerPressed`、`OnSurfaceMouseLeftButtonUp`、`GetPressHandle`、`ResolveNamedControls`）；插槽布局同理（`WorkflowSlotLayoutBehavior.cs` 的 `OnIsEnabledChanged`、`OnDataContextChanged`）。宿主根换成 `Border`/`Grid` 后整条行为链静默失效、不抛异常；demo 的 Surface / NodeView / SlotView 因此全是 `UserControl`，这也是 `FindName` 能工作的前提。

门槛因行为而异：插槽连接只要 `Control`（`WorkflowSlotConnectionBehavior.cs` 的 `OnIsEnabledChanged`），节点拖拽只要 `UIElement`（`WorkflowNodeDragBehavior.cs` 的 `OnIsEnabledChanged`）。

### 2.2 名字作用域是 `UserControl` 级，且不跨 `DataTemplate`

- 画布宿主的部件全部靠字面名字找：解析一律 `control.FindName(name)`（`WorkflowSurfaceBehavior.cs` 的 `ResolveNamedControls`），`PART_ScrollViewer` 等必须与宿主在同一 `UserControl` 的 XAML 里。
- `DataTemplate` 里的元素不在这个作用域：节点模板内部部件只能靠 `ItemsControl.ItemContainerGenerator.ContainerFromIndex(i)` 拿容器再下钻视觉树（`WorkflowSlotLayoutBehavior.cs` 的 `WpfSlotPartLocator.FindEnumeratedSlots` → `FindDescendantWithSlotDataContext`）；同一个 `FindName` 在这里永远返回 null。
- `Window.FindName` 看不进 `UserControl` 作用域：小地图沿视觉树上溯找到 `UserControl` 再 `uc.FindName`（`WorkflowMinimapOverlay.cs` 的 `ResolveScrollViewer`，注释写明这条限制）。

### 2.3 `ScrollViewer` 的 extent 是懒的：读之前必须强制 layout

缩放与平移越边都执行 `ApplyLayout` + `host.UpdateLayout()` / `state.Canvas.UpdateLayout()` / `sv.UpdateLayout()`，然后才读 `GetHorizontalScrollMaximum(sv)`（`WorkflowSurfaceBehavior.cs` 的 `OnZoomPreviewMouseWheel`、`OnCanvasPanMoved`）。注释说明：让 `ScrollViewer` 先认下刚扩过的 extent 再读 max；不这样做枢轴落偏、下一 tick 再漂移。

这条依赖 WPF layout 可同步推进，不能照抄到别家；MAUI 的原生 extent 异步重测（见 [maui.md](maui.md) §二·7）。

### 2.4 鼠标捕获

- **`MouseUp` 用 `handledEventsToo: true` 挂**：`control.AddHandler(UIElement.MouseUpEvent, MouseUpHandler, true)`（`WorkflowSurfaceBehavior.cs` 的 `Attach`）。不挂则内部控件标 handled 后收不到释放，`IsPanning` 永久为真。
- **`Mouse.Capture(source)` + `LostMouseCapture` 复位**：捕获在 `OnPointerPressed`，拖动在 `OnCanvasPanMoved`，途中松开走自愈分支。节点拖拽同样 `Mouse.Capture(control)`（`WorkflowNodeDragBehavior.cs` 的 `OnMouseDown`）、`LostMouseCapture` 复位（`OnMouseUp` / `OnLostMouseCapture`）。

### 2.5 `InvalidateVisual` 只能在 UI 线程，属性通知可能来自别的线程

小地图的 DP 变更回调最终都转 `MarkDirty()`（`WorkflowMinimapOverlay.cs` 的 `OnSettingChanged` / `OnPipelineRenderRequested`），`MarkDirty` 判线程再分发：`Dispatcher.CheckAccess()` 为真直接 `InvalidateVisual()`；另一支 `Dispatcher.BeginInvoke(invalidateVisual)`。节点的 `PropertyChanged` 可能从 TickManager 循环线程经 `BroadcastVisibleItemLayout` 到达；任何订阅节点属性去重绘的适配器都要做这件事，只是分发 API 不同。

### 2.6 立即模式渲染：小地图自己画

画布全部靠 `OnRender(DrawingContext)` 画（`WorkflowMinimapOverlay.cs` 的 `OnRender` → Core `MinimapPipeline` → 覆写点 `DrawMinimap`）；不铺透明矩形。命中测试只看管线给的可交互矩形：`HitTestCore` 返回 `pipeline.MinimapRect.Contains(pt)` 的结果，不是整个 `RenderSize`。交互靠 `OnMouseLeftButtonDown/OnMouseMove/OnMouseLeftButtonUp/OnLostMouseCapture` 把指针喂给 `MinimapInputHost`，再由 `MinimapPipelineCore` 决定导航。

### 2.7 插槽布局的触发源必须同时挂两个「布局相关」事件

`Loaded/Unloaded/DataContextChanged/IsVisibleChanged/LayoutUpdated/SizeChanged` 全挂（`WorkflowSlotLayoutBehavior.cs` 的 `Attach`）。`LayoutUpdated` 可能在 arrange 途中触发（子元素还没定），`SizeChanged` 只在尺寸最终定型后触发一次；只挂一个会在缩放折叠时读到中间态。两者先过 `WorkflowLayoutStamp` 指纹再同步 `Flush`，其余触发走强制请求 + `Schedule`（`DispatcherPriority.Render`）；共享批次见 [../scheduling.md](../scheduling.md)。

### 2.8 分批建视图的前提是「有优先级队列」

`ViewScheduler` 把每批物化交给 `Dispatcher.BeginInvoke(DispatcherPriority.Background)`（`ViewHosting/ViewScheduler.cs`）；批大小与预算由 Core 的 `AdaptiveViewPoolPolicy` 决定（初始 64 个 / 8ms，按吞吐与 pending 收敛到 8/12/16ms）。其余平台的调度档位见 [../view-hosting.md](../view-hosting.md)。

### 2.9 自带手势的否决：按下在宿主隧道相路由一次，句柄存表面，节点/插槽只读

`PreviewMouseDown` 的 `OnLinkPointerPressed`（`Attach` 挂）把这一笔路由，句柄写进 `SurfaceState.PressHandle`；画布平移（`OnPointerPressed`，挂在具名按下源的 `PreviewMouseDown` 上）与 Ctrl+滚轮（`OnZoomPreviewMouseWheel` 先路由再决定缩不缩）读它。节点拖拽与插槽连接只读 `WorkflowSurfaceBehavior.GetPressHandle(control)`（`WorkflowNodeDragBehavior.cs` 的 `OnMouseDown`、`WorkflowSlotConnectionBehavior.cs` 的 `OnPointerPressed`），宿主隧道处理器先跑，这里不能再路由一次。**取句柄传控件、不能传 slot 模型**：`ISlotComponent` 不派生自 `DependencyObject`，`slot as DependencyObject` 恒为 null，检查会静默永不生效（`WorkflowSlotConnectionBehavior.cs` 的 `OnPointerPressed` 注释）。

---

## 三、与其它家的刻意背离

1. **用原生 `PreviewMouseWheel`，可以真的吃掉滚轮**：缩放支 `OnZoomPreviewMouseWheel` 挂 `ScrollViewer` 预览相（`HookZoom`，受 `ZoomEnabled` 门控，末尾 `e.Handled = true`）；普通滚轮是另一支 `OnLinkPointerWheel`，挂宿主预览相（`Attach`/`Detach`，置 `Handled`，由适配器执行滚动）。挂冒泡相 `MouseWheel` 实测两格滚轮 0 行到达（`ScrollViewer` 是宿主下代，冒泡相先吃并标 handled），预览相 2/2。Avalonia 没有 `PreviewMouseWheel`，它的普通滚轮挂宿主隧道相、缩放挂 `ScrollViewer` 隧道相；WinUI 没有隧道相，见 [winui.md](winui.md) §三点五。
2. **空白判定多一道按类名字符串识别连线**：`IsWorkflowLinkVisual`（`WorkflowSurfaceBehavior.cs`）判 `DataContext is ILinkComponent` 或类型名等于 `"BezierCurveView"` / `"PolylineCurveView"`，用在 `IsSurfaceBlankInteraction`。只有 WPF 与 Avalonia（`Src/Adapters/VeloxDev.Avalonia/WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs` 的 `IsWorkflowLinkVisual`）有这道类名兜底；WinUI/Jalium 只判 `DataContext`，MAUI 不用空白判定。WPF 的类名兜底在自家 demo/模板里恒不生效，见 §四·1。
3. **网格装饰器不在适配器里**：只按名字找、cast 成 `IWorkflowGridDecorator` 并回填 `ScrollOffset*` / `ContentOffset*`（`WorkflowSurfaceBehavior.UpdateGridDecorator`），实现体由模板与 demo 提供（`Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-grid-decorator/TemplateClass.cs`）。`EnsureRulerOverlayHosted` 在装饰器视觉树按 `Name`/`Tag` 找 `PART_RulerOverlay`，插进 `ScrollViewer` 模板根 Grid（内容呈现器之后、`PART_*ScrollBar` 之前；`FindTemplatePresenter` 遇呈现器即止）；找不到槽位时只裁剪刻度层（`Clip` 排除 `ReadMetrics` 同源的两根滚动条宽度）；无约定名时不裁剪装饰器，因为它包着 ScrollViewer，裁剪会连带剪掉滚动条。Razor 把自家装饰器放进适配器，是它的背离。 net461/netstandard2.0 没有 `Math.Clamp`/`MathF`，刻度层插入索引与兜底裁剪宽度要用 `Math.Min`/`Math.Max`。
4. **小地图导航语义是「点哪哪成中心」**：现在的实现归 Core `MinimapPipelineCore.PointerPressed` → `NavigateTo`（含拖拽中每次移动都向指针居中），不由本家单独实现；Razor 的 JS 同样只发指针包（`Src/Adapters/VeloxDev.Razor/Scripts/veloxdev.workflow.ts` 的 `MINIMAP` 段），映射与导航由 Core 负责。
5. **`Replace` 由 Core 池处理**：六家都走 `ViewPoolCore`（`Src/Core/VeloxDev.Core/WorkflowSystem/ViewHosting/ViewPoolCore.Generic.cs` 的 `OnCollectionChanged`），同一个 `switch` 处理 `Add`/`Remove`/`Replace`/`Reset`（`Replace` 先回收旧项再物化新项）；`Move` 被忽略（视图身份是条目引用）。
6. **`WorkflowCanvasTransformBehavior.Transform` 的变更回调故意为空**（`WorkflowCanvasTransformBehavior.cs` 的 `OnTransformChanged`）：它只是通知载体，节点与连线视图各自在 XAML 里把 `RenderTransform` 绑到它，宿主自身不能接收渲染变换。不要在这里补逻辑。

---

## 三点五、画布滚动与表面级按键

- **普通滚轮**：`OnLinkPointerWheel` 路由后无条件 `e.Handled = true`，再按裁决决定归属（见 [../architecture.md](../architecture.md) §3.6）。宿主预览相上置 `Handled` 实测一格走 **48**（不是 96）。
- **步长**：`SystemParameters.WheelScrollLines`（默认 3）× 16 = 48/格；`-1`（按页）时退回视口高度。
- **键的 target 是 `input.PointerTarget`**：树级键（Ctrl+Z/Ctrl+Y）在指针位于空白画布或节点上时也到得了树；没有 `HoveredLink is null` 门，Delete 只吞自己那一手。
- **焦点**：按下交给宿主，点空白画布也收得到键；落在 `TextBoxBase` 里的按下不抢（Ctrl+Z 撤的是文字）。实测点空白画布后 Ctrl+Z/Ctrl+Y 生效。
- **`WpfInputMapper.ToKey` 补八个修饰键**：WPF `Key` 实测 `LWin=70 / RWin=71 / LeftShift=116 … RightAlt=121`，三段算术区间是 A–Z `44–69`、D0–D9 `34–43`、F1–F12 `90–101`，修饰键都在区间外。
- **内层 `ScrollViewer` 恒置 `Handled`**（到边也置、从不链式外传）：指针压在卡片上时画布冒泡相永远收不到滚轮，滚轮处理器必须留在宿主隧道相，内层让路只能在适配器里显式判。
- **闸门** `InnerScrollViewerHasRoom(OriginalSource, state, 0d, e.Delta)`：`SelfThenAncestors` 找最近的非 `state.ScrollViewer` 的 `ScrollViewer`，按 `deltaY<0 → VerticalOffset < ScrollableHeight`、`deltaY>0 → VerticalOffset > 0`（横轴同理）；有余量直接 return（不置 `Handled`、不路由、不默认滚）。`OnLinkPointerWheel` 另先判 `IsWithinScrollViewer(e.OriginalSource, state.ScrollViewer)`，不在画布自己的滚动容器内就 return（侧栏列表到边不能把画布接走）。回归：`WheelOverASiblingControl_DoesNotScrollTheCanvas`。
- **`CenterOn` 在画布不够大时延展**：`CenterScroll` → `ClampScrollOffset(extendRatio: 0)` 把差额写进 `Negative/PositiveOffset` → `ApplyLayout` + `UpdateLayout` → 按新 `ActualOffset` 重算并滚动；回归：`Locate_GrowsTheCanvasWhenTheElementCannotBeCenteredInIt`。无头夹具把 Canvas `Width/Height` 绑到 `Layout.ActualSize`，与模板同一契约。
- **默认滚复用平移路径**：到边一格画布高 `1000 → 1150`（+0.15×1000 = `DefaultPanExtendRatio`），指针底下世界点不动（视口世界仍 0,0）；中部步长 48。先拖到横轴 200 再竖滚一格 ⇒ `200,0 → 200,48`，横轴不动。
- **Shift+滚轮**：修饰位取自事件自带 `Modifiers`，不依赖焦点；完整版 demo 没有 `PointerWheelChanged` 订阅，横滚只能在 Trimmed 上量，实测 `48,0`。`48,48` 是「先竖滚到 `0,48` 再横滚到 `48,48`」的累积态。
- **测量陷阱**：`ScrollTo*` 后立即读 `VerticalOffset` 拿到旧值（ScrollInfo 更新推到下一次布局），判定以 HUD/下一帧为准。
- **默认 demo 数据下卡片全不溢出**（`scrollableH=0`），内层滚轮缺陷需灌数据（探针临时扩到 `scrollableH=156.3`）才可见。

---

## 四、坑（带依据）

1. **`IsWorkflowLinkVisual` 的类名白名单在 WPF 侧对一个不存在的名字生效**：字符串是 `"BezierCurveView"`/`"PolylineCurveView"`（`WorkflowSurfaceBehavior.cs` 的 `IsWorkflowLinkVisual`），但 WPF 树下没有 `BezierCurveView`（那是 Avalonia demo 的类名，`Examples/Workflow/Avalonia/Demo/Views/Workflow/BezierCurveView.axaml.cs`）。完整版 demo 用 `PolylineCurveView`（`Examples/Workflow/WPF/Demo/Views/Workflow/PolylineCurveView.xaml.cs`），模板产物用 `TemplateClass`（`Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-link-view/TemplateClass.xaml.cs`），Trimmed demo 用 `LinkView`；三者构造里都设 `IsHitTestVisible = false`，连线视图不会成为 `OriginalSource`，指针落在连线上命中画布；这条分支在 WPF 的两个 demo 与模板里恒为 false，只给用户自己写的可命中连线视图留作后备（由命中语义推出，未跑运行时探针）。
2. **`WorkflowMinimapOverlay.RulerThickness` 这个 DP 在本文件里从未被读**：DP 注册在 `RulerThicknessProperty`，`RulerBand` 硬编码返回 0。接上标尺厚度的是网格装饰器（`Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-grid-decorator/TemplateClass.cs` 的 `RulerBand => RulerThickness`）。
3. **Ctrl 判定用精确相等，不是 `HasFlag`**：`WorkflowSurfaceBehavior.cs` 的 `OnZoomPreviewMouseWheel` 写 `Keyboard.Modifiers != ModifierKeys.Control`（WinForms 同形：`Src/Adapters/VeloxDev.WinForms/WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs` 的 `PreFilterMessage` 也是精确相等）；Avalonia、WinUI、MAUI 用 `HasFlag`；Jalium 表面行为用精确相等（`Src/Adapters/VeloxDev.Jalium/WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs` 的缩放分支）。⇒ Ctrl+Shift+滚轮在 WPF/WinForms/Jalium 不缩放，在另外三家缩放；七家不一致，代码与注释未记录哪边是刻意。
4. **每个滚动 tick 都全量重解析部件、并新建 `TranslateTransform`**：`ScrollViewer.ScrollChanged` → `Refresh(host)`（`OnScrollChanged`）→ `ResolveNamedControls`（先全部退订再逐个 `FindName` 重找重订）+ `ApplyLayout`（`WorkflowCanvasTransformBehavior.Apply` 写入新实例）。滚动期间每个节点/连线模板绑定的变换实例都在被替换。
5. **节点拖拽的落点判定依赖 `DataContext`**：从 `control.DataContext` 起，取不到再沿祖先找 `INodeComponent`（`WorkflowNodeDragBehavior.cs` 的 `ResolveNode`）；坐标宿主先按名字，再按 `CoordinateHostType`（默认 `typeof(Canvas)`，`ResolveCoordinateHost`）。节点视图的 `DataContext` 必须是节点 VM（或祖先上有）；坐标宿主换成 `Grid` 必须显式给 `CoordinateHostType`。
6. **插槽锚点换算与调用方坐标空间**：`WpfSlotPart.MeasureCenter` 用 `control.TranslatePoint(中心, coordinateHost)`，`WpfSlotPartLocator.CoordinateSpace` 报 `SlotCoordinateSpace.ScrollSpace`，Core `SlotLayoutPipelineCore.MeasurePart` 因此调 `WorkflowSurfaceMath.SlotAnchorFromVisualCenter` 减去 `ActualOffset`；坐标宿主取不到时退回 `MeasureCenter(null)` + `WorkflowSurfaceMath.SlotAnchorFromNode`。两种坐标系混用会得到系统性偏移。
7. **池按运行时类型分桶，隐藏的视图留在 `panel.Children` 里不清树**：Core `ViewPoolCore` 为每个运行时类型维护一个队列；回收时 `ViewHosting/ViewContainer.cs` 的 `Deactivate` 置 `Visibility.Collapsed` + `DataContext = null`，`Detach` 是空实现。`DataTemplate` 查找在 `ViewHosting/ViewFactory.cs`：`TemplateSelector` → 可视树 `Resources` → `Application.Resources`，命中后按运行时类型缓存。「视图消失了但仍在树上」是设计；不能用 `panel.Children.Count` 表示可见视图数，用 `VisibleItems`。
8. **`ViewPool` 的 system 挂在 `ConditionalWeakTable<Panel, ViewSourcePipeline>` 上，并在 `Panel.Unloaded` 时 `Dispose`**（`ViewPool.cs` 的 `_systems` / `OnPanelUnloaded`）。面板卸载后池与所有复用视图一起作废；放进反复卸载/重建的容器（切换 Tab、`ContentControl` 换模板）每次都要重新付建视图成本。
9. **平移越边会主动扩张画布，因此平移中必须重读 max 并把 `PanStartOffset` 重设**（`WorkflowSurfaceBehavior.cs` 的 `OnCanvasPanMoved`）：`layoutChanged` 时先 `ApplyLayout` + 三连 `UpdateLayout` 再重读 max，并用实际落地偏移重置 `PanStart`/`PanStartOffset`；少了它拖到边缘后指针会甩开画布。数学在 Core `WorkflowSurfaceMath.ClampScrollOffset`（`extendRatio` 传 `DefaultPanExtendRatio`）。
10. **`UpdateGridDecorator` 必须把 `RulerBand` 转发给虚拟化内缩**（`WorkflowSurfaceBehavior.UpdateGridDecorator` 的 `viewModel.SetVirtualizeInset(left: decorator.RulerBand, top: decorator.RulerBand)`）；缺少它时浮在顶/左的标尺下那些节点被判不可见。
11. **`UpdateVisibleRegion` 同时写 `Viewport` 与 `Layout.ViewportOffset`**（`WorkflowSurfaceBehavior.cs` 的 `UpdateVisibleRegion`）；另一半是 `Refresh` 里的 `CaptureViewportRestore`（在 `UpdateVisibleRegion` **之前**取值）+ `QueueViewportRestore`（末尾排 `Dispatcher.BeginInvoke(…, DispatcherPriority.Loaded)`），滚到 `ViewportRestoreScroll` 并按 `ClampValue` 夹到 `GetHorizontalScrollMaximum`。宿主不自己滚。见 [../extension.md](../extension.md) §3.9-10。
12. **悬停连线会让画布自己滚一段** — 这是 WPF `FrameworkElement` 取焦点时发 `RequestBringIntoView`、`ScrollContentPresenter` 照办的平台默认行为。悬停取焦点的落点在适配器 `WorkflowSurfaceBehavior.FocusHoveredLink`：把焦点交给画线的那台控件（`Examples/Workflow/WPF/Demo/Views/Workflow/PolylineCurveView.xaml.cs` 构造的 `Focusable = true`），不可聚焦才退回宿主；焦点是 Delete 冒泡到 `OnLinkKeyDown` 的前提。连线视图尺寸绑的是祖先 `Canvas`（`Examples/Workflow/WPF/Demo/Views/Workflow/WorkflowView.xaml` 的 `LinkTemplate` 绑 `Canvas.ActualWidth/Height`），包围盒就是整块画布。
    实测（完整版 demo，extent 2400×850、viewport 969×723）：纯悬停扫过线身 4 次，偏移跳 28 / 412.8 / 362 / 502.1 px，extent 被撑大 850 → 1293 → 1487。修法是在发源地吃掉请求：`PolylineCurveView.xaml.cs` 构造里 `AddHandler(RequestBringIntoViewEvent, … e.Handled = true)`，保留焦点只拦滚动；修后同一把尺子复测悬停滚动 4 → 0（另 1 次 `REQ target=ScrollViewer` 来自同轮鼠标按下，与连线无关）。量它时先用 `ScrollTo*` 预设偏移会掩盖症状，要照真实用法从启动状态扫；合成光标必须先 `SetWindowPos(HWND_TOPMOST)` + `SetForegroundWindow`。
13. **`OnLinkKeyDown` 只在 `PlatformInput.Key.Delete` 上置 `e.Handled`**（`WorkflowSurfaceBehavior.cs` 的 `OnLinkKeyDown`，与 Avalonia 的「非 Delete 直接 return」、Jalium 的「只吞 Delete」同形），不代表画布不丢键盘：实测悬停连线上按 PageDown，视口从 `0,0` 滚到 `0,437` —— `ScrollViewer` 是宿主下代，冒泡相先处理；被吞的只是继续往宿主之上（窗口级处理器）的那一段。
14. **`UIElement.LayoutUpdated` 是 Dispatcher 级（`ContextLayoutManager`）事件，handler 的 sender 不是控件**（实测触发 13–16 次，`sender` 恒为 null）。`WorkflowSlotLayoutBehavior.Attach` 因此在闭包里把 `control` 带给静态 `OnLayoutUpdated`；不能改回 `control.LayoutUpdated += OnLayoutUpdated`，那样 `sender is UserControl` 恒假，布局尾的插槽重测整段不跑：平移/小地图新物化的节点视图若其 ItemsControl 容器在 `DataContextChanged` 的一次性延迟测量之后才生成，槽锚点停在 `NaN`（`_expectedPartCount` 停在 `int.MaxValue`、`_lastPassComplete=false`），引用它的 `PolylineCurveView` 曲线长度为 NaN、整条不画（拖动节点会经 Model 触发器补测，症状只在不动节点时出现）。

---

## 五、非 Trimmed demo 的连线交互落点

连线交互不在连线视图里：视图只画线（构造里 `IsHitTestVisible = false`，`Examples/Workflow/WPF/Demo/Views/Workflow/PolylineCurveView.xaml.cs`），**指针底下是谁由适配器解析**（节点/插槽取视图的 `DataContext`，认不到才回退 Core 的 `tree.HitTestVisibleLinks`），高亮与删除归宿主/demo，指针与按键的转发、菜单接线归适配器。模板与两个 demo 只剩根元素一行附着属性 `behaviors:WorkflowSurfaceBehavior.LinkMenuKey="LinkContextMenu"`（`Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-tree-view/TemplateClass.xaml`、`Examples/Workflow/WPF Trimmed/Demo/Views/Workflow/TreeView.xaml`、`Examples/Workflow/WPF/Demo/Views/Workflow/WorkflowView.xaml`）与带键资源本身。

| 事 | 落点 | 依据 |
|---|---|---|
| 命中 | 适配器先从命中元素 `DataContext` 解析节点/插槽，解析不到才交 Core 共享曲线判定 | `WorkflowSurfaceBehavior.cs` 的 `RoutePointer` → `ResolveTarget`（回退 `tree.HitTestVisibleLinks(x, y, input.HitRadius)`）；`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Interaction/LinkHitTestEx.cs` 的 `HitTest` / `HitTestVisibleLinks`，半径 `DefaultHitRadius = 6d`；曲线由视图 `PublishCurve` 发布（`PolylineCurveView.xaml.cs`） |
| 高亮 | 连线视图订自己 helper 的 `Input.PointerEntered` / `PointerExited`，写自己的 `IsHighlighted` | `Examples/Workflow/WPF/Demo/Views/Workflow/PolylineCurveView.xaml.cs` 的 `ResubscribeInput` / `OnPointerEntered` / `OnPointerExited` / `OnRender`；Core 没有 `ILinkHighlight` / `AutoHighlight` |
| 悬停取焦点 | 适配器 `FocusHoveredLink` 把焦点交给画线控件，不可聚焦才退回宿主 | `WorkflowSurfaceBehavior.cs` 的 `FocusHoveredLink`；调用点 `RoutePointer` 与 `OnLinkPointerExited` |
| 右键菜单 | 表面按 `LinkMenuKey` 解析带键资源、订输入面 `Input.PointerPressed` 与树的 `LinkRemoved`、设 `DataContext` 后定位弹出 | `WorkflowSurfaceBehavior.cs` 的 `WireLinkMenu`（`Refresh` 调）、`ShowLinkMenu`、`UnwireLinkMenu`（`Detach` 调）；`LinkMenuKeyProperty` |
| 删除 | 菜单项绑 `Command="{Binding DeleteCommand}"`；Delete 键由宿主执行（库只路由 `KeyDown`） | `WorkflowView.xaml` 的 `MenuItem`；`Examples/Workflow/WPF/Demo/Views/Workflow/WorkflowView.xaml.cs` 的 `HookLinkKeys` |

- **菜单项绑命令，安全来自每次弹出前重设 `DataContext`**：菜单是表面的声明式带键资源（`WorkflowView.xaml` 的 `ContextMenu x:Key="LinkContextMenu"`），不挂在会被池化改绑的连线视图上；适配器每次弹出前 `state.LinkMenu.DataContext = link`（`ShowLinkMenu`），条目总绑到这次右键的那条。
- **菜单是 `UserControl.Resources` 里的带键 `ContextMenu`，不是 `<Border.ContextMenu>`**：后者会被 WPF `ContextMenuService` 自行弹出、绕开适配器；带键资源只能由适配器在 `ShowLinkMenu` 里 `IsOpen = true`。空白处不开：视图 `IsHitTestVisible = false`，适配器读到 `e.Target is not ILinkComponent` 直接返回。否决在更靠前一级订同一个 `PointerPressed` 置 `PreventDefault`，`ShowLinkMenu` 读它。命中面仍是画出来的描边（Core 对发布曲线判距），不是整块框。
- **定位用 `PlacementMode.AbsolutePoint`**：`e.Position` 经 `WorkflowSurfaceMath.ToScroll`（local + `ActualOffset`）得到滚动坐标，再由 `PART_Canvas.PointToScreen` 换设备像素；`AbsolutePoint` 吃 DIP，最后按设备比例除回去。`netframework4.6.1` 没有 `VisualTreeHelper.GetDpi`，`ShowLinkMenu` 用 `#if NETFRAMEWORK` 退回 `PresentationSource…CompositionTarget.TransformToDevice`，现代 TFM 走 `GetDpi`；两条给同一个缩放，`#if` 不是死代码。
- **开合记账归表面，`IsSuspended` 归 Core 输入路由**：`WireLinkMenu` 把菜单 `Opened` 接到置 `input.IsSuspended = true`、`Closed` 接到复位并清 `MenuLink`；树报 `LinkRemoved` 时仅当 `ReferenceEquals(state.MenuLink, link)` 收菜单（关窗照常触发 `Closed` 释放挂起）。`WorkflowInput.Route` 在 `IsSuspended` 期间不改指针目标（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Events/WorkflowInput.cs` 的 `ApplyDefault`）；`OnLinkPointerExited` 无条件发 `Exited`，悬停目标不会因弹菜单被清（测试 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/MenuDismissTests.cs` 的 `Route_Suspended_WaitsOutTheMenusOwnPointerTraffic`）。

实测（完整版 demo，SendInput + 闭环伺服）：指针落在线体上（48×48 邻域内体色像素 ≈160；同一点变暖色 ≈280 高亮）→ 右键 → 原生 `ContextMenu` 弹出且只有 Delete → 左键点它 → 那条线消失（两端端口变灰，HUD 可见组件数 16 → 15）。`hitRadius = 6.0` 与框架给的带宽同量级（最外辉光是本体 + 9px，半宽 ≈ 5.5px）。

---

## 六、slot 测量的投递结果

`WorkflowSlotLayoutBehavior` 的 `WpfSlotMeasurementHost.Post` 先看 `Dispatcher.HasShutdownStarted`，再捕 `BeginInvoke` 的 `InvalidOperationException`，失败返回 false；Core `WorkflowLayoutBatch.scheduled` 据此复位，不会永久闩住（`SlotMeasurementHostConcurrencyHeadlessTests.MeasurementHost_PostReturnsFalseWhenTheDispatcherIsShutDown`）。
