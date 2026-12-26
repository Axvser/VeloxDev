# MAUI — WorkflowSystem 适配器

> 契约、七角色与注册位置见 [../extension.md](../extension.md) §3.9 / §4.3；逐角色做法见 `skills/veloxdev-create-workflow/references/practices/view-layer.md` 与本家 `references/practices/gui/maui.md`。连线交互规则见 [../architecture.md](../architecture.md) §3.6。
> 代码在 `Src/Adapters/VeloxDev.MAUI/WorkflowSystem/AttachedBehaviors/`；裸文件名相对这里。
> **输入映射**：平台到标准输入的翻译在 `Src/Adapters/VeloxDev.MAUI/WorkflowSystem/Input/MauiInputMapper.cs`；表面行为与连线 overlay 只留原生事件、命中与绘制。
> 参考实现是 `Examples/Workflow/MAUI Trimmed/Demo/Controls/Workflow/`（在 `Controls/` 下）。悬停高亮与 Delete 归 demo；overlay 没有 `SelectedLink` / `SelectedLinkColor`。

---

## 一、契约成员的落点

画布宿主、解析命名控件、喂装饰器、平移、缩放、可见区、右键菜单接线、组件输入转发与代理都在 `WorkflowSurfaceBehavior.cs`；视图池是 `ViewPool.cs`（附着属性）+ `WorkflowSystem/ViewHosting/`（`ViewSourcePipeline` 组合 Core 池与各层，§二·1）；节点拖拽、插槽连接、插槽布局分别是 `WorkflowNodeDragBehavior.cs`、`WorkflowSlotConnectionBehavior.cs`、`WorkflowSlotLayoutBehavior.cs`。

**没有 `WorkflowCanvasTransformBehavior`**（§三·1），职责由宿主 + `ViewHosting/ViewArranger` 分担。小地图有 `WorkflowMinimapOverlay.cs`；**装饰器适配器不提供**，由模板/demo 写（`Examples/Workflow/MAUI Trimmed/Demo/Controls/Workflow/WorkflowGridDecorator.cs`），与 WPF/Avalonia/WinUI/Jalium/WinForms 同；只有 Razor 在适配器里自带一份。刻度层用约定 `ClassId = "PART_RulerOverlay"` 标出；`EnsureRulerOverlayHosted` 在装饰器视觉树里查询（跳过画布子树）后把 `ScrollView.Content` 包进一层 Grid、把刻度层作为视口大小的子级按 `ActualScroll` 反向平移（`PinRulerOverlay`）—— 四个 MAUI 目标的原生滚动条/滚动指示器都画在滚动内容之上，Android/iOS 的滚动条不是可视树节点，这是通用解。

**契约外的类**：`WorkflowLinkOverlay.cs` —— 链接层（画 Core 的可见集），见 §三·2。

---

## 二、平台硬限制（别家不能照抄这里的哪些前提）

### 1. MAUI 没有 `DispatcherPriority`，视图物化靠调度器连续投递，槽位同步靠 16ms 一次性定时器

- 视图池：Core `ViewSourcePipeline` 以 `NonPriority` 闭合；`ViewScheduler.Schedule` 用 `Dispatcher.Dispatch` 异步投递当前批，绝不同步执行。池在一批跑完仍有待建项时自己再排下一批（`ViewPoolCore.ProcessNextBatch`）。连续批次累计运行满 32ms 后，下一批改由一个非重复的 16ms `IDispatcherTimer` 启动，让渲染与输入拿到一帧；定时器 fire 后重新开始连续投递。`ScheduleOnFrameTimer` 每次走定时器都新建一个（非重复定时器 fire 一次之后不能再 `Start()` 重新装填）。
- 默认池策略是 Core 的 `AdaptiveViewPoolPolicy`，初始 `32` 个视图 / `8ms` 预算，后续按实测吞吐与待建数在 8/12/16ms 之间收敛。
- **选择器物化不了的类型按运行时类型缓存跳过**：`ViewFactory.CreateView` 问一次 `DataTemplateSelector.SelectTemplate`；选择器抛异常（典型：只声明 `NodeTemplate` 的选择器遇到插槽/树节点）或返回 null 时，该类型记进 `_unsupportedTypes` 并返回 null，异常不越过工厂。于是只有节点模板的 demo/模板可以把 `ViewPool.ItemsSource` 直绑 `Helper.VisibleItems`，连线交给共享链接层画。
- **连线不进主池**：`ViewLinkLayer.IsActive = true`、`Handles(item) => item is ILinkComponent`，主池在入队与物化两处跳过它们；`Render` 是空实现，`WorkflowLinkOverlay` 从 `VisibleItems` 画全部可见连线。
- `ViewLayerPolicy` 恒返回 0（层序交给 XAML 元素顺序），`ViewMeasureHost` 空实现（几何由 MAUI 布局 pass 给出），`ViewDiagnostics` 写 `Debug.WriteLine`。
- 槽位同步：同样 16ms，但定时器是**每个 `ContentView` 节点一个**（`WorkflowSlotLayoutBehavior.cs` 的 `MauiSlotMeasurementHost.Post`：复用同一支 16ms 非重复 `IDispatcherTimer`，tick 里取最新 `pendingFlush`，在途时直接返回 true）；布局 pass 那条（Windows 原生 `LayoutUpdated` / 非 Windows `SizeChanged`）仍同步 `Flush`，见 [../scheduling.md](../scheduling.md)。
- **`IsRepeating = false` 与 Transition 侧 pacer 的 `IsRepeating = true` 不矛盾**：pacer 每拍由 `FramePacerCore.Fire()` 先 `Disarm()`，重复正是为了让下一拍还在；视图池是「建完这一批就停、有待建项再排下一批」。对位：`Src/Adapters/VeloxDev.MAUI/TransitionSystem/TransitionInterpreter.cs` 的 `IsRepeating`。
- 定时器 `Tick` 与直接投递的回调都必须自带 try：异常 MAUI 不接，直接冒到 WinUI 的 `UnhandledException`（dotnet/maui #12245，`ViewScheduler.ScheduleOnFrameTimer`/`Run`、`MauiSlotMeasurementHost.OnTick` 与 `WorkflowSlotLayoutBehavior.cs` 的测量投递）。

### 2. `GraphicsView` 的 `Draw` 回调没有异常保护

dotnet/maui #14567（`WorkflowMinimapOverlay.cs` 的 `IDrawable.Draw`）：`Draw` 里抛出的异常（典型是 NaN 坐标）直接进 WinUI `UnhandledException`。本家所有绘制都整段包 try（同文件的 `IDrawable.Draw`），并且 `dirtyRect.Width/Height` 本身可能是 NaN（注释：`NaN > 0` 与 `NaN <= 0` 都是 false，必须显式 `IsNaN`）。

### 3. `GraphicsView` 的触摸事件会带着空/陈旧的 `Touches` 到达

dotnet/maui #13452（`WorkflowMinimapOverlay.cs` 的 `OnStartInteraction`）：`StartInteraction` 可能在 `Touches` 为空时触发，非致命。三个交互回调都做「空 → 直接 return」并各包一层 try（`OnStartInteraction`、`OnDragInteraction`、`OnEndInteraction`）。

