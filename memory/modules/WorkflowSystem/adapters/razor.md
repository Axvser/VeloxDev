# WorkflowSystem — Razor (Blazor) 适配器

> 契约、七角色与注册位置见 [../extension.md](../extension.md) §3.9 / §4.3；逐角色做法见 `skills/veloxdev-create-workflow/references/practices/view-layer.md` 与本家 `references/practices/gui/razor.md`。连线交互规则见 [../architecture.md](../architecture.md) §3.6。
> 代码：`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/`（组件）、`WorkflowSystem/Input/`（`RazorInputMapper.cs` / `PointerInputPacket.cs` / `PointerHitResult.cs`）、`Scripts/veloxdev.workflow.ts`（唯一 JS 源码，构建为忽略的 `wwwroot/veloxdev.workflow.js`）与 `wwwroot/veloxdev.workflow.css`。下文裸文件名相对 `AttachedBehaviors/`。
> **输入映射**：平台到标准输入的翻译在 `RazorInputMapper.cs`；`WorkflowSurfaceBehavior` 只留原生事件、命中与手势，`RoutePointerAsync` 保持视口坐标的公开签名。**组件参数就是 API 面**，见各组件的 `[Parameter]`。
> 七个视图角色都是组件。Core/C# 拥有几何、偏移、夹取、命中与提交顺序；浏览器层只做 DOM 测量、属性写入、pointer capture、同步 `preventDefault` 与回调转发。

---

## 一、契约成员在这家的对应物

| 契约里的东西 | 这家的对应物 | 平台原因 |
|---|---|---|
| 附着属性 / `PART_*` 命名 | **组件 + `[Parameter]` + `RenderFragment`**（`WorkflowSurfaceBehavior.razor.cs` 的 `[Parameter]`：`ScrollViewerId` / `CanvasId` / `GridDecorator` / `Minimap` 等） | Blazor 没有附着属性系统与可附着的元素树；别家写 `behaviors:WorkflowXxx.IsEnabled="True"`，这里写 `<WorkflowXxx IsEnabled="true">…</WorkflowXxx>` |
| 按 `x:Name` 找画布 / 装饰器 | 直接传 `ScrollViewerId` / `CanvasId`；装饰器与小地图以 `RenderFragment` 传入 | 服务端没有名字作用域；`@ref` 拿到组件实例，不是元素 |
| 视图池 `ViewPool.TemplateSelector` | `ViewPool.ItemTemplate` + 消费方自己 `@switch` 派发（`ViewPool.razor.cs` 的 `ItemTemplate`）；渲染器原生，不接 Core `ViewSourcePipelineCore`（§二·7） | 没有 DataTemplate 选择器；渲染器拥有视图实例与树成员 |
| 插槽几何用 `SlotAnchorFrom*` | `initSlotLayout` 测量槽位中心并回传 `SlotMeasurementBatch`；C# `WorkflowSlotLayoutBehavior.OnSlotMeasurementBatch` 喂 `SlotLayoutPipelineCore`（locator 报 `SlotAnchorFromCanvasLocal`），Core 决定 0.01 容差、NaN 首写、图层保留与完整性认证 | 量像素发生在浏览器；适配器不直接调三件套，Core 写回规则仍生效 |
| 节点/插槽/连线重渲染订阅 | 在 `WorkflowSurfaceBehavior.razor.cs`（`SyncTreeSubscriptions` / `SubscribeTree` / `UnsubscribeTree` + 逐节点订阅），按模型实例换树；不放在 `workflow-tree-view` code-behind | Blazor 没有数据绑定自动刷新 |
| 表面/装饰器/小地图的交换通道 | `SurfaceViewportFeed`（Core 类型）经 `CascadingValue` 下发；`Publish(viewport, metrics)` 同时带 `SurfaceMetrics`；`WorkflowGridDecorator` / `WorkflowMinimapOverlay` / demo `InfoOverlay` 订阅 `Changed` 并读 `Current` / `CurrentMetrics` | 别家同一控件树同步重绘；这家要一个不拖动节点子树的廉价刷新通道 |

---

## 二、平台硬限制与由此产生的做法

### 1. 服务端没有元素也没有像素 → DOM 测量在 JS，决策在 C#

Blazor Server 的 C# 进程里没有 DOM。做法：

- **稳定 id 往返**：`WorkflowRuntimeIds` 按引用身份发 `Guid`（`WorkflowRuntimeIds.cs` 的 `Ids` / `Get`；反向索引 `ById` 是 `Dictionary<string, WeakReference<object>>`，每 4096 次发号清扫死项），元素写 `data-veloxdev-node-id` / `data-veloxdev-slot-id` 与 `data-veloxdev-layer`。JS `hitTargetOf` 沿 `elementFromPoint` 祖先链取回 id/layer，C# 用 `TryFind` 换回组件。id 必须跨重渲染稳定，键是组件实例而不是位置。
- **输入用一个 typed pointer 包**：`initSurface` 在 `.veloxdev-wf-scroll` 上监听 `pointermove/pointerup/pointerleave`，一次算好 canvas-local 坐标、DOM 命中 id/layer、按键/修饰位与视口快照，随 `PointerInputPacket` 调 `[JSInvokable] OnPointerInput`；`WorkflowSurfaceBehavior` 经 `RazorInputMapper` 路由，每笔移动不带 `toCanvasLocal` 往返。移动包按 8ms 前沿 + rAF 尾合并；`pointerup`/`pointerleave` 先冲刷待发包。悬停目标变化发 `Entered`/`Exited`，离表面发 `Exited`（目标为空时 C# 用 `input.PointerTarget` 收尾）。`onUserPointerDown` 对 canvas 内非节点/插槽/输入控件/原生滚动条的按下设 scroll 元素的 DOM pointer capture；`e.buttons !== 0` 的移动只更新命中不发送 `Entered`/`Exited`；`pointercancel`/`lostpointercapture`/blur 释放并补 `Exited`。
- **右键命中**：Blazor `@oncontextmenu` 仍在表面根（`preventDefault` 压掉原生菜单）；`OnSurfaceContextMenu` 记录菜单坐标后经 JS `resolvePointerHit` 一次取回局部坐标、节点/插槽 id 与图层，再走 `RouteContextMenuAsync`。认不到节点/插槽才回退 `HitTestVisibleLinks`；`ShowLinkMenu` 只对 `ILinkComponent` 且 `LinkMenu` 非空打开。
- **测量与调度的分工**：`initSlotLayout` 用 `ResizeObserver` + `childList` `MutationObserver` + 窗口 resize + 帧确认调度 DOM 测量，凑成 `SlotMeasurementBatch`（`epoch/frameId/requestId/nodeId/expectedSlotCount/hostWidth/hostHeight/slots[]`）；时间/顺序由 Core `SlotLayoutPipelineCore` 的 stamp 认证，JS 只报事实。
- **表面帧**：`WorkflowSurfaceBehavior.BuildFrame` 用 Core `WorkflowSurfaceFrameBuilder` 组 `WorkflowSurfaceFrame`（`frameId`/`epoch`、`translate = rulerReserve + ActualOffset`、`extent`、滚动目标、节点折叠几何 + `cardScale`、连线最终 `cubicPath`/`polylinePath`）。JS `applySurfaceFrameToState` 在一个同步任务里写 host 尺寸、内容/网格/轴平移、节点包装样式、路径 `d`、scroll 与标尺；`epoch` 不匹配或 `frameId` 不新的帧直接丢弃。
- **缩放槽位锚点**：`OnWheelZoom` 在 `layout.Scale` 之后、组帧之前调 `PredictSlotAnchors`，按每个槽位最近实测缩放（`RecordSlotAnchorScale` 记录）把模型 `slot.Anchor` 折到新尺度；Blazor 模板重渲染与帧因此同尺度。

### 2. DOM 分区与单写者

Blazor 重渲染是异步的；服务端模型状态可能晚于浏览器已应用的帧。分区：

- 画布宿主（`veloxdev-wf-canvas-host`）像素尺寸只由 JS 写（`applySurfaceFrameToState`）；内容层 `left/top = rulerReserve + ActualOffset`，网格/轴线同帧由帧平移；C# 不写这些属性。
- 标尺刻度层的 transform 只由 JS `applyRulerPosition` 写：`translate = frame.translate − scroll`，与 `WorkflowGridDecorator` 的 `EnsureWindow` 世界起点公式一致。`WorkflowGridDecorator.razor` 的 `.veloxdev-wf-ruler-inner` 不带 C# transform，重渲染不能改写实时位置。
- 小地图视口块与节点矩形的 `x/y/w/h` 由 C# 算好，`setMinimapViewportRect` / `setMinimapNodeRect` / `applyMinimapNodeRects` 只写 SVG 属性；`MinimapNodeLayer` 只在挂载/层重建或 `Fill`/`RadiusCss` 变化时重渲染。
- `WorkflowSurfaceBehavior.UpdateViewportMetrics` 从 `OnSurfaceMetricsMeasured` 的 DOM 事实构造 `SurfaceMetrics`（`BuildSurfaceMetrics`），`SurfaceMetricsPush.PushViewport` 写树视口与 `ViewportOffset`，`_feed.Publish(_viewport, metrics)` 送给装饰器和小地图。
- 帧写入后的 300 ms 守卫（`GUARD_TAIL_MS`，`ensureGuard` / `reconcileGuard`）：MutationObserver 把窗口内被迟到 Blazor 渲染改写的节点包装样式与 `d` 覆写回最新帧值；真实 `pointerdown` 调 `clearGuard`。

### 3. 异步重渲染与乱序 → 帧身份 + 缩放事务

Blazor Server 的组件渲染是独立 SignalR 消息，可能晚到或交错。本家的处理：