### 4. Win2D 的 ~16k 设备像素纹理上限（决策了整个链接层的形状）

`WorkflowLinkOverlay.cs` 类文档：**画布尺寸**的 `GraphicsView` 在深缩放下超过 Win2D 纹理上限，整层静默消失。因此链接层取**视口尺寸**、住在装饰器坐标系里（`px = RulerThickness + c + ContentOffset − ScrollOffset`），并因此必须自己做包围盒裁剪（`CullMargin = 24`，`IDrawable.Draw` 里 `IntersectsViewport`）。这一层永远是满屏视口尺寸，不是内容尺寸，裁剪不能省。

**缩放后的连线上限时机**：槽锚点在布局趟尾部才写回；`WorkflowLinkOverlay.FlushInvalidate` 除当前帧外再排一次主线程重绘（只发当前帧会被正在合成的帧吞掉，连线沿用旧端点直到下一次指针/滚动）。

**每帧画哪些线由枚举源决定**：`EnumerateVisibleLinks` 取 Core 虚拟化可见集（`tree.GetHelper().VisibleItems` 过滤出 `ILinkComponent`），是 O(可见) 而不是 O(全部) —— 与其余六家同源。包围盒裁剪是第二道筛子：可见集用「两端节点包围盒的并集」，比曲线粗，并集擦过视口时曲线仍可能落在外面。虚拟连线不在 `tree.Links` 里（可见集里那份是同一个实例），从可见集排除、单独补在最后（橡皮筋压在实连线之上）。按可见集裁剪不会漏画真在视口里的线：`NodePairBoundsProvider.CalculateBounds()` 取两端节点包围盒的并集（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Virtualization/NodePairBoundsProvider.cs` 的 `Viewport.Union(bA, bB)`），本家贝塞尔控制点只在两端之间横向拉开 ⇒ 曲线恒在四点凸包内、也在并集内；「自定义链接视图画出并集之外的东西」才不成立（其余六家同样如此，属已知局限）。

### 5. 托管的 `SizeChanged` 是 arrange 途中，不是 arrange 之后

依据：`WorkflowSlotLayoutBehavior.cs` 的 `Attach`、`TryInstallResizeSignal`、`OnNodeResized` 的注释（托管 `SizeChanged` 在 arrange 途中触发，节点内部槽位还没定型，测出的锚点会比最终几何过冲 ~10ms）。

- Windows：经 `control.Handler?.PlatformView` 拿 `Microsoft.UI.Xaml.FrameworkElement`，挂原生 `LayoutUpdated`（`TryInstallResizeSignal`）——「整个子树已 arrange 完」的信号；装上后立刻摘掉托管兜底。
- 非 Windows：没有框架级 `LayoutUpdated`，只能留托管 `SizeChanged`（`Attach` 的非 Windows 分支）。
- WinUI/WPF 家族本来就在 `LayoutUpdated` 系信号上同步，没有这一步。

### 6. `ScrollToAsync` 是 fire-and-forget 的 `ChangeView`，不保证落在请求值上

`WorkflowSurfaceBehavior.cs` 的 `OnScrolled` 注释：MAUI 在每次原生 `ViewChanged` 上都会发 `Scrolled`，`ScrollX/ScrollY` 是那一刻的原生真值；`ScrollToAsync` 可能落不到请求值（Windows 上原生 ScrollViewer 还会自己动内容）。结论：

- **不许**在平移期间抑制 `Scrolled` —— 抑制过装饰器就被冻在请求值上，原生最后落在别处时松手一跳。
- 装饰器与视口只从 `ScrollX/ScrollY` 写（`ApplyLayout`、`ApplyVisibleRegion`），请求目标值从不作为写入源（`ApplyVisibleRegion` 注释：写请求值会让网格在松手后弹回真位置）。

### 7. 原生 extent 异步重测，模型同步长大

滚到边缘时画布扩张：模型侧（`Layout.ActualSize` 与 `ApplyLayout` 写的 `WidthRequest/HeightRequest`）同帧改变，原生内容重测异步，快拖时原生 extent 能落后模型几千像素。两条方向相反的写法则：

- **平移**：apply 前用原生 extent 夹取（`GetNativeScrollMaximum`；Windows 读 `ExtentWidth/ViewportWidth`，非 Windows 回退模型），落地后再把锚点回写到夹取后的值（`ApplyPanTargetAsync` 的 `appliedOffset*` 重锚）；不重锚则记账跑在原生前面、内容先钉住再跳一帧。夹带一次 `Task.Yield()` 等比原生重测（缩放回中用 `RecenterOnWorldPointAsync`、恢复用 Core 恢复机）。
- **小地图拖动**：最大值必须取模型，不能用 `_scrollView.ContentSize`（它跟着异步布局落后）—— 用 ContentSize 会把目标钉在当前边缘，2px 节流随即跳过滚动，画布永远长不大形成自锁（`WorkflowMinimapOverlay.cs` 的 `ModelScrollWidth/ModelScrollHeight` 注释与 `ApplyScrollOffsets`；扩张后 `WorkflowSurfaceBehavior.Refresh` 推一次布局）。

### 8. `Handler.PlatformView` 是唯一通往原生的路，且它有三个时序坑

- **平台元素没有 `DataContext`**：平台层处理器要从闭包捕获宿主（`WorkflowSurfaceBehavior.cs` 的 `OnZoomEnabledChanged` 注释）；按 WPF 写法会什么也找不到。
- **`HandlerChanged` 早于平台视图创建**：允许一次延后重试，但必须有界（`WorkflowMinimapOverlay.cs` 的 `_platformAttachPending`；`OnInputHandlerChanged` 里重置）。无界重试 = 视图永不出现时的死循环。
- **换 handler 必须摘钩子**：`OnInputHandlerChanging` 里把 `PointerPressed/Moved/Released/Canceled/CaptureLost` 逐个 `RemoveHandler`，防止页面导航后泄漏。

### 9. 本版 `ICanvas` 没有描边渐变，流光只能按弧长采样

类文档 `WorkflowLinkOverlay.cs`：本版 `ICanvas` 没有描边渐变（`SetFillPaint` 只在填充侧），彗星是按弧长切出来的几何：曲线先按 `LinkCurve.DefaultSampleCount = 128` 采样成弧长表（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Interaction/LinkCurve.cs` 的 `DefaultSampleCount`、`BuildLinkCubic`；调用在 `WorkflowLinkOverlay.cs` 的 `IDrawable.Draw`），再在表上取头尾，用 `TailSegments = 16` 段、每段一个透明度的 `DrawLine` 画（`TailSegments`、`DrawComet`；两遍：先光晕后本体）。按弧长走的光会跟着弯走；渐变刷的轴是两端的连线（弦），光在弯链上会跑到弦上。

### 10. 非 Windows 上拿不到原生指针捕获