1. **`WorkflowGeometryScope`**：`OnWheelZoom` 全程持 `WorkflowGeometryScope.Zoom()`（`AsyncLocal<int>` 深度计数，`IsZooming` 期间 `WorkflowNodeDragBehavior.OnNodePropertyChanged` 等几何写手返回）；一个表面实例一个 `_epoch`，帧带单调 `_frameId`。
2. **一次手势一个帧**：`ZoomCoreAsync`（`OnWheelZoomRequest` 是带否决路由的入口，`OnWheelZoom` 是旧入口）把合并后的净滚轮折算 `WorkflowSurfaceMath.NextZoomScale`，按 `ZoomCenter` 两分支都算好枢轴/`EnsureNegativeCover`/夹取，构建一个含全部节点与连线路径的帧，`await ApplyFrameAsync(frame)`；到 0.1/10 边界时不建帧。JS 在发请求前 `armZoomGuard` 用当前 DOM 几何预装守卫：缩放引起的 Blazor 重渲染可能先于帧到达，守卫把它覆回旧几何，帧落地再换成帧几何。
3. **滚轮合并在 JS**：`initWheelZoom` 用 `pending` 累加净增量、一次 `OnWheelZoomRequest`（请求带突发首笔的局部坐标/修饰位/命中 id；C# 先路由 `Wheel` 否决，未否决再进 `ZoomCoreAsync`——一次往返完成裁决与缩放）。`initWheelScroll` 与它按 `ctrlKey` 互斥，一笔物理滚轮只路由一次（§三点五）。
4. **偏移网格**：`RazorSurfaceScrollHost` 实现 `ISurfaceScrollHostOffsetGrid`（步长 1，与管线默认一致），overflow 目标在写入前对齐到整数 CSS 像素，使服务端返回的视口增量与浏览器 `scrollLeft/scrollTop` 一致，组跟随滚动消除了亚像素来回抖动。
5. **按下裁决与双击计数**：空白画布的按下经 JS `RequestPressVerdict` 路由到 `WorkflowSurfaceBehavior`，右键空白经 `RouteContextMenuAsync` 路由；两条路径都用 `WorkflowClickTracker` 合成 `ClickCount`（同按钮 500ms/4 单位内递增），`NodeSelectionViewModel` 因此能收到 `ClickCount >= 2` 并在不区分左右键的情况下清空组选。节点/插槽按下由各自组件经 `RouteComponentPress` 路由。
6. **节点拖拽**：JS 乐观移动 wrapper、pointer capture、rAF 合并，返回的 `WorkflowSurfaceFrame` 带 `WorkflowNodeDragFrame`（`sessionId/nodeId/accepted/active`）；拒绝的移动回滚并结束手势；`data-veloxdev-dragging` 标记拖拽中 wrapper。初始帧经 `BuildContentGeometry` 带全量节点/连线控制点；拖拽中 JS 用最近帧控制点对相连连线做临时端点/控制点预览（`linkPreviews`），返回帧到达后同步基准并替换或清除预览；`setNodePosition` 外部移动（组选拖动、撤销等）按 rAF 合并，用插槽 DOM 中心生成同样预览，只有端点匹配的连线帧或带节点载荷的帧才清除它。组选由宿主在句柄/选中 wrapper/选择框打 `data-veloxdev-group-drag`/`data-veloxdev-group-selected`/`data-veloxdev-selection-frame`，JS 按下即同步平移节点与选择框并同步刷新连线预览；`setNodePosition` 到达服务端权威位置（含 overflow 自动滚动追随后）时，把权威位移扣除当前指针乐观位移记入 `baseLeft/baseTop` 并立即更新 wrapper DOM，守卫观察器收到 Blazor 写回的选择框样式也同样 rebase 后保持权威位置，因此 Pointer 静止时持续溢出滚动也能刷新组位置。

### 4. 跨进程编组没有失败信号

circuit 一导航就销毁，JS 回调、`_dotNetRef`、定时器仍在。每个组件在 `DisposeAsync` 里逐句 `try/catch` 关 JS 句柄与 `DotNetObjectReference`（`WorkflowSurfaceBehavior.DisposeHandleAsync`、`WorkflowMinimapOverlay.DisposeAsync` 等）；表面与行为组件共享的 `WorkflowJsModuleHandle` 由表面释放。`WorkflowMinimapOverlay` 有 `volatile bool _disposed` 守卫异步 16 ms 去抖回调（`RebuildAfterThrottleAsync`）。

### 5. 滚轮方向、视口往返与导航

- **方向**：浏览器 `deltaY` / `deltaX` 在 JS `wheelPixels` 归一为像素；`RequestWheelScroll` 传 `deltaX` 向右为正、`deltaY = -px.y`（远离用户为正），与 Core 约定一致。Core `SurfaceScrollerCore.ScrollBy` 对横轴按加、纵轴按减落到滚动偏移（`RazorSurfaceScrollHost.WheelProfile = FromPixels(120,120)`）。`OnWheelZoom` 的 `wheelDelta` 正 = 放大（比例缩小）；JS `pending += e.deltaY > 0 ? -120 : 120`。
- **普通滚轮一跳**：`initWheelScroll` 同步 `preventDefault()` + `stopPropagation()`，先过 `innerScrollerHasRoom`，先 `applyLocalScrollPrediction` 让 DOM 当笔跟手，再把增量合并进「一次一请求」的泵调 `RequestWheelScroll`；C# 路由 `Wheel`，无人 `PreventDefault` 时经 Core `ScrollBy` 生成 `WorkflowWheelScrollResult.Frame` 随返回值交回，JS 当场 `applySurfaceFrame` 并对在飞期间新到的 pending 增量重新预测。宿主置 `PreventDefault` 后经 `WorkflowInput.Scroller` 自己滚（Shift+滚轮走这条）；被否决（无帧）时 JS 调 `CaptureSurfaceFrame` 取权威帧覆盖本地乐观滚动，`RequestWheelScroll` 的 `Shift+wheel` 实测仍得 `scrollLeft = 120`、`scrollTop = 0`。
- **视口恢复**：`SurfaceViewportRestoreCore.Capture` 换树时抓取 `ViewportOffset + ActualOffset`；`OnAfterRenderAsync` 用 `GetPendingOffset` 把首帧 scroll 直接落在恢复位置，`SurfaceViewportRestoreCore.Schedule` 经 `RazorViewportRestoreHost` 走同一条帧路。`SurfaceMetricsPush.PushViewport` 持久化 `ViewportOffset = scroll − ActualOffset`（物理滚动口径）。
- **居中导航**：`CenterOnAsync` 经 `SurfaceScrollerCore.CenterOn(localX, localY, RulerReserve, RulerReserve)`，越界由 `ClampScrollOffset` 写模型 `NegativeOffset`/`PositiveOffset`，再下发帧。
- **小地图导航**：`WorkflowMinimapOverlay.OnMinimapPointerInput` 驱动 Core `MinimapPipelineCore.PointerPressed/Moved/Released/CaptureLost`；`RazorMinimapViewportHost` 以逻辑滚动（物理滚动 − 表面 `RulerReserve`）和表面模型上限喂 Core，`ApplyScroll` 调 `WorkflowSurfaceBehavior.ApplyMinimapScroll` 走同一帧路，模型越界与视口持久化保持一致。独立小地图回退 `OnMinimapAreaMeasured` / `OnMinimapScrollRange` 与 `scrollToPosition`。