`WorkflowSlotConnectionBehavior.cs` 的 `OnPanUpdated` 注释：MAUI 库 TFM 平台中立，原生 pointer capture 可能不可用 —— `Pan` 手势开始后让它独占这次拖拽。Windows 上由 `element.CapturePointer` 显式捕获（`WorkflowNodeDragBehavior.cs` 的 `OnPlatformPointerPressed`、`WorkflowSlotConnectionBehavior.cs` 的 `TryCapturePointer` 原生分支）。小地图更彻底：Windows 上有**两条独立通道**（原生 `PointerPressed/Moved/Released` 探针 + `PanGestureRecognizer` 的 manipulation 增量），（只有捕获所有者能收到越界事件：`WorkflowMinimapOverlay.cs` 的 `_nativePressedHandler`、`AttachPlatformPressedHandler`）；并且 Windows 上 `EndInteraction` 直接 return（`OnEndInteraction`）—— 指针一离开小地图就报 `EndInteraction`，而拖拽还没结束。

- **两轴不能来自 MAUI 的 `ScrollX/ScrollY` 镜像**：`ScrollViewHandler.ViewChanged` 先写 `VerticalOffset` 再写 `HorizontalOffset`，`IScrollView` 的两个 setter 各发一次 `Scrolled`，逐次 `Refresh` 会让网格/缩略图先只动 Y 再只动 X。现在 `WorkflowSurfaceBehavior.ActualScroll(state)` 在 Windows 上直接读原生 `ScrollViewer.HorizontalOffset/VerticalOffset`（同一帧的两轴），`OnScrolled` 只排一次 `Refresh` 到下一轮 UI 派发；事件不丢，更新成对。
- **两条通道只能有一条导航**：`PanGestureRecognizer` 用 `_dragStart + TotalX/Y`，原生探针用绝对 `PointerMoved` 坐标；两者同时驱动时目标在两套坐标间交替，视觉上 X/Y 各自抖动。现在用 `_panActive`（手势 Started/Completed）和 `_nativePointerActive`（原生按下/释放）互斥：**Windows 上优先原生绝对坐标**（`PanGesture.TotalX/Y` 在 WinUI 会带屏幕/元素偏移，曾把目标一次推出上千像素），手势只在原生探针没挂上时兜底；`OnDragInteraction` 被两者压住。`_nativePressedHandler` 不能在 `_isDragging` 已为真时覆盖 `OnStartInteraction` 记下的 `_dragStartX/Y`；每次按下重置 `_lastScrollX/Y`，防止继承的 2px 节流吞掉第一笔拖动。

**视口往返**：`WorkflowSurfaceBehavior` 把恢复编排交给 Core `SurfaceViewportRestoreCore`（`state.Restore`，`MauiViewportRestoreHost` 实现 `ISurfaceViewportRestoreHost`）：`Attach`/`OnLoaded`/`OnBindingContextChanged` 三处先 `CaptureViewportRestore`（树引用变了才算，且在 `Refresh` / `UpdateVisibleRegion` **之前** —— 那次写回会把它覆盖成本地 (0,0)），再由 `ScheduleViewportRestore` 交给 Core 排待恢复；`RequestViewportRestore` 写 `Layout.ViewportOffset` 后新建状态机强制重捕。坐标两侧都写画布局部。见 [../extension.md](../extension.md) §3.9-10。

### 11. 非 Windows 平台没有键态来源，修饰键只能填 `None`

MAUI 没有跨平台键盘状态 API：`Microsoft.Maui.Controls.PointerEventArgs` 只有 `Button` / `PlatformArgs`，没有 `Modifiers`；`KeyboardAcceleratorModifiers` 只是键盘加速器枚举。Core 输入 args 的 `InputModifiers` 分两路取（都在 `WorkflowSurfaceBehavior` 与 `MauiInputMapper`）：

- **Windows 头**与 WinUI 同源：`Modifiers(Windows.System.VirtualKeyModifiers)` 把平台事件自带的 `KeyModifiers` 逐位映射（`PointerRoutedEventArgs` 有 `KeyModifiers`）。`KeyRoutedEventArgs` **没有** `KeyModifiers` —— 键事件那条路（`WorkflowLinkOverlay.OnSourceKeyDown`）必须走 `ModifiersNow()`，照 Pointer 的写法会 `CS1061`。
- `ModifiersNow()`：`#if WINDOWS` 用 `Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread` 现取当前线程键态；其余平台（Android/iOS/MacCatalyst）返回 `None`。指针悬停/按下/滚轮以及组件自己那次转发（`RouteComponentPress`）都不携带修饰键，非 Windows 上永远看到 `None` —— 平台缺口，不是待修的 bug。`WorkflowLinkOverlay.OnLongPressTick`（仅非 Windows 的长按菜单手势）保持字面 `None`。

⇒ demo 层「空白画布 Shift+拖拽」那种按修饰键分流的定制在非 Windows 上拿不到 Shift；Windows 头正常。

### 12. 程序化滚动会把键盘焦点留在滚动容器上 —— 键此后到不了宿主

`ScrollView.ScrollToAsync` 会把键盘焦点停到滚动容器上。配上「画布滚动改由适配器执行」后，滚一次轮焦点就跑到表面子树之外，Ctrl+Z / Delete / Shift 全到不了宿主的键路由 —— 不报错，只是没反应。解法两条都要：

- 滚动走原生 `ScrollViewer.ChangeView`（Windows，`WriteScroll`），不用 `ScrollToAsync`；
- 键钩子挂在窗口根，而 `XamlRoot` 在 attach 那一刻是 **null** ⇒ 先挂在交互源上，再由 `TryUpgradeKeyHook` 在 dispatcher 上重挂到根出现为止（`KeyUpgradeAttempts = 30`），并在 attach / 按下 / 滚轮三处各叫它一次 —— 只靠「悬停时升级」永远等不到。

### 13. 滚轮「内外一起滚」与未决异常

完整版 demo、指针压在卡片内层可滚区（`PythonNodeView` 输入口条）滚一格：有拦截时内层每格 +24（两格 0→48）、画布每格 +61.8（两格 0→124）；bypass 时内层两格 0→48、画布 `0,0` 不动。入口 `handledEnter=True` —— 内层 `ScrollViewer` 早已滚过并置 `Handled`，与 WinUI 同形，外层 61.8/格是适配器叠上去的。默认数据下每张卡 `scrollableH=0`，缺陷默认不可见；「两轴齐写」不复现（先把 H 平移到 266.67 再竖滚，H 精确保持）；「滚一格把键盘焦点带走」未复现（滚完 Ctrl+Z 仍到宿主 KeyDown 订阅，但 Trimmed 初始树没有可撤销项，这条判据在这家判定不了）。

### 14. 滚轮：挂点、闸门、两条根因