### 6. 手势的 `PreventDefault` 裁决、pointer capture 与焦点

四个自带手势（平移、节点拖动、插槽连线、缩放）尊重 `WorkflowEventHandle.PreventDefault`：

- **先问再动手**：JS 起手势前调 `RequestPressVerdict`；Ctrl+滚轮把否决路由合并进 `OnWheelZoomRequest`（`RequestWheelVerdict` 保留为独立裁决入口）；表面、节点、插槽各有一个 `[JSInvokable]`，节点/插槽走 `RouteComponentPress`（目标就是组件自己的模型），表面走 `RoutePress`（先用 `targetId` 认节点/插槽，再回退连线命中）。`pressWhenAllowed` 挂一次性 `mouseup`，裁决返回前已松开就不起手势；`initSlotConnection` 用 `releasedEarly/cancelledEarly` 同样处理。
- **pointer capture**：节点拖拽/插槽连接用浏览器 `setPointerCapture`，并在开始时发 `PointerInputPacket(Kind=CaptureGained)`、结束/取消/`lostpointercapture`/blur 时发 `CaptureLost`；表面 `OnPointerInput` 在 `WorkflowInput.IsPointerCaptured` 为空时 `CapturePointer(_surfaceCaptureOwner)`，松开前释放；宿主已持有捕获（如 demo `NodeSelectionViewModel` 的常驻捕获）时表面不抢、不释放。捕获期间 JS 抑制表面 hover 移动包，`CaptureLost` 用 `Exited` 收尾当前指针目标。
- **悬停焦点**：`RoutePointerLocalAsync` / `OnPointerInput` 之后 `FocusHoveredLinkAsync` 只在 `input.HoveredLink` 变化时 `FocusAsync(preventScroll:true)`（`HoverFocusRequestCount` 供无头断言）。
- **槽位连线松手**：`OnSlotConnectionRelease` 先 `Surface.ReleasePointerCaptureForGesture()` 再 `RouteComponentRelease` 路由一次 `Released`；`Connecting` / `ReceiveConnection` 仍是最终裁决。`OnSlotConnectionMove` 与 `OnSlotConnectionRelease` 的候选/落手目标共用 `SlotHitTestEx.HitTest`，DOM 槽位 id 只作未测量槽位回退。
- **运行时开关**：表面在 `OnParametersSet` 记录 `IsEnabled` / `ZoomEnabled` 变化，`OnAfterRenderAsync` 经 `InitializeSurfaceAsync` / `TeardownSurfaceAsync` / `SyncWheelZoomAsync` 重接句柄；其余行为组件仍是首帧读一次。
- **代价**：Blazor WASM 下 await 可忽略；Blazor Server 下是一次 SignalR RTT，手势 DOM 起步晚这么多（快照取自按下）。节点拖拽/插槽连接/小地图拖拽的中间移动在 JS 侧 rAF 合并或 pointer capture 下自行处理。

### 7. 渲染器拥有组件实例与树成员 → Core 视图池契约在这家不成立

Blazor 的 `RenderTreeBuilder` 是唯一产生组件与 DOM 的入口：组件实例、元素节点、子节点顺序与 `@key` 生命周期都由渲染器在渲染期决定。`ElementReference` 只是已存在节点的句柄，`RenderFragment` 是渲染描述而非视图实例；用 JS 往宿主里塞节点会在下一次重渲染被擦掉。`IViewFactory.CreateView` / `IViewContainer.Attach/Detach` / `IViewScheduler.Schedule` 在这家没有可承接对象：diff、节点复用与生命周期归渲染器，`ViewPool.razor(.cs)` 只订阅 `INotifyCollectionChanged` → 快照 → `@key` 渲染 `ItemTemplate`。Avalonia 那样的 `WorkflowSystem/ViewHosting/` 层在这家没有对应物。

---

## 三、与其它六家的刻意背离

1. **七角色全是 `.razor` 组件**，别家全是附着属性类（Blazor 没有附着属性与可附着元素树；`*.razor` 的 `[Parameter]` 就是全部契约）。
2. **DOM 写入与测量分两半**：C# 决定帧/几何/命中/映射，JS 独占 DOM 属性写入、滚动条/像素测量、pointer capture 与同步 `preventDefault`；标尺实时 transform 归 JS，小地图坐标归 C#。
3. **需要 `WorkflowGeometryScope` + 帧 `epoch/frameId` + 守卫窗口**（§二·3）；别家同步渲染没有这类机制。
4. **契约之外引出 `SurfaceViewportFeed` 级联值**，同时广播 `SurfaceViewport` 与 `SurfaceMetrics`；`WorkflowSurfaceBehavior` 的 `OnFeedChanged` / `WorkflowMinimapOverlay` 的实时视口块 / demo `InfoOverlay` 都走它。
5. **输入用 typed pointer packet**（`OnPointerInput`），右键/模板连线 hover 仍保留公开 `RoutePointerAsync`；节点/插槽包装元素额外写 `data-veloxdev-layer`。
6. **自带手势要先跨一次往返问 `PreventDefault` 才动手**（§二·6）；别家手势与路由在同一同步调用里。
7. **`WorkflowSurfaceBehavior` 支持运行时 `IsEnabled`/`ZoomEnabled`**；其余行为组件仍以挂载/卸载作启停。
8. **小地图指针/导航走 Core 管线，视口块/节点矩形由 C# 算好写属性**；独立小地图保留 JS 测量回退。

---

## 三点五、画布滚动与表面级按键

- **滚动归 Core**：`RazorSurfaceScrollHost` 实现 `ISurfaceScrollHost`，读 `CanvasLayout.ActualOffset` 与缓存视口，`HorizontalMaximum/VerticalMaximum` 按 `RulerReserve + contentExtent − viewport` 算，`SurfaceScrollerCore` 负责滚轮/平移/越界的换算与夹取；`ApplyOffset` 只改 `_scrollLeft/_scrollTop`，调用者成帧下发。
- **滚轮挂点与分流**：`initWheelScroll` 挂在 `.veloxdev-wf-surface`（小地图/标尺是 `.veloxdev-wf-scroll` 的兄弟）；`initWheelZoom` 挂在滚动容器。两者按 `ctrlKey` 互斥，一笔物理滚轮恰好一条路由。
- **滚轮/缩放时的服务端渲染**：demo 侧 `TemplateNodeView` 缓存已渲染 `ScaleCss`（`WorkflowGeometryScope.IsZooming` 时只更新基线不重渲染），控制器/定时器/Python/枚举子视图忽略 `Anchor`/`Size`；状态栏缩放与可见计数拆成 `StatusZoomText` / `StatusVisibleText` 小组件，页面不订阅 `Layout.Scale` 与 `VisibleItems`；`InfoOverlay` 重渲染按 ~80ms 合并。
- **修饰键**：键盘事件取 `KeyboardEventArgs` 的 `CtrlKey/ShiftKey/AltKey/MetaKey`；JS 指针/滚轮包取 `modifiersOf(e)`（Alt=1 Ctrl=2 Shift=4 Meta=8）。`ToKey` 按 `KeyboardEvent.code` 分左右修饰键；`RawKeyCode` 给可打印键字符码、其余 0。
- **焦点**：表面根 `tabindex=0`，JS `onUserPointerDown` 在任何真实指针按下时聚焦表面根（可编辑控件除外）；悬停连线时 C# `FocusHoveredLinkAsync` 只补一次 `preventScroll:true` 焦点。`Delete` 由表面根 `@onkeydown` 路由，本家不吞 `Delete`（Blazor 没有 `Handled`，可编辑元素之外的默认动作无需压）。
- **可信滚轮实测**：web harness `wheel:` 走 CDP `Input.dispatchMouseEvent {type:'mouseWheel'}`。Plain wheel 一格把 `scrollTop` 从 0 推到 120；Shift+wheel 把 `scrollLeft` 推到 120 且 `scrollTop` 保持 0；Ctrl+wheel 走缩放，HUD Scale 1.00 → 1.10（collapse 0.9091）。合成 `WheelEvent` 不触发浏览器默认滚动，只能用来验路由逻辑。
- **内层滚动区与标尺/小地图**：小地图的 DOM 父级是 `.veloxdev-wf-surface`（滚动 div 的兄弟）；标尺在 `.veloxdev-wf-scroll` 内、`canvas-host` 之后，由 `applyRulerPosition` 钉到视口并平移刻度层。`.veloxdev-wf-ruler` 的 CSS 是 `pointer-events:none`，滚轮穿透到画布滚动 div；表面根上的普通滚轮监听让小地图与标尺区域的滚轮照常滚画布。

### 三点六、内层滚动区、去抖与分配

- 内层容器（`.py-port-strip`、`.enum-fields`）在 `initWheelScroll` 的 `innerScrollerHasRoom` 闸门里判断：从 `e.target` 沿 `parentElement` 上行到滚动容器/surface 根（不含），`overflowY/X ∈ {auto,scroll}` 认容器，沿方向有余量就整笔让给内层；到边才由画布接手。`.wf-card-scroll` 的 `overflow:visible` 不被认成容器。
- `RequestWheelScroll` 带 `deltaX`；`ScrollBy` 零增量轴不写，`SurfaceScrollerCore.ApplyDelta` 只对非零轴夹取/扩展。
- 普通滚轮的默认结果作为 `WorkflowWheelScrollResult.Frame` 返回给 JS 当场应用，C# 侧无第二次 JS 调用；`scrollByDelta` / `scrollSurfaceBy` 导出保留，转发到 `panSurfaceBy`。

### 三点七、小地图与输入路由的交界

- 小地图的拖动/点击/释放/失去捕获以 `PointerInputPacket`（`fromMinimap:true`，overlay-local 坐标）发 `OnMinimapPointerInput`；表面 `OnPointerInput` 忽略该包。
- `initMinimap` 在 `.veloxdev-wf-minimap-inner` 上监听 `pointerdown/move/up/cancel/lostpointercapture` 并 `stopPropagation`，右键 `contextmenu` 同样 `preventDefault + stopPropagation`；`lostpointercapture`/`pointercancel` 发 `CaptureLost` 结束 Core 拖拽。
- 视口块与节点矩形只在 JS 写属性；`MinimapNodeLayer` 首次渲染后由 JS 按索引改几何，`Fill`/`RadiusCss` 变化触发重渲染。
- 独立小地图（无 `surfaceStates[scrollerId]`）仍用 JS 测量 `measureMinimapArea` 并在 `initMinimap` 里报 `OnMinimapAreaMeasured` / `OnMinimapScrollRange`。

---

## 四、改这里时最容易踩的坑（带依据）

### 1. 区域设置陷阱：把 `double` 写进 CSS/SVG