- **挂点**：处理器不能挂在画布平台元素上 —— 实测它是 0×0 的 `LayoutPanel`，空白处命中不到（窗口根探针 12 个空画布点中多数链里没有 `[CANVAS]`，典型 `LayoutPanel(2240x1340) < ContentPanel < ScrollContentPresenter < Grid < Border < ScrollViewer < …WindowRootView`），那些点的 HUD 数字照样 +61.8 是原生 `ScrollViewer` 自己滚的。修法：`HookWheel` 挂到画布平台元素往上最近的 `ScrollContentPresenter`（覆盖整个滚动视口，且在滚动层之前冒泡），取不到才退回画布元素；改后同一个空画布点 20 格画布 `2240×1340 → 2240×1772`。
- **无侧修饰键**：`ToKey` 只点名 `LeftShift(160)/RightShift(161)` 时，无侧的 `VirtualKey.Shift(16)` 落 `Unknown` —— 真实键盘左右 Shift 的 `WM_KEYDOWN` 报的都是 `0x10`（左右之分在扫描码里），SendInput 合成也只有这个码。demo 里 `IsShiftKey(e.Key)` 永远为假：按下那半还有 `e.Modifiers` 兜着，抬起那半永远不触发 ⇒ 松开 Shift 之后一直按横滚走（实测 `keyup:Shift` 后两格仍是 `124,247`）。修在适配器：补 `Shift/Control/Menu → LeftShift/LeftCtrl/LeftAlt`（与 WPF `KeyInterop` 同一条）。改后 `keyup:Shift` 一格 ⇒ `124,371`（回竖滚 +61.8）。WinUI 同一套 `VirtualKey` 词汇已一并补上。另：现在 demo 读滚轮事件自带的 `Modifiers`，无侧 `VirtualKey.Shift` 映射保留用于 KeyDown（Ctrl+Z 等）。
- **闸门**与 WinUI 同形：内层到边那一格照样置 `Handled`（`inner=128/128` 时 `handled=True`），`if (e.Handled) return;` 单独不够，判据要叠加「沿方向绝对余量」。A/B：内层有余量 11 格 ⇒ 画布 `0,0`；第 13 格起画布接；空白点 ⇒ 61.8/格。
- **边缘**：撑大后与平移逐位一致（24 格 ⇒ `2240×2038 / 0,1360`，平移拖到并越过边同一组数）；向上回滚 `1360→1236`，画布保持撑大不缩。
- **横滚** `hwheel:` 实测 `x 62→124`（+61.8）、`y` 不变。
- **回归**：中部 1 格 `0,62`、5 格 `0,309`（=61.8/格，不是 123.6）；Ctrl+滚轮缩放 `121% / Scale 0.83`。
- **未决**：Trimmed 上有若干空画布点滚轮没进 `OnSurfaceWheel`（原生 `ScrollViewer` 自己滚了 61.8），而同 demo 另几个点进了（`hit=LayoutPanel`）；卡片区稳定进。这动摇「挂在画布上就拦得住」这个前提。

### 15. 链接层的指针钩子挂在整页根上，必须按 overlay 边界过滤

`WorkflowLinkOverlay` 的 `InteractionSource` 在完整 Demo 里是整页 `ContentView` 根（`x:Reference Root`），侧栏与画布同在这个根里。原生 `PointerPressed` 钩子会收到侧栏按钮的按下，`ToOverlayPoint` 又把相对 overlay 的坐标算成负值照收，于是按下瞬间 `_interactionSource.Focus()` 把焦点抢走 —— 真实鼠标按住 100–150ms 时按钮 `Click` 不落地；同一刻 down+up 的合成点击仍会触发，快速探针会假通过。表现：点元素列表 Locate 只让 SEED 输入框获得焦点，HUD 不动。修法：`ToOverlayPoint` 在负坐标或超出 `Width/Height` 时返回 `null`（未排版时 `Width/Height <= 0` 仍放行）。侧栏的按下/悬停/滚轮不经过链接层。WinUI 的同源问题在表面宿主的 `OnLinkPointerPressed`（`IsWithinScrollViewer` 判门），见 [winui.md](winui.md) §三点六。

---

## 三、与其它家的刻意背离

1. **没有 `WorkflowCanvasTransformBehavior`。** MAUI 没有 `Viewbox`，且本家刻意不使用 `RenderTransform`：变换会污染槽位布局读到的 layout 位置（demo `NodeView.xaml.cs`：「Uses layout-only changes (no render transforms) so the slot-layout behavior's layout-position measurement keeps producing correct link anchors」）。平移由两处代码写几何承担：整块画布 `TranslationX/Y = Layout.ActualOffset`（`WorkflowSurfaceBehavior.cs` 的 `ApplyLayout`，画布级同级平移让节点/连线/网格同帧一致），每项落位由 `ViewHosting/ViewArranger` 写 `AbsoluteLayout.SetLayoutBounds`；Core 池只在物化时 arrange 一次，`ViewArranger` 还订阅节点 `Anchor`/`Size`，每帧合并一次重写。`view-layer.md` 的「变换绑定必须挂在 `DataTemplate` 根上」在 MAUI 上不适用。
2. **两个 demo（与模板产物）都是「一层」：共享的 `LinkView` 包一个 `WorkflowLinkOverlay`。** `WorkflowLinkOverlay` 是唯一边线宿主：画全部可见连线 + 唯一光带动画宿主 + 收指针。它保留一条跳过判据：**一条连线的曲线如果带着 `Visual` 被发布（视图调了 `PublishCurve(curve, this)`），这一层就跳过它**（`LinkOverlayDrawable.Draw` 里 `if (link.HitTarget()?.Visual is not null) continue;`，给「每线一视图」留的路，当前仓库没有视图走它）。
   - Trimmed：`ContentView` 包一个 `WorkflowLinkOverlay`（`Demo/Controls/Workflow/LinkView.xaml(.cs)`）；顶部注释写明 per-link GraphicsViews 在深缩放下超 Win2D 纹理上限、已移除。选择器只给 `NodeTemplate`，池只物化节点视图。
   - 完整版：`WorkflowView.xaml` 里一个 `WorkflowLinkOverlay`；选择器只给 `NodeTemplate`；overlay 画全部连线（含光带），不需要 `LinkTemplate`。
   两条路线共用同一个输入路由（`WorkflowInput.For(tree)`）与同一份命中几何（`HitTestVisibleLinks`）。**光带仍在 overlay**（`BandCentre`/`BandMix` 两个标量 + `Transition<WorkflowLinkOverlay>`，三段 450/700/450ms 结尾 `Repeat(int.MaxValue)`）；当前没有每线视图，改回每线视图要重付 §二·4 的 Win2D 纹理上限代价。