`double` 按当前区域写进 `translateX(28,5px)` 会被浏览器丢弃。写侧：`WorkflowGridDecorator.Css` / `FormatGridValue`、`WorkflowGridDecorator.razor` 的 `RulerThicknessCss` / `TickLengthCss`、`WorkflowMinimapOverlay` 的 `Css` / `RectWidthCss` / `RectHeightCss` / `NodeRadiusCss` / `ViewportStrokeWidthCss`、`WorkflowNodeDragBehavior.WrapperStyle` / `SizeStyle`、`WorkflowCanvasTransformBehavior.ToCss`、`WorkflowSurfaceBehavior.CanvasBackgroundStyle` 的 `--veloxdev-gs` 全走 `InvariantCulture`。解析侧：`WorkflowSlotLayoutBehavior.OnSlotLayoutBatch` / `ApplyDragSlotMeasurement` 用 `NumberStyles.Float, CultureInfo.InvariantCulture`。JS 侧 `String`/`toFixed`/`coordAttr` 恒用 `.`。demo 的 `InfoOverlay` 显示文本按当前区域显示（显示层）。判据：在 Razor 适配器里搜 `ToString("0` 与 `double.TryParse`，能进 DOM 或来自 DOM 的值带 `InvariantCulture`。

### 2. `OnWheelZoom` 两步顺序不能换，`EnsureNegativeCover` 不能省

`layout.Scale` 写入 → `WorkflowSurfaceMath.EnsureNegativeCover(Tree)` → `PredictSlotAnchors` → 才读 `ActualOffset`/`ActualSize` 并组帧（`WorkflowSurfaceBehavior.OnWheelZoom`）。漏掉 `EnsureNegativeCover` 会让深缩放（Scale ≲ 0.4）下负侧内容越出固定负偏移，连线永久截断（[../extension.md](../extension.md) §二 #13）。`reachW/H` 来自 JS 当前宿主范围，内容范围取模型与 `reach` 的较大者，边缘平移过的宿主不会被缩回去。缩放前没 `armZoomGuard` 时，Blazor 因 `Scale`/槽位锚点变化发出的渲染会先于 `applySurfaceFrame` 到达：节点按新尺度缩放而内容平移/滚动仍为旧值，首帧位置抖动一次。

### 3. `WorkflowRuntimeIds` 的反向索引

`Ids` 是 `ConditionalWeakTable<object,string>`；`TryFind` 查 `ById` 字典（`Dictionary<string, WeakReference<object>>`），命中已死项时摘除，每 4096 次发号做一次全表清扫（`WorkflowRuntimeIds.cs` 的 `SweepDeadLocked`）。不要退回遍历 CWT 的线性扫描。

### 4. 注释与代码不一致处——按代码为准

- `WorkflowSlotLayoutBehavior.razor.cs` 的类文档仍写 `data-slot-id`，实际属性是 `data-veloxdev-slot-id`（`WorkflowSlotConnectionBehavior.razor` 写 `data-veloxdev-slot-id="@SlotId"`，JS 全部按该属性查）。照类文档写拿不到测量结果。
- `ViewPool.razor.cs` 类文档说只是薄包装，但 `OnParametersSet` 做「只在集合引用变化时才重快照」的优化；`ItemsSource` 要传引用稳定的集合并让它自己发 `CollectionChanged`。

### 5. 异步回调与组件生命周期的边界

`WorkflowMinimapOverlay.razor.cs` 用 `volatile bool _disposed` 守卫 `OnPipelineRenderRequested` 与 `RebuildAfterThrottleAsync`（`DisposeAsync` 置位）；`WorkflowGridDecorator.OnFeedChanged` 直接 `InvokeAsync(StateHasChanged)`，没有 `_disposed` 判断，若出现 `ObjectDisposedException` 根因在那里。`WorkflowSurfaceBehavior` 的 `InitializeSurfaceAsync` 在首帧失败时 rethrow 并 `SetUnavailable`，运行时失败吞掉。`WorkflowMinimapOverlay` 的 `_reinitMinimap` 用于 `IsMinimapVisible` 切换后重建 JS 句柄。

### 6. `WorkflowCanvasTransformBehavior` 是静态助手，不是组件

`WorkflowCanvasTransformBehavior.cs` 把 translate 偏移以数据和 CSS 串两种形态暴露出去，不写任何东西、不申请所有权；左右上扩展由表面帧的 translate 完成；消费方再套一次 `transform` 会让坐标算两次。

### 7. `_Imports.razor` 一删，本工程所有 `.razor` 的 `@on…` 静默失效

`Src/Adapters/VeloxDev.Razor/_Imports.razor` 只做一件事：`@using Microsoft.AspNetCore.Components.Web`。删掉不报错、不警告，但每个 `.razor` 的 `@on…` 会被编成字面属性（`AddAttribute(10, "@onkeydown", …)`），浏览器不认识：Delete / Escape / 右键菜单 / 表面根焦点一起失效，而 `@ref`、组件标签照常工作。判据是生成代码里 `AddAttribute(10, "onkeydown", EventCallback.Factory.Create<KeyboardEventArgs>(…))` 且 `:preventDefault` 编成 `AddEventPreventDefaultAttribute`；看生成代码用 `dotnet build … -t:Rebuild -p:EmitCompilerGeneratedFiles=true -p:CompilerGeneratedFilesOutputPath=<dir>`。

### 8. TS 构建产物与静态资源压缩指纹