3. **流光颜色规则是「本色往白里提」，不是换色**：线体是静息暗线（本色 alpha 降到 55%），彗星每段由本色与白按在尾上的位置插值、透明度按位置平方衰减、再叠一层更宽更淡的光晕（`WorkflowLinkOverlay.cs` 的 `DrawComet`）。
4. **小地图拖动 = 按下的点直接成为视口中心，没有抓取锚点**：`WorkflowMinimapOverlay.cs` 的 `OnStartInteraction` 注释「与 Jalium 家一致」；导航计算在 Core `MinimapPipelineCore.NavigateTo`。
5. **节点拖拽按 TFM 分叉**：Windows 走原生 `PointerRoutedEventArgs`（`WorkflowNodeDragBehavior.cs` 的 `OnPlatformPointerPressed` / `OnPlatformPointerMoved` / `OnPlatformPointerReleased`），非 Windows 走 `PanGestureRecognizer`（同文件的 `OnPointerPressed` 等转发 + `OnPanUpdated`），并刻意不加 `PointerGestureRecognizer`（`Attach` 注释：它的 `PointerMoved/Released` 与 Pan 生命周期打架、没增益）。两边守卫都认 `IsDraggingNode`（`WorkflowSurfaceBehavior.cs` 的 `ApplyLayout` / `ApplyVisibleRegion`，拖节点时平移把锚点贴到当前位置，避免节点拖拽结束后平移跳一段）。
6. **插槽锚点写 `SlotAnchorFromCanvasLocal`**：本家 `WorkflowSlotLayoutBehavior.cs` 的 locator 报 `SlotCoordinateSpace.CanvasLocal`（`TryGetCenterRelativeTo` 走父链求和，`GetLeftInParent/GetTopInParent` 优先取 `AbsoluteLayout.GetLayoutBounds`，`Translation` 不在其中），量到的中心已是画布局部坐标；用 `SlotAnchorFromVisualCenter` 会减两次 `ActualOffset`，每条线整体偏移（`gui/maui.md` §Links — one overlay for the whole graph）。
7. **Windows 上原生 `ScrollViewer` 是被动的，且平移不走 manipulation。** `IsScrollInertiaEnabled = false` 且 `ManipulationMode = None`（`WorkflowSurfaceBehavior.cs` 的 `OnScrollViewerHandlerChanged`）：`TranslateX|TranslateY` 正是 ScrollViewer 做操纵滚动的两个轴，留着它们它就还是第二个滚动驱动者（实测松手后 60ms 从 423 跳到 186），平移改走原生指针事件，全树不需要 manipulation。
8. **平移用绝对锚点，不用每帧增量累积**：`SurfaceState` 的 `PanAccumulated*` / `PanAnchorTotal*` 在 `Started` 记一次锚，每次 `Running` 用 `anchor − (Total − anchorTotal)` 算绝对目标（`OnPanUpdated`），并让在飞的上一笔 `ScrollToAsync` 被取消（`PanCts`、`ApplyPanTargetAsync`）。读每帧实际 `ScrollX` 会闪回，累积逐帧增量会在被夹取的滚动下漂移（卡住再跳）。
9. **输入转发是「组件各自转发 + 已路由标记」，不是「表面在隧道相转发一次」。** 没有隧道路由相，节点/插槽处理器比链接层挂在 `InteractionSource` 上的钩子更早跑（平台事件从命中元素往上冒泡，越深越早），句柄只能由组件自己那次转发产出 —— 七个自带手势各读自己那份：
   - **节点 / 插槽**：`WorkflowNodeDragBehavior`（Windows `OnPlatformPointerPressed`、非 Windows `OnPanUpdated` Started）与 `WorkflowSlotConnectionBehavior.TryBeginConnection` 调 `WorkflowSurfaceBehavior.RouteComponentPress(view, 画布坐标)`，目标就是组件自己 —— 这是 `WorkflowInput.Chain` 里 `slot → node → tree` 那条链唯一的入口（只认连线的路由永远只答连线或空白）。非 Windows Pan 手势不给指针位置，锚点退回组件自己的 `Anchor`。
   - **平移**：Windows 在 `OnPlatformPanPressed` 自己转发（`RouteSurfacePress`，落点取指针在画布元素里的坐标）；非 Windows 的手势转发不出来，只能在 Started 读 `PeekRoutedPress`（由链接层转发过）。
   - **缩放**：只有 Windows 的 Ctrl+滚轮进路由（`OnZoomWheelChanged` → `RouteSurfaceWheel`）；非 Windows 捏合没有可对应的滚轮事件，不转发、也否决不了。
   「一笔只转发一次」由 `WorkflowSurfaceBehavior` 的两组静态登记保证：**按下**按树认（`RoutedPressTree` / `RoutedPressRegistered` / `RoutedPressMirror`，由链接层转发松手时 `ClearRoutedPress` 清）；**滚轮**按物理事件对象认（`RoutedWheelEvent` / `RoutedWheelRegistered` / `RoutedWheelMirror`）—— 先到者转发并登记、后到者读现成的（`RouteWheelOnce`）。滚轮的登记必须按事件认：按树时登记要由后到者消费才清，而普通滚轮只有链接层一条来者 ⇒ 登记没人消费、留到下一笔上把那一笔判成「已经路由过」而静默丢掉；一次物理滚轮必然是新实例，按事件认没有收尾问题。加第二次 `Route` 会让宿主一笔听见两次，还会多收一对 `Entered`/`Exited`。

---

## 四、改这里时最容易踩的坑

- **`ViewContainer.SetZOrder` 不能把宿主抬高的 ZIndex 写回基础层**：池化回收把 `ZIndex` 置为 `-100`，重新物化时 Core 会回调 `SetZOrder(view, 0)`；直接赋值会把已物化的选中节点从 `5100+layer`（越过 z=5000 选框 blocker）压回 0，组选后平移虚拟化一次就再也单独拖不动。只在当前层级不高于基础层（如 `-100` 回收态）时恢复，宿主选中视觉负责抬升。