`VeloxDev.Razor.csproj` 的 `CompileTypeScriptWithTSConfig` 调 `tsc -p tsconfig.json` 生成 `wwwroot/veloxdev.workflow.js`（忽略）；手改生成文件会在之后构建被覆盖。增量重建 `VeloxDev.Razor` 后，直接运行携带过期 `Demo.staticwebassets.runtime.json` 的 demo 产物时，`Accept-Encoding: gzip` 路径可能引用已不存在的 `obj/Debug/net10.0/compressed/*.gz` 指纹，服务器返回 0 字节，浏览器报 `Failed to fetch dynamically imported module`；重编 demo 或清空其输出目录修复。本地用输出目录覆盖构建 demo 后，启动需设 `ASPNETCORE_ENVIRONMENT=Development` 才会挂静态 Web 资产。

### 9. 首次指标回报在首帧之后

JS `initSurface` 在应用首帧与还原 scroll 后才量 `offsetWidth/clientWidth` 并回报 `OnSurfaceMetricsMeasured`；首帧前所有 `reportSurfaceFacts` 被 `state.deferFacts` 挡住。首帧前 host 尺寸为 0，滚动条未出现，早报会让 `SurfaceMetrics.Available.Right` 少扣滚动条宽度，小地图初始 `right` 偏移错位。

---

## 五、demo 侧的动画：`LateUpdate` 在纯组件 demo，连线流光归 JS

**`LateUpdate` 重渲染在 demo，不在适配器。** 订阅在 `Examples/Workflow/Blazor/Demo/Demo/Components/Workflow/TemplateSlotView.razor.cs` 的 `BuildSpin()`，写法是 `effect.LateUpdate += (_, _) => InvokeAsync(StateHasChanged);` —— 必须 `InvokeAsync`：循环在第一个 `pacer` 缺失的宿主上跑在线程池线程（见 `memory/modules/TransitionSystem/adapters/razor.md` §二·2）。`Src/Adapters/VeloxDev.Razor/` 下没有 `LateUpdate` 使用。`TransitionInterpreter` 只在 WASM 附着 `VeloxDev.Core.WebAssembly`（`BrowserFrames`）后返回 rAF pacer（见 [TransitionSystem/adapters/razor.md](../../TransitionSystem/adapters/razor.md) §二.2）；过渡值仍由 Core 插值。

**连线流光归 demo JS**：`Examples/Workflow/Blazor/Demo/Demo/Components/Workflow/TemplateLinkView.razor.cs` 的 `Flow effect (JS-owned)` 区只做登记/更新，逐帧动画在 `Examples/Workflow/Blazor/Demo/Demo/Scripts/flow.ts`（编译为忽略的 `wwwroot/flow.js`）的共享 `requestAnimationFrame`（30fps；`IntersectionObserver` 观察 `.wf-flow-source` 的几何包围盒暂停屏外链接 —— SVG 盒只覆盖 `0..Width/Height`，画布局部坐标负象限的曲线经 `overflow:visible` 画在盒外）。链接离屏或几何改写时清空 comet 路径；可见链接收到 `veloxdev-link-geometry` 时同步重画尾部。Blazor 渲染频率回到「几何变了才画」，与动画时钟解耦。

---

## 六、连线交互（悬停命中 / Delete / 右键菜单）

连线交互是库与模板的能力：连线视图只画曲线并 `PublishCurve`，**命中**由 Core `LinkHitTestEx` 承担，高亮/删除归宿主/demo，`Blazor Trimmed` 与 Razor item template 同样开箱可用。

**右键菜单接线整体在适配器组件 `WorkflowSurfaceBehavior`** —— 条目归宿主（`<LinkMenu Context="link">`），右键入口、坐标记录、命中解析、定位、弹出、开合上报、Escape 全在组件里。

**重渲染订阅与展示助手在适配器**：订阅（树的节点/连线集合、树自身、虚拟连线与每个节点的 `Anchor`/`Size`）整在 `WorkflowSurfaceBehavior.razor.cs`（`SyncTreeSubscriptions` / `SubscribeTree` / `UnsubscribeTree` + 逐节点订阅；换树按模型实例比对重接，`DisposeAsync` 先摘订阅）。模板标记长在组件 `ChildContent` 里；表面 `StateHasChanged` 重跑 `ChildContent` 片段。边界：表面重渲染不重渲染宿主页面本身，「表面之外」的读（侧栏计数等）由页面自己订 `Nodes`/`Links` 维持。

模板标记用到的展示助手在公开静态类 `WorkflowPresentation.cs`：调色板（`MinorGridColor`/`RulerBackground`/`RulerTickColor`/`RulerDividerColor`/`NodeForegroundCss`）、`ToCss`/`HexByte`、默认节点标记用的 `InputSlotsOf`/`OutputSlotsOf`/`SlotNamesOf`。模板符号 `surfaceBackground` 在 `Src/Templates/VeloxDev.Razor.Templates/working/content/workflow-tree-view/TemplateClass.razor` 传进表面 `Background` 参数。

**单主守卫由树的 `LinkRemoved` 提供**：菜单所指连线离开 `tree.Links`（Delete / Agent / Undo / 任何删除路径），树报 `LinkRemoved`（`ITreeHelper.cs` 的 `LinkRemoved`、`TreeHelper.Generic.cs` 的 `LinkRemoved`）；`WireLinkMenu` 在订 `Input.PointerPressed` 的同一处订 `LinkRemoved`（`_menuLinkRemoved`），只对 `ReferenceEquals(MenuLink, link)` 调 `CloseLinkMenu()`。