1. **在平移期间抑制 `OnScrolled`** → 装饰器冻在请求值、松手跳（`WorkflowSurfaceBehavior.cs` 的 `OnScrolled`）。
2. **把 §二·6 与 §二·7 的写法则互相统一** → 一边自锁、一边松手跳。两处方向相反是刻意的。
3. **在 Windows 上把重同步信号换回托管 `SizeChanged`**（或让兜底与原生信号并存）→ 逐格端点弹跳（~10ms arrange 途中过冲；`WorkflowSlotLayoutBehavior.cs` 的 `Attach`、`TryInstallResizeSignal`、`OnNodeResized`）。
4. **删掉任何一处 NaN 守卫** → 最小后果是连线永久消失。`Viewport`/`Virtualize` 那条路上 NaN 会让整批 `VisibleItems` 被清空（`WorkflowSurfaceBehavior.cs` 的 `ApplyVisibleRegion` 注释：`NaN <= 0` 为 false，Core 的守卫抓不到）；小地图在 `WorkflowMinimapOverlay.cs` 的 `DrawMinimap` / `IsFinite` 与 `SafeDim` 里成组守卫；链接层在 `WorkflowLinkOverlay.cs` 的 `TryGetEndpoints` 出口判 NaN。
5. **给链接层或小地图加新视觉 DP 却不加 `propertyChanged` / 合并** → 改了属性不重画；不合并则一帧内多个 DP 写入各发一次 `Invalidate`（`WorkflowLinkOverlay.cs` 的 `ScheduleInvalidate` / `FlushInvalidate`；小地图 `MarkDirty` / `FlushInvalidate`）。`ApplyVisibleRegion` 一帧连写 6 个 DP（`WorkflowSurfaceBehavior.cs` 的 `ApplyVisibleRegion`），合并不是优化而是必需。
6. **去掉 `WorkflowLinkOverlay.InputTransparent = true`**（构造函数）→ 这层满屏盖在节点上会吞掉全部节点交互。它的 z 序靠 XAML 位置（装饰器内、`ScrollView` 之前，`TreeView.xaml` 的 `LinkView` 与 `ScrollView` 元素顺序），挪位置等于改层序。
7. **删掉 `x:Name="Root"`** → 链接层的 `WorkflowTree` 与 `InteractionSource` 是 `Source={x:Reference Root}` 的绑定（`TreeView.xaml` 根 `x:Name="Root"` 与 `Source={x:Reference Root}`），全部解析不到；`ScrollOffset*`/`ContentOffset*`/`RulerThickness` 绑的是 `PART_GridDecorator`（同文件 `Source={x:Reference PART_GridDecorator}`），不随 `Root` 一起失效（`gui/maui.md` §The connection preview and the wheel）。
8. **把隐藏视图从 `_layout.Children` 里 `Remove`** → 本家刻意保留子元素：`ViewContainer.Detach` 是空的，`Deactivate` 只写 `IsVisible=false` + `ZIndex=-100` + `BindingContext=null`；`Destroy` 才移除（默认策略不限回收，基本不会走到）。移除会触发昂贵的 MAUI 重排；隐藏视图仍在树上，遍历子元素时别假设看不见 = 不在。
9. **忘了取消在飞的滚动** → `PanCts` 漏取消，`ScrollToAsync` 会叠起来（`WorkflowSurfaceBehavior.cs` 的 `ApplyPanTargetAsync` 与 `SurfaceScroller` 里的清理）。
10. **删掉 `Refresh` 的 `IsRefreshing` 重入守卫** → 画布扩张 → `Refresh` → 再扩张的级联（`Refresh` 注释：每次扩张级联 2-3 次 Refresh，正反馈减速螺旋）。
11. **给链接层加「可见集之外也要补画」的兜底**（最典型是把全量 `tree.Links` 再拉回来做差分）→ 和其余六家分叉，而且不需要：新连线进可见集的时机就是 Core 的「量完才画」。
12. **`ViewArranger` 对连线的分支必须保持「不写 bounds」**（`ViewHosting/ViewArranger.cs` 的 `Apply` 里 `case ILinkComponent: break;`），改写会把盒子刷回默认尺寸，负画布局部坐标下的几何被整段裁掉。当前两个 demo 都用单 overlay（§三·2），不要恢复每线 `GraphicsView`（Win2D 纹理上限，§二·4）。
13. **合成输入：节点拖拽与连线手势只认 `SendInput` 的移动，`SetCursorPos` 驱动的都不生效。** 同一串动作换成 `SendInput`（harness 的 `moveto:`）后节点拖拽与橡皮筋立刻出来；用 `move:` 则看着像没反应 —— 而悬停（`PointerMoved` 钩子）又时好时坏，容易误判成坐标不对或功能坏。**验证拖拽类行为一律用 `moveto:`。**
14. **手势的 `PreventDefault` 只到「读得到句柄」。** 平移与节点/插槽的否决已生效；非 Windows 的捏合缩放没有可对应滚轮事件，否决不了；Windows 的 Ctrl+滚轮否决后要不要退回平台滚动，全仓七家还没拉平。Windows 的 `RouteSurfacePress` 必须在 `element.CapturePointer` **之前**读句柄（`WorkflowSurfaceBehavior.cs` 的 `OnPlatformPanPressed`）—— 否决了还去捕获，那一笔要走的宿主定制就拿不到指针。
15. **滚动条按下不进平移。** `OnPlatformPanPressed` 先沿 `e.OriginalSource` 找 `Microsoft.UI.Xaml.Controls.Primitives.ScrollBar`（`IsScrollBarPress`），命中就返回：平移句柄带 `handledEventsToo` 挂在表面元素上，滚动条的 `PointerPressed` 也会冒泡到这里，`CapturePointer` 一执行就把指针从滑块拇指抢走。

---

## 五、非 Trimmed demo 的连线层

本家与另外六家不同形：**连线不是视图**，是满屏 `GraphicsView` 一趟画完（§二·4）。本层只做两件平台的事：**把每条可见链的曲线按 canvas-local 发布给 Core 当命中几何**、**把指针/按键翻译成标准输入事件转发进输入路由**（`WorkflowLinkOverlay` 的 `AttachInteraction`）。命中裁决归 Core `input.Tree.HitTestVisibleLinks`（本层只提供坐标），高亮与删除归宿主/demo，右键请求由本层转发、菜单由表面弹；本层自己不算命中。非 Trimmed demo 的池因此不物化连线（数据源直绑 `Helper.VisibleItems`，由 §二·1 的入队过滤跳过），模板/demo 的 code-behind 没有一行过滤代码。

| 事 | 落点 | 依据 |
|---|---|---|
| 收输入 | DP `InteractionSource`（`View`）；宿主绑页面根，不绑这层自己 —— 这层 `InputTransparent` 且压在 `ScrollViewer` 下，收不到指针 | `WorkflowLinkOverlay.cs` 的 `InteractionSourceProperty`、构造函数 `InputTransparent = true`；`Examples/Workflow/MAUI/Demo/Controls/Workflow/WorkflowView.xaml` 的 `InteractionSource` 绑定 |
| 命中 | 本层绘制时把曲线按 canvas-local 发布（`PublishCurve`，不带 visual）；指针经 `RoutePointer`（`ToViewport` 的逆换算）转成同一坐标系，调 `input.Tree.HitTestVisibleLinks` 逐条判距，半径 `input.HitRadius`（默认 6，七家同一个 `DefaultHitRadius`） | `WorkflowLinkOverlay.cs` 的 `IDrawable.Draw`（`LinkCurve.BuildLinkCubic` + `PublishCurve`）、`RoutePointer`、`OnHoverMoved`；Core `LinkHitTestEx.DefaultHitRadius` |
| 高亮 | 本层没有每线可视对象，高亮归 demo `LinkHighlightLayer`：订树 helper 的 `Input.PointerEntered` / `PointerExited` 自己画光带，并在 `LinkRemoved` 上清旧像素（线被删时指针不动、收不到 `Exited`） | `Examples/Workflow/MAUI/Demo/Controls/Workflow/LinkHighlightLayer.cs` 订 `PointerEntered` / `PointerExited` / `LinkRemoved` 那段（Trimmed 同形） |
| 删除 | 本层只把 Delete 键翻成 `KeyEvent` 路由进输入面（`OnSourceKeyDown`，仅当 `input.HoveredLink` 非空）；执行归 demo —— 订树 helper 的 `Input.KeyDown` 执行 `link.DeleteCommand`。`KeyUp` 也路由（`OnSourceKeyUp`，无悬停筛选） | `WorkflowLinkOverlay.cs` 的 `OnSourceKeyDown` / `OnSourceKeyUp`；`Examples/Workflow/MAUI/Demo/Controls/Workflow/WorkflowView.xaml.cs` 与 Trimmed `TreeView.xaml.cs` 里订 `Input.KeyDown` 的处理器 |
| 菜单 | 本层不懂菜单：右键（或非 Windows 长按）翻成 `PointerPressed(Right, …)` 发进输入路由，表面（适配器）订它自己弹。表面按附着属性 `LinkMenuKey` 从模板声明的 `LinkContextMenu` 资源取菜单、按 `RulerBand + 锚点 + 内容偏移 − 滚动偏移` 定位、弹出，`Opened`/`Closed` 由表面置/放 `input.IsSuspended`。菜单那条线离开 `tree.Links` 时树报 `LinkRemoved`，表面按 `ReferenceEquals(state.MenuLink, link)` 收自己那份弹窗 | `WorkflowSurfaceBehavior.cs` 的 `LinkMenuKeyProperty`、`WireLinkMenu`、两条 `ShowLinkMenu`（Windows / 非 Windows）、`DismissLinkMenu`、`LinkRemoved` 处理；`WorkflowView.xaml` 的 `LinkMenuKey`；`WorkflowLinkOverlay.cs` 的 `OnPressed` / `OnLongPressTick`（本层转发） |
| 取焦点会不会带滚画布 | **不会** —— `Focus()` 打在 `InteractionSource`（页面根）上，而它是画布 `ScrollView` 的祖先；WinUI 的 bring-into-view 只从焦点元素往上冒，画布那个 `ScrollViewer` 不在那条路上 | `WorkflowLinkOverlay.cs` 的 `FocusHoveredLink`、`OnPressed`；`WorkflowView.xaml`（`Root` 是 ContentView 根，`PART_ScrollViewer` 在它里面） |

1. **Windows 上不能用 `PointerGestureRecognizer` 收悬停**：挂上去之后 `PointerMoved` 一次都不来（同一次会话改成 `AddHandler(UIElement.PointerMovedEvent, …, handledEventsToo: true)` 挂到同一个 `ContentPanel` 上立刻就有）。`AttachPlatformHooks` 走原生路由事件，`PointerGestureRecognizer` 只留在 `#if !WINDOWS`（`AttachInteractionSource` 的非 Windows 分支，moved 回调 `OnGesturePointerMoved`），与 `WorkflowNodeDragBehavior.cs` 的 `Attach` 注释一致。
2. **`FocusHoveredLink` / `OnPressed` 里仍 `Focus()`，但它已降级为第二道保险**：主修法是结论 7 把键盘钩子挂到窗口根，键路由不依赖焦点；保留 Focus 是为「选中要能立刻接住 Delete」，而 `Focus()` 打在页面根上（画布祖先），代价只是一次不可见的焦点移动。
3. **非 Windows 的菜单手势是长按，不是右键**：`#if !WINDOWS` 下左键按下起一个非重复定时器（`LongPressDelay = 500` ms；位移超过 `LongPressMoveSlop = 8` 设备无关单位或松开就取消计时，`OnGesturePointerMoved` / `OnGesturePointerReleased`）。到点 `OnLongPressTick` 发一个合成右键 `PointerEvent(Pressed, canvasLocal, Right)`；Windows 右键即弹原生 flyout。右键按下不走长按。
4. **菜单一开的那发 `PointerExited` 由输入路由挡**：本层 `_hoverExitedHandler`（Windows）与 `OnGesturePointerExited`（其它平台）只在指针离开源元素后调用 `OnHoverExited` 发 `Exited`（位置仍在源元素 bounds 内则忽略，子元素之间移动不误发）；挂起由输入路由认 `IsSuspended`，`WorkflowInput.ApplyDefault` 在 `IsSuspended` 时直接返回、不改指针目标（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Events/WorkflowInput.cs` 的 `ApplyDefault`）。挂起/恢复由表面报（`WorkflowSurfaceBehavior.cs` 的 `ShowLinkMenu` / `DismissLinkMenu`）。本层没有 `_menuOpen`，平台侧也没有 `IsSuspended` 守卫。菜单不得比它作用的连线活得久由树 `LinkRemoved` 实现（`Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Components/Helpers/ITreeHelper.cs` 的 `LinkRemoved`、`Templates/Helpers/TreeHelper.Generic.cs` 的 `LinkRemoved`）：表面按 `ReferenceEquals(state.MenuLink, link)` 判定后收弹窗 —— Windows 调 `state.OpenFlyout.Hide()`，非 Windows 走 `DismissLinkMenu(state)`；收起照常复位 `IsSuspended`。
5. **菜单条目来自声明资源，接线与呈现都在适配层**：模板/demo 在 XAML 声明 `LinkContextMenu`（`WorkflowView.xaml` 的 `LinkMenuKey="LinkContextMenu"` + 资源 `MenuFlyoutItem Text="Delete" Command="{Binding DeleteCommand}"`），表面按这个键取菜单。弹出分两路：
   - Windows：把声明条目翻成原生 `Microsoft.UI.Xaml.Controls.MenuFlyout`（`BuildPlatformMenu`）再 `ShowAt` —— 只有原生 flyout 能在指定点弹；flyout 记在 `state.OpenFlyout`（`Hide()` 用它，`Closed` 里清掉），`state.MenuLink` 也置上，供 `LinkRemoved` 用。
   - 非 Windows：没有跨平台点弹出物，把同一声明物化进适配器自建的浮层（`EnsureLinkMenuLayer`：建 `Grid`（scrim + `Border`）挂到装饰器最近一层 `Layout` 上，条目填进 `state.LinkMenuItems`，用算出的 `Margin` 定位）。模板与两个 demo 的 XAML 里没有 `PART_LinkMenuLayer` —— 那层呈现归适配器。收起只有 `DismissLinkMenu(state)` 一条路：用户选择、点 scrim、树的 `LinkRemoved` 都走它。
   浮层的局限是设计取舍：它是宿主 Layout 子元素、不是窗口级弹出物（没有平台样式与键盘语义）；`Margin` 只在负值时夹到 0、不做贴边翻转；`MenuFlyoutSubItem` 会被 `case MenuFlyoutItem` 吃掉、当平铺按钮渲染，嵌套项不展开。没有 `ShowDefaultContextMenu` / `ShowDeleteMenu` 那套内置删除连线 —— 条目就是用户在资源里写的那些。
6. **悬停取焦点不会带滚画布（Avalonia 那条缺陷在本家不存在，实测）**：画布滚到非零偏移（HUD 读作 `视口(画布) 320, 195`）后，`Focus()` 走 5 轮外加 3 秒连打，滚动在同一回合 / +250ms / +750ms 三处一位没动；真指针 hover 同样一次没动，而选中确实生效（截图里同一条线从静息蓝 `#CC38BDF8` 变成选中白 `#FFFFFFFF`）。原因见上表：焦点元素是画布的祖先。反例（说明检测看得出「焦点带来的滚」）：往 `PART_Canvas` 里塞一个 `Entry` 放在 (2400,120) 再 `Focus()`，画布同一回合从 `320,194.667` 跳到 `1292.667,148` —— 这条 `ScrollView` 的「焦点就滚」是开着的。节点卡里的输入框仍该滚进来，不需要关掉自动滚进视口。同一轮验了 Delete 没退化。
7. **键盘必须挂在「窗口根」上，不能挂在交互源上**。症状：悬停 → Delete 能删；点一下连线再按 Delete，无声无息。根因：键事件只从焦点所在元素往上冒，平台处理按下时会把焦点挪到被点元素上，钩子挂在交互源上时焦点离开那棵子树之后 Delete 不经过它，且不报错。修法（`WorkflowLinkOverlay.cs` 的 `AttachKeyHook` / `TryUpgradeKeyHook`）：把 `KeyDownEvent` 挂到 `element.XamlRoot.Content`（窗口根），`XamlRoot` 在 Attach 那一刻**还是 `null`**；重试交给 `TryUpgradeKeyHook`（dispatcher 上最多 30 次，并在 attach / 悬停 / 按下 / 滚轮各触发一次），拿不到窗口根时 `AttachKeyHook` 回退到 `sourceElement` 交互源。`handledEventsToo: false` 保持不变 —— 聚焦的输入框吃掉 Delete 改自己光标时必须让它赢。`KeyUp` 与 `KeyDown` 同址同策略：同挂窗口根、`OnSourceKeyUp` 与 `OnSourceKeyDown` 同形但不置 `Handled`、不筛悬停 —— 另外六家都无条件上报。实测按 Delete / Escape 各上报一次。`OnPressed` 对左右键都转发（Windows 读 `PointerPointProperties`，非 Windows 用 `ButtonsMask`）。
   demo 侧的订阅要按「树实例」去重，而且要用一张集合（`Examples/Workflow/MAUI/Demo/Controls/Workflow/WorkflowView.xaml.cs` 的 `HashSet<TreeViewModel> ProbedTrees`）：demo 会话会换好几轮（A → B → A），只比「上一棵」的话回到 A 时会再订一遍 ⇒ 同一棵树上挂两个订阅，每笔输入送达两次。这是 demo 写法，不是适配器契约。