| 事 | 落点 |
|---|---|
| 命中 | 完整 demo `TemplateLinkView.razor` 的 `<g>` 只给一层 `pointer-events="@HitTargetCss"`（`"stroke"`，虚拟连线 `"none"`）；`<svg>` 的 `pointer-events:none` 未动；Trimmed `LinkView.razor` 的 `path` 直接挂 `@onmouseenter/@onmouseleave` |
| 悬停 forwarding | `TemplateLinkView.razor.cs` / `LinkView.razor.cs` 的 `OnPointerEnter` / `OnPointerExit` 把 `SurfacePointerKind.Entered/Exited` 交给 `Surface.RoutePointerAsync(..., target: Link)`；路由维护 `HoveredLink`，`FocusHoveredLinkAsync` 只对变化收焦点 |
| 右键入口 | `WorkflowSurfaceBehavior.razor` 表面根 `@oncontextmenu="OnSurfaceContextMenu"` + `@oncontextmenu:preventDefault="true"`；`OnSurfaceContextMenu` 记录 `_menuLeft/_menuTop`，调 JS `resolvePointerHit` 取局部坐标 + `TargetId`/`Layer`，经 `RouteContextMenuAsync` 路由 `Pressed(Right)`；`TargetId` 认节点/插槽，空则 `HitTestVisibleLinks` |
| 弹菜单 | `ShowLinkMenu` 判右键、`e.Target is ILinkComponent`、`LinkMenu` 非空、`e.Handle.PreventDefault` 为假，再 `MenuLink = link`、`input.IsSuspended = true`、`RequestRender()` |
| 收菜单 | `CloseLinkMenu` 清 `MenuLink`、复位 `IsSuspended` —— `OnMenuPanelClick`、backdrop `@onclick/@oncontextmenu`、`OnSurfaceKeyDown` 的 Escape、`LinkRemoved` 都走它 |
| 菜单 chrome | `WorkflowSurfaceBehavior.razor` 的 `.wf-link-menu-backdrop` / `.wf-link-menu`；样式在 `wwwroot/veloxdev.workflow.css`（宿主 `App.razor` 已加载）与 demo `app.css` |
| 条目 | 宿主传给组件的 `<LinkMenu Context="link">`；demo `Workflow.razor` / 模板 `TreeView.razor` 的 `<button class="wf-link-menu-item" @onclick="() => link.DeleteCommand.Execute(null)">Delete</button>` |
| 选中视觉 | `TemplateLinkView.razor.cs` 的 `IsLit` / `BodyOpacity`；`IsSelected` 来自 demo 页 `@ref _surface` 读 `MenuLink`（demo 独有） |
| 键盘焦点 | `FocusHoveredLinkAsync` 只在 `HoveredLink` 变化时 `_surfaceRoot.FocusAsync(preventScroll: true)`；`Delete` 与 `Escape` 由表面根 `@onkeydown` 收口 |

1. **命中半径 = 画出来的最外圈管壁的半宽（实测 ±5.5px）**，靠浏览器原生 `pointer-events: stroke`。完整 demo 静止态最外层管壁宽 = `LitThickness + 9 = 11px`（`TemplateLinkView.razor.cs` 的 `HaloOuterWidth`），半宽 5.5；选中态随描边变宽。实测（无头 Chrome + CDP 真手势）：沿弧长中点法向二分，边界正好 `stroke-width: 11px` 的一半；8px / 20px 处 `elementFromPoint` 落回 `<div>`；整块 svg 盒子角落也落回 `<div>`。
2. **`@foreach (var link in tree.Links)` 必须带 `@key="link"`**（`Components/Pages/Workflow.razor`）。没有它时删掉一条连线，DOM 会少两个 svg，模板按位置复用的本地状态错位。
3. **`FocusAsync` 的 `preventScroll: true` 是必须的**：表面根和画布一样大，让它自己滚进来会拽走画布；`outline:none` 也是必须的（缺少会让整张画布套焦点框）。焦点不触发页面重渲染；高亮是每条线自己的本地态（`TemplateLinkView.razor.cs` 订 `Input.PointerEntered/Exited`）。
4. **原生右键菜单被整个表面无条件压掉**：`@oncontextmenu:preventDefault="true"` 是渲染期指令；筛选在 `ShowLinkMenu` 里按 `e.Target` 做。否决菜单在更靠前一级（连线自己）订同一条 `Input.PointerPressed` 置 `e.Handle.PreventDefault`，`ShowLinkMenu` 读它。

**右键入口只有表面根一条**：连线视图 `<g>`/`path` 上没有 `@oncontextmenu`；宿主页上也没有链接右键入口（`Workflow.razor` 的 `wf-canvas-wrapper` 上那条属于节点多选组菜单 `NodeSelection`）。

已知代价：菜单打开时透明 backdrop 吞掉画布手势，此时右键另一条线先关掉菜单。悬停/选中重绘只落在连线视图自己。

---

## 七、核不到的东西

- **多 circuit（Blazor Server）下的选中/菜单状态**：`MenuLink` 是组件实例字段（一个表面一份；demo 的选中态读的就是它）。刻意不是 static，避开进程级 static 在 Server 上串户，但只跑了单标签页。
- **触摸/笔**：CDP 只打了鼠标；`pointer-events` 本身与指针类型无关，触摸手势未实测。

## 八、并发边界

- `ComputeContentExtent` 与 `SubscribeNodeChanges` 先对 `Tree.Nodes` 取 `ToArray`：节点几何 getter 可能改动集合（`WorkflowSurfaceConcurrencyHeadlessTests.Surface_SurvivesNodesChangingDuringTheCanvasSizeScan`）。
- `TransitionSystem/UIThreadInspector.PostCore` 把 `context.Post` 的异常转成 false；`PostAsync` 不会拿着永不完成的 TCS 等下去（`UIThreadInspectorHeadlessTests.PostAsync_ReturnsFalseWhenTheContextThrows`）。