**`InputTransparent = true` 不能去掉**（§四·6）；**命中半径放大会让画布空白处每次移动都命中某条线**（Core `LinkHitTestEx.DefaultHitRadius = 6d`）。

---

## 六、demo 的界面控件放在哪：`MainPage` 是裸宿主

`Examples/Workflow/MAUI/Demo/MainPage.xaml` 只是满屏宿主（`<controls:WorkflowView x:Name="WorkflowSurface" Session="{Binding DemoSession}" />`）；demo 自己的命令与整条侧栏都在被它托管的 `Controls/Workflow/WorkflowView.xaml` 里。新控件放 `WorkflowView.xaml`，处理器放它自己的 code-behind（XAML 的 `Clicked` 处理器必须声明在写出这个名字的那个 XAML 文件的 code-behind）。会话经 `WorkflowView.Session` 传入（`MainPage.xaml.cs` 显式设 `_demo`，不等绑定）。节点卡（`Controls/WorkflowNodeCard.cs`）的上下文只有节点 VM，门与检查点是会话级的。

---

## 七、松手回弹：原生 `ScrollViewer` 是第二个滚动驱动者

非 Trimmed demo 拖动画布，松开鼠标后画布弹回一段（Trimmed 无此问题）。探针日志：`PAN released now=(423,171)` → `SCROLLED (423,153)` → `SCROLLED (186,153)`；适配器自己的三处滚动一处没跑，是原生 ScrollViewer 在手势结束时把它自己累积的操纵偏移补上。实测去掉 `BackgroundColor="Transparent"`、关掉居中、`ManipulationMode = Scale`（回弹没了但平移也失灵，drag 7.6 → 0.2）、保留 Translate + `ScrollMode = Disabled`、把 Translate 给画布、画布给 Translate + ScrollViewer 给 `None` 都无效 —— 它响应的是冒泡到它身上的 manipulation 事件，与管理它自己的 `ManipulationMode` 无关：只要树里还有 manipulation，它就会滚。

修法：Windows 上平移改走原生指针事件（`PART_SurfaceBorder` 平台元素上的 `PointerPressed/Moved/Released/CaptureLost`，与 `WorkflowNodeDragBehavior` 的 Windows 分支同套路），整棵树不产生 manipulation，ScrollViewer 才设成 `ManipulationMode = None`。非 Windows 仍走 `PanGestureRecognizer`。效果：非 Trimmed 松手后位移 6.7–8.3 → **0.4–0.5**（彗星动画的噪声地板），Trimmed 不变（0，且平移照常）。`ApplyPanTargetAsync` 从原 `ApplyPanAsync` 里抽出，两条路径共用夹取/扩张/应用。

- **`StateProperty` 挂在宿主 `ContentView` 上，不在 press source 上**：照 `WorkflowNodeDragBehavior` 的样子在处理器里读 `view.GetValue(StateProperty)` 对那个 Border 恒为 null ⇒ 钩子静默不装、平移全死且不报错。改成订阅时用 `Dictionary<View, SurfaceState>` 登记。
- **绝对目标的写法必须与手势路径同形**：越界重锚时核心写 `PanAnchorTotal* = total`，目标写成 `anchor − (total − anchorTotal)`；写成 `anchor − total` 会在每次重锚后再叠加一遍行程（实测同一次指针位移下 desired 1601 → 2001 → 2401，画布飞出几个屏）。
- **测量陷阱**：探针里「值变了吗」的守卫若写成 `Math.Abs(x - NaN) > 1`，第一次调用就永远不记录（NaN 比较恒 false，哨兵永远是 NaN）；哨兵用 `double.MinValue`。

---

## 附：未验证 / 不确定的

- §二·4 的「~16k 设备像素」是代码注释里的数字（`WorkflowLinkOverlay.cs` 类文档），没有在本仓库实测复现；它是原生 Windows 侧的限制，Android/iOS 上这一层的必要性未被单独验证。
- `WorkflowMinimapOverlay` 在非 Windows 平台上的拖拽路径（父级 `PointerGestureRecognizer` 越界跟踪，`SubscribeParentGestureCapture` / `OnParentPointerMoved`）只有代码依据，没有运行期验证记录。
- 本家没有 `WorkflowGridDecorator`（§一），「装饰器的 `RulerBand` 必须转发给虚拟化 inset」由 Core `SurfaceMetricsPush.PushGrid` 做（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Surface/SurfaceMetricsPush.cs` 的 `SetVirtualizeInset`），`WorkflowSurfaceBehavior` 在 `ApplyVisibleRegion`/`ApplyLayout` 推指标；实测只在 demo 装饰器上进行。

### 跑真 demo 时的两个事实

- **合成指针输入必须走 `SendInput`**：`SetCursorPos` 能把光标挪过去，但 WinUI 不为它派发 `PointerMoved` —— 按钮不亮、hover 不触发，看起来像功能的锅。同一段测试改用 `SendInput`（`MOUSEEVENTF_MOVE|ABSOLUTE`）立刻正常。
- **同时跑着别家的 demo 时**，压在下面的窗口收不到指针：测前把自己窗口抬到最上（`SetWindowPos` 带 `HWND_TOPMOST`），不然点击与移动全落到别人窗口。`SetWindowPos` 的 `HWND` 形参必须按指针宽度传（ctypes 不声明 argtypes 会把 `-1` 当 32 位传，调用静默失效）。`WindowFromPoint` 给的是最深的子窗口，WinUI 会在顶层窗口下挂子 HWND —— 判归属用 `GetAncestor(hwnd, GA_ROOT)`。
- **别家的注入式测试也在驱动同一个物理指针**：光标会被抢走；「悬停选中」这类断言必须先断言应用收到了指针（读 overlay 的 `_lastPointer`），不这样做会把「输入没到」误判成「功能坏了」。本家 §五·6 的结论有三路互证，不依赖任何单次 hover。

## 原生输入控件与收起

- 平台平移与连线悬浮层不能抢占原生输入控件：`OnPlatformPanPressed` 先跳过 `IsInteractiveSource`（按钮、TextBox、ComboBox/Picker、ToggleSwitch、RangeBase、DatePicker、TimePicker），`WorkflowLinkOverlay._pressedHandler` 的同名判断也把这些控件排除出焦点抢占；否则 Picker/ComboBox 的按下一到手就被捕获或焦点被移走，下拉框展不开。Minimap 的交互元素由 `WorkflowMinimapOverlay` 登记，`WorkflowMinimapOverlay.IsMinimapSource` 让来自小地图的指针事件不进连线/选择路由。
