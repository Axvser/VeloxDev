# WorkflowSystem — Razor (Blazor) 适配器

> 契约、七角色与注册位置见 [../extension.md](../extension.md) §3.9 / §4.3；逐角色做法见 `skills/veloxdev-create-workflow/references/practices/view-layer.md` 与本家 `references/practices/gui/razor.md`。连线交互规则见 [../architecture.md](../architecture.md) §3.6。
> 代码：`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/`（组件）+ `Src/Adapters/VeloxDev.Razor/wwwroot/veloxdev.workflow.js`（手势与几何）。下文裸文件名相对 `AttachedBehaviors/`，JS/CSS 写全路径。
> **输入映射**：平台到标准输入的翻译在 `Src/Adapters/VeloxDev.Razor/WorkflowSystem/Input/RazorInputMapper.cs`；`WorkflowSurfaceBehavior` 只留原生事件、命中与手势，`RoutePointerAsync` 保持标准按钮/修饰键的公开签名。**组件参数就是 API 面**，见各组件的 `[Parameter]`。
> 七个视图角色都是组件，一部分 DOM 归 JS 独占，几何大多归 JS。

---

## 一、契约成员在这家的对应物

| 契约里的东西 | 这家的对应物 | 平台原因 |
|---|---|---|
| 附着属性 / `PART_*` 命名 | **组件 + `[Parameter]` + `RenderFragment`**（`WorkflowSurfaceBehavior.razor.cs` 的 `[Parameter]`：`ScrollViewerId` / `CanvasId` / `GridDecorator` / `Minimap` 等） | Blazor 没有附着属性系统与可附着的元素树；别家写 `behaviors:WorkflowXxx.IsEnabled="True"`，这里写 `<WorkflowXxx IsEnabled="true">…</WorkflowXxx>` |
| 按 `x:Name` 找画布 / 装饰器 | 直接传 `ScrollViewerId` / `CanvasId`；装饰器与小地图以 `RenderFragment` 传入 | 服务端没有名字作用域；`@ref` 拿到组件实例，不是元素 |
| 视图池 `ViewPool.TemplateSelector` | `ViewPool.ItemTemplate` + 消费方自己 `@switch` 派发（`ViewPool.razor.cs` 的 `ItemTemplate`）；渲染器原生，不接 Core `ViewSourcePipelineCore`（§二·7） | 没有 DataTemplate 选择器；渲染器拥有视图实例与树成员 |
| 插槽几何用 `SlotAnchorFrom*` | 世界坐标在 JS 里算完回传（`wwwroot/veloxdev.workflow.js` 的 `initSlotLayout` / `measure`）；C# `OnSlotLayoutBatch` 把缓存中心伪装成部件交给 Core `SlotLayoutPipelineCore`（locator 报 `SlotCoordinateSpace.CanvasLocal`，Core 调 `SlotAnchorFromCanvasLocal`） | 量像素发生在浏览器；适配器不直接调三件套，但 Core 写回规则仍生效 |
| 节点/插槽/连线重渲染订阅 | 在 `WorkflowSurfaceBehavior.razor.cs`（`SyncTreeSubscriptions` / `SubscribeTree` / `UnsubscribeTree` + 逐节点订阅），按模型实例换树；不放在 `workflow-tree-view` code-behind | Blazor 没有数据绑定自动刷新 |

**契约之外的 `SurfaceViewportFeed`**：表面经 `WorkflowSurfaceBehavior.razor` 的 `CascadingValue` 下发（`_feed`），让标尺装饰器能在不拖动节点/连线子树的情况下重渲染（`WorkflowGridDecorator.razor.cs` 的 `OnFeedChanged`）。别家同一控件树同步重绘，不需要这条旁路。

---

## 二、平台硬限制与由此产生的做法

### 1. 服务端没有元素也没有像素 → 几何必须往返一次浏览器

Blazor Server 的 C# 进程里没有 DOM，节点/插槽的真实屏幕位置只有浏览器知道。做法三条：

- **稳定 id 往返**：`WorkflowRuntimeIds` 按引用身份发 `Guid`（`WorkflowRuntimeIds.cs` 的 `Ids` / `Get`；反向索引 `ById` 是 `Dictionary<string, WeakReference<object>>`，每 4096 次发号清扫死项），元素写 `data-veloxdev-node-id` / `data-veloxdev-slot-id`，JS 靠这些属性回指同一对象（`WorkflowSlotConnectionBehavior.razor` 的 `data-veloxdev-slot-id="@SlotId"`；JS 的 `initSlotConnection` / `hitTargetId`）。id 必须跨重渲染稳定，键是组件实例而不是位置。
- **批量而非逐条**：`initSlotLayout` 一次测量所有 `[data-veloxdev-slot-id]` 后代，凑成批次回传 `[JSInvokable] OnSlotLayoutBatch(string[][] batch)`（`WorkflowSlotLayoutBehavior.razor.cs`）；逐槽一次调用 = 每槽一次 SignalR 往返。附带没有 `SlotNames` 清单要维护。
- **测量在 JS 侧持续进行**：`ResizeObserver` + `MutationObserver` + 拖拽期 rAF 活测（`initSlotLayout`）；不这样做，「拖着节点时连线跟着走」在服务端不可能实现。

### 2. 尺寸、网格、坐标轴、小地图视口块归 JS 独占

Blazor 的重渲染异步：一次 `StateHasChanged` 渲染出的是服务端记的模型状态，而画布尺寸早已被 JS 在浏览器里改大（边缘扩展 +800）。C# 若也写画布尺寸，下一次重渲染会把画布缩回或把网格擦掉。明确分区：

- 画布宿主（`veloxdev-wf-canvas-host`）像素尺寸只由 JS 设置，C# 从不写；网格层与两条坐标轴是 JS 定位的独立层，画布本身只有纯色背景（`WorkflowSurfaceBehavior.razor` 的 `veloxdev-wf-canvas-host` 注释）。扩展在 JS 内部：滚动余量到边（`onScroll` 判据 50px 内）就调 `expandCanvas`，宿主宽/高各加 800（`growContent` 加宽）。JS 注释写明：**async renders never write the content translate, host size, or scroll (those are JS-owned)**（`applyZoomSurface` 里 `surfaceZoomState` 注释）。
- 小地图视口块也归 JS（`setMinimapViewport` / `refreshMinimapViewport`），C# 只推映射关系。
- C# 侧 `OnParametersSet` 对 `_offsetX/_offsetY` 的写入只增不减，镜像 JS 的扩展语义。

渲染异步的新平台（服务端或虚拟 DOM）必须先划出「谁独占哪块 DOM」，不然会被重渲染擦掉。

### 3. 渲染分趟且可能乱序 → 缩放闪烁，需要「手势期间所有人停手」

一次缩放分布在很多独立投递路径上：每个节点自己的 `SyncPosition`、每个卡片重渲染、画布 translate/scroll、连线曲线点重同步，在浏览器看来分帧陆续到达 —— 节点先跳到新位置、画布还是旧 translate，随后再跳回。三层对策：

1. **`WorkflowGeometryScope`**：`OnWheelZoom` 全程持作用域（`using var _zoomScope = WorkflowGeometryScope.Zoom();`），逐节点几何写者见 `IsZooming` 就停手（`WorkflowNodeDragBehavior.razor.cs` 的 `OnNodePropertyChanged` 守卫）。它是 `AsyncLocal<int>` 而不是 static 标志 —— 一个 Blazor Server 进程跑很多 circuit，`AsyncLocal` 互不可见，且计数器支持重入（`WorkflowGeometryScope.cs` 的 `Depth`）。
2. **一次手势一个原子提交**：整个滚轮突发只算一个枢轴（`WorldAtViewportCenter(...)` 在循环外），净增量折成 `count` 次复合步，只把最终状态推给 DOM —— 一次 `applyZoomSurface` 同时落地 translate + scroll + 节点几何 + 连线点位（`WorkflowSurfaceBehavior.razor.cs` 的 `OnWheelZoom`）。
3. **滚轮合并在 JS**：`initWheelZoom` 在 `pending` 累加净 delta 后一次 `invokeMethodAsync('OnWheelZoom', …)`，并带 250ms 尾窗 settle 守卫（`SETTLE_TAIL_MS = 250`，`scheduleZoomSettle`）逐 rAF 重断节点几何与连线点 —— 每个节点重渲染是各自一条 SignalR 消息，两次突发在服务端重叠时第一批渲染可能晚于第二批落地。

别家的写入与重绘同帧同线程同步发生，没有这套补同步语义的机制。

### 4. 跨进程编组没有失败信号

circuit 一导航就销毁，但 JS 回调、`_dotNetRef`、挂着的定时器都还在。每个组件在 `DisposeAsync` 里逐句 `try/catch` 关 JS 句柄与 `DotNetObjectReference`（如 `WorkflowSlotLayoutBehavior.razor.cs` 的 `DisposeAsync`：`dispose` 调用、`_handle.DisposeAsync()`、`_dotNetRef.Dispose()`、`_module.DisposeAsync()` 各包一层空 `catch`）。

### 5. 滚轮方向在 JS 侧已翻号；视口往返与 Locate

- C# 收到已翻号的 `wheelDelta`（正 = 上滚），`factor = wheelDelta > 0 ? 1 / 1.1 : 1.1`（`WorkflowSurfaceBehavior.razor.cs` 的 `OnWheelZoom`），与 [../extension.md](../extension.md) §3.9-6 的统一方向一致。JS 侧 `pending += e.deltaY > 0 ? -120 : 120`（`initWheelZoom` 的 `onWheel`，浏览器下滚正 `deltaY` 翻成负数，一格固定 ±120）。`deltaY` 与 `wheelDelta` 正方向相反，谁在哪层翻号必须两边一致。
- **视口往返**：滚动由 JS 独占，恢复是「C# 取、JS 滚」。`OnParametersSet` 里 `CaptureViewportRestore`（`Tree` 引用变了才算），首帧作为 `initSurface` 的两个尾参（`initialScrollX` / `initialScrollY`）传入，在 `ensureRulerReserve()` 之后、首次 `report()` 之前应用，免得第一份上报是原点；之后换树走 `scrollToPosition`。`scrollToPosition` 的注释写明：**收的是像素滚动位置，不是世界坐标**；调用方先换算（`WorkflowSurfaceMath.ViewportRestoreScroll(layout)` + `Math.Max(0, _offsetX - RulerThickness)`，与 `OnSurfaceScroll` 里 effX/effY 同式）。见 [../extension.md](../extension.md) §3.9-10。
- **绝对定位 `Locate` 走另一条 JS 入口 `applySurfaceNavigation`**：`CenterOnAsync` 先用 `CenterScroll` 求逻辑目标，越界时 `ClampScrollOffset(extendRatio: 0)` 把差额写进模型，再一次下发 `ActualOffset` / `ActualSize` / 最终 scroll —— JS 先把 host 宽高 grow-only 到 `edge + content`，再写 `scrollLeft/Top`。不要退回 `scrollToPosition`：它只写滚动位置，浏览器会按旧 extent 夹短，越界元素停不到中心。

### 6. 自带手势的 `PreventDefault` 裁决要跨一次 JS↔.NET 往返

四个自带手势（平移、节点拖动、插槽连线、缩放）尊重 `WorkflowEventHandle.PreventDefault`。这里手势全在 JS（`initSurface` 的 `mousedown`、`initNodeDrag`、`initSlotConnection`、`initWheelZoom` 的 `wheel`），路由在 C#，按下那一刻 C# 什么都不知道。

**做法：先问再动手。** JS 起手势前调 `RequestPressVerdict` / `RequestWheelVerdict`；C# 侧是 `WorkflowSurfaceBehavior.razor.cs` 的 `[JSInvokable]`（节点/插槽各自组件也有一个同名方法），建 args、路由、把 `PreventDefault` 当返回值交回；JS await 到 `true` 就不起手势。要点：

- **节点/插槽走「组件各自路由」**（与 WinForms 同形，非 WPF 隧道相）：`WorkflowSurfaceBehavior.RouteComponentPress`，目标就是组件自己的模型 —— 表面在 JS 的 `mousedown` 上比组件晚，句柄只能组件自己取。
- **平移没有组件可归**，由表面路由；`targetId` 由 JS 的 `hitTargetId` 沿 `elementFromPoint` 祖先链（含自身）找 `data-veloxdev-node-id` / `-slot-id`，C# 再 `WorkflowRuntimeIds.TryFind` 换回组件 —— 这是这家「Target 能是节点/插槽」的唯一来源（六家靠 `DataContext`）；认不到才回退 `HitTestVisibleLinks`。悬停另一条：JS 的 `pointerover`/`pointerout` 只在命中 id 变了时回传 `OnHoverTarget`，表面的 `Moved`/`Released`/`Wheel` 路由用它当 Target。
- **两个竞态**：`pressWhenAllowed` 等裁决时挂一次性 `mouseup`，回来若已松开就不起手势；缩放的 `e.preventDefault()` 必须同步调（等回来页面已滚）；裁决排在它之后，一段突发只问一次（`verdictBusy`），否决则丢掉整段 `pending`。
- **`initSlotConnection` 同样有这条竞态**：按下到裁决回来之间松开，`mouseup` 因 `active=false` 被忽略，裁决回来却起了手势 —— 橡皮筋从此没人收。JS 用 `released` 标记，裁决回来若已松开就不起手势。
- **缩放后的槽位重测要排到下一帧**：`veloxdev-wf-layout-changed` 可能在节点 wrapper 的新 transform 落地之前派发；`initSlotLayout` 的 `onRelayout` 除立即 `measure()` 外再排两帧 rAF，槽锚点与连线端点才收敛。

**代价**：Blazor WASM 下 await 只让出一次微任务，可忽略；Blazor Server 下是一次 SignalR RTT（本机个位数 ms、跨网数十 ms），手势 DOM 起步会晚这么多（delta 不丢：快照取自 mousedown，回来会追上）。这家为每个手势的效果付往返（`OnNodeDrag` / `OnSlotConnectionMove` 每次移动一次），这里只是把第一笔提前；平移是唯一不付效果往返的手势。

**没做的一件**：插槽连线的完成（mouseup 落在目标插槽上）不单独路由 —— 完成是松手不是按下，为它合成一次按下会在目标插槽上造出宿主没预期的事件。WinForms 那条「无论开始还是完成」在这家只覆盖开始。

**滚轮：每一笔都路由进 Core，只有 Ctrl 那一支有裁决**。`initWheelScroll` 把任何非 Ctrl 滚轮经 `RequestWheelScroll` → `RoutePointerAsync(SurfacePointerKind.Wheel, …)` 喂进 `WorkflowInput`（`WorkflowSurfaceBehavior.razor.cs` 的 `RequestWheelScroll`）—— 订树 relay 的宿主收得到普通滚轮，与其余六家一致。Ctrl-only 的是裁决：`initWheelZoom` 的 `onWheel` 第一句 `if (!e.ctrlKey) return;`，非 Ctrl 在 JS 里返回、根本不问 .NET；`RequestWheelVerdict` 只对 Ctrl+滚轮发生。普通滚轮的裁决七家都不读（WinForms 的 `IMessageFilter` 同样看得见每一笔、只汇报）：它只是汇报，框架没有可跳过的动作。要否决缩放只能否决 Ctrl+滚轮；实测订上并否决后 HUD 停在 `Scale 1.00`，不订时到 `0.91`。

### 7. 渲染器拥有组件实例与树成员 → Core 视图池契约在这家不成立

Blazor 的 `RenderTreeBuilder` 是唯一产生组件与 DOM 的入口：组件实例、元素节点、子节点顺序与 `@key` 生命周期都由渲染器在渲染期决定，适配器没有「创建视图实例再挂到宿主上」的 API。`ElementReference` 只是已存在节点的句柄，`RenderFragment` 是渲染描述而非视图实例；用 JS 往宿主里塞节点会在下一次重渲染被擦掉（§二·2）。`IViewContainer.Detach` 的注释预设适配器手里有可移除元素句柄，而这家没有。

**结论（刻意例外）**：这家不接 Core `ViewSourcePipelineCore` / `ViewPoolCore`（`Src/Core/VeloxDev.Core/WorkflowSystem/ViewHosting/`）。`ViewPool.razor(.cs)` 只是渲染器原生池：订阅 `INotifyCollectionChanged` → 在 `OnParametersSet` 里按引用变化快照 → 用 `@key` 渲染 `ItemTemplate`，diff、节点复用与生命周期全归渲染器。Avalonia 那样的 `WorkflowSystem/ViewHosting/` 层在这家没有对应物。

| Core 契约 | 落不下去的原因 |
|---|---|
| `IViewFactory<TItem,TView>.CreateView` | 返回的 `TView` 必须是平台元素实例；Blazor 只有 `RenderFragment` 描述，模板派发在消费方 `ItemTemplate` 的 `@switch` 里，`CreateView` 返回 `null` 的语义（按类型缓存不支持）无从实现 |
| `IViewContainer<THost,TView,TItem>` | `Attach`/`Activate`/`Deactivate`/`Detach`/`Destroy` 要的是视图实例与绑定态；树成员归渲染器，回收视图再 `Activate` 会犯按位置复用的错（§六·2） |
| `IViewScheduler<TPriorityCore>.Schedule` | Blazor 渲染器自己合并渲染，`StateHasChanged` 只重跑 `BuildRenderTree`，不创建视图实例；用 `SynchronizationContext.Post` 排 `StateHasChanged` 物化的只是影子数据 |

`IViewPoolPolicy` / `LayerPolicy` / `LinkLayer` / `MeasureHost` 也没有承接对象：z 序、连线、测量分别由 CSS / 各自 `.razor` 组件 / 浏览器负责。

---

## 三、与其它六家的刻意背离

1. **七角色全是 `.razor` 组件**，别家全是附着属性类（Blazor 没有附着属性与可附着元素树；`*.razor` 的 `[Parameter]` 就是全部契约）。
2. **由 JS 独占一部分 DOM 区域**（画布宿主尺寸、网格、坐标轴、小地图视口块，§二·2）；别家的画布尺寸/网格是框架渲染产物。
3. **需要 `WorkflowGeometryScope` 这种「手势期间让所有几何写者停手」的横切机制**（§二·3）；别家同步渲染不存在这个问题。
4. **契约之外引出 `SurfaceViewportFeed` 级联值**，让标尺重渲染不拖动节点子树。
5. **几何写入跨一次网络往返**，id 机制、批量回传、JS 活测是性能主线（§二·1）。
6. **不直接调用 Core 的 `SlotAnchorFrom*` 三件套**：世界坐标在 JS 算完才回传，C# 的 `OnSlotLayoutBatch` 把它们作为缓存部件交给 Core `SlotLayoutPipelineCore`（`MeasuredSlotLocator` 报 `CanvasLocal`）；坐标计算不在 C#，但 0.01 容差、NaN 首写与图层保留仍归 Core。
7. **自带手势要先跨一次往返问 `PreventDefault` 才动手**（§二·6）；别家手势与路由在同一同步调用里。

---

## 三点五、画布滚动与表面级按键

滚动容器是库渲染的 DOM，「适配器执行默认滚动」只能走 JS interop。

- **`ScrollBy` 落在 JS**（`scrollSurfaceBy`，demo 够不着那个 div）；Core 把滚动做成「适配器实现的能力」。
- **普通滚轮整个在 JS**：`initWheelZoom`（`if (!e.ctrlKey) return;` 开头）与 `initWheelScroll`（`if (e.ctrlKey) return;` 开头）在 ctrlKey 上互斥 ⇒ 一笔滚轮恰好一条路由（连续两格 `scrollTop` 400 → 520 → 640，从不翻倍）。`preventDefault` 只能在事件内部同步调用，Blazor 的 `@onwheel` 给不了这个位置。裁决仍是先 `preventDefault()` 再问 .NET。
- **修饰键**：键从 `KeyboardEventArgs` 的 `CtrlKey/ShiftKey/AltKey/MetaKey` 取，滚轮从 JS 的 `modifiersOf(e)` 取。
- **`ToKey` 按 `KeyboardEvent.code` 分左右**：DOM 的 `key` 说不出左右。`RawKeyCode` 只给可打印键的字符码、其余 0（没有数字虚拟键码），只作诊断。
- **符号要翻**：浏览器 `deltaY` 向下为正，与 Core 相反；JS 侧先取反再交给 .NET。
- **焦点在 JS 里收**（`onUserPointerDown`）：.NET 那条按下路（`RequestPressVerdict`）拿不到 DOM 目标，「别抢可编辑控件焦点」只能在 JS 做。
- **这家不吞 Delete，是有意的**：Blazor 没有 `Handled`，可编辑元素之外的 Delete 没有浏览器默认动作可压 —— 加 `preventDefault` 反而会把卡片输入框里的向后删除弄坏。七家里 Delete 语义唯一不同的一家。
- **可信滚轮实测**（web harness `wheel:` 走 CDP `Input.dispatchMouseEvent {type:'mouseWheel'}`，触发浏览器默认滚动；合成 `WheelEvent` 不触发）：种子 `scrollTop/scrollLeft = 400/400` 时，普通滚轮下一格原生 `520/400`、接管后 `520/400`（再一格 `640/400`）；Shift+滚轮下一格原生 `520/520`（原生横滚）、接管后 `400/520`（订阅方接管）。⇒ 浏览器原生步长恰好等于 `deltaY`（120）；接管后普通滚轮仍是 120 而不是 240，`preventDefault` 压住了浏览器默认滚动。
- **Shift+滚轮只看滚轮 args 的 `Modifiers`**（JS 从鼠标事件读 `shiftKey`），不依赖页面收到键盘事件；`keydown:Shift` 只给后续鼠标事件带修饰位就够。未点击、未派发 DOM 键盘事件时实测：普通一格纵移 120、Shift+一格横移 120、另一轴不动。Trimmed demo 以滚轮自带修饰位为准，不挂 `_shiftHeld` / `KeyUp`。
- **与浏览器原生的差异**：(a) 页面滚动容器不自行滚动工作流表面；(b) Shift+滚轮的原生横滚没了（用户已确认接受）；(c) 普通滚轮位移多一次 JS↔.NET 往返，这是「适配器持有滚轮、裁决来自 .NET」的固有代价。Ctrl+滚轮缩放不受影响（实测 Scale 1.00 → 0.91）。

### 三点六、内层滚动区与标尺/小地图的归属

内层容器（`.py-port-strip`，实测可滚上限 466）在默认适配器下 `scrollTop` 恒 0，外层每格 +120；bypass 组 `120 → 240 → 360 → 466`、到顶后外层才接手（浏览器原生链）。`.enum-fields` 同形。探针条件：滚轮会让外层滚动、卡片随之外移，固定光标连滚时第二格起打到的已不是目标；每格之前必须重新对准光标并用 `elementFromPoint` 确认命中。桌面那几家没有这个问题。

- 小地图的 DOM 父级是 `veloxdev-wf-surface`（滚动 div 的兄弟）；标尺在 `.veloxdev-wf-scroll` 内部、`canvas-host` 之后，由 `applyRulerPosition` 按 `scrollLeft/scrollTop` 反向平移钉在视口，浏览器原生滚动条在它上面。
- 标尺滚轮照常工作（外层 0→120→240）：`.veloxdev-wf-ruler` 的 CSS 是 `pointer-events:none`，事件穿透到画布滚动 div。

### 三点七、滚轮挂点、闸门与单轴写入

- **挂点在 surface 根**（`scrollerEl.closest('.veloxdev-wf-surface') || scrollerEl`）。实测小地图中心滚一格：外层 `[400,1240] → [400,880]`（+120）；标尺同样 +120。
- **闸门**（`innerScrollerHasRoom`，在 `preventDefault` 之前）：从 `e.target` 沿 `parentElement` 上行到滚动容器/surface 根（不含），`overflowY/X ∈ {auto,scroll}` 认容器，再判方向余量；有余量直接 return（不 preventDefault / 不 stopPropagation / 不路由 / 不滚画布），命中第一个容器即判。实测（注入 `sh=480/ch=100` 合成容器）：内层 120→240→360→380（到顶）、外层恒 520；第 5–6 格内层停 380、外层 520→640→760。到顶那一笔仍由内层消费（360→380，余量不够），画布下一笔才接手 —— 浏览器原生链行为。真实的 `.py-port-strip` / `.enum-fields` 初始 `scrollHeight == clientHeight`；把 `.py-port-strip-in` 临时撑到 `sh=916 ch=187`（max 729）后实测：内层 `0→…→729`，外层恒 353，到顶下一格外层 353→473。`.wf-card-scroll` 实测 `overflow:visible`，未误认成容器。
- **默认滚复用平移路径**：`scrollSurfaceBy` 先走 `surfaceRegistry[id].scrollBy`（= 平移/小地图那条，带 `growContent`+`expandCanvas`）。实测 `(0,0)` 向上滚一格：`ct=148, hh=2148`（撑开）；中部步长 +120。
- **`RequestWheelScroll` 带 `deltaX`**：向滚动 div 派发合成 `WheelEvent{deltaX:120,deltaY:0}` ⇒ `scrollLeft` +120。
- **单轴写入**：守卫在共享 `scrollBy` 上，「零增量轴在边缘」可区分：竖向已到底（max 763）时调 `scrollByDelta(id,50,0)` ⇒ `[763,1368] → [763,1368]`（不触发 `expandCanvas`）。两轴齐写会走 y 轴边界检查、凭空把画布撑大 800（由源码推出，非实测）。
- **Shift 抬起**：每个滚轮事件自带当时修饰位，松开 Shift 后下一格回竖滚。
- **未测**：Ctrl+滚轮落在小地图上（`initWheelZoom` 挂滚动容器 ⇒ 那里无缩放）。
- **Shift 宿主**：非 Trimmed Blazor demo 没有滚轮订阅（`Workflow.razor.cs` 明写 "No wheel subscription here"），Shift 宿主只在 Trimmed 各家 TreeView 里。`.node-body` 在本 demo 不渲染（通用节点用空白的 `WorkflowNodeView.razor`）。

---

## 四、改这里时最容易踩的坑（带依据）

### 1. 区域设置陷阱：把 `double` 写进 CSS/SVG

别家的动画产物是 CLR 值，不格式化进字符串。C# 按当前区域把 `double` 写成 `translateX(28,5px)`，浏览器直接丢弃声明，标尺刻度便停止跟随滚动；JS 的 `toFixed` 恒用 `.`，解析侧也要显式指定。

**正确写法**：
- `WorkflowNodeDragBehavior.razor.cs` 的 `WrapperStyle`、`WorkflowSurfaceBehavior.razor.cs` 的 `NodeZoomGeometry`、`WorkflowGridDecorator.razor.cs` 的 `FormatGridValue` —— 位置串/节点几何数组/标尺文字走 `InvariantCulture`。
- 写侧其余：`WorkflowGridDecorator.razor.cs` 的标尺厚度/两条 transform/刻度长度（`Css(double)`）、`WorkflowMinimapOverlay.razor.cs` 的宽高/节点半径/视口描边宽、`WorkflowSurfaceBehavior.razor.cs` 的 `--veloxdev-gs`、`WorkflowCanvasTransformBehavior.ToCss`、各模板条目的 `ToCss` rgba 与 `slot-view` 的 `SlotSizeCss`。
- 解析侧：`WorkflowSlotLayoutBehavior.razor.cs` 的 `OnSlotLayoutBatch` 传 `NumberStyles.Float, CultureInfo.InvariantCulture`；逗号小数点区域的默认风格含 `AllowThousands`，JS `toFixed(2)` 的 `.` 会被当千位分隔符，静默量错。
- demo 侧：`Examples/Workflow/Blazor/Demo/Demo/Components/Workflow/TemplateSlotView.razor.cs` 里 `N()` 上方注释写成了显式约定（「Razor 用当前区域写裸 double，逗号小数点会写出浏览器读不了的 SVG 属性」），`N()` 走不变文化；`TemplateLinkView.razor.cs` 的 `ToCss` rgba 走 `FormattableString.Invariant`；连线 path 链（`workflow-link-view/TemplateClass.razor.cs` 与其镜像 `Examples/Workflow/Blazor Trimmed/Demo/Components/Workflow/LinkView.razor.cs` 的 `ToCss`、`CanvasWidthCss`/`CanvasHeightCss`/`ThicknessCss`、`BuildCurve()`）全走不变文化。**适配器的缩放 JS 会用自己的 `Math.max`/`toFixed` 重写同一个 `d` 属性**（`wwwroot/veloxdev.workflow.js` 的 `linkCurveFromSlotElements`），格式分叉会让 settle 守卫每帧改回去，表现为缩放期间曲线反复闪。

刻意例外：`Examples/Workflow/*/{InfoOverlay}` 的 `scale.ToString("0.00")` 是 HUD 显示文字，不进 CSS、不被解析；按当前区域显示「1,25」是显示层的事。判据：在 Razor 适配器里搜 `ToString("0` 与 `double.TryParse`，每一处都要能回答「这个值会不会进 DOM / 来自 DOM」；会就带 `InvariantCulture`。

### 2. `OnWheelZoom` 里那两步顺序不能换，`EnsureNegativeCover` 不能省

`layout.Scale` 写入 → `WorkflowSurfaceMath.EnsureNegativeCover(Tree)` → 才读 `ActualOffset`/`ActualSize`（`WorkflowSurfaceBehavior.razor.cs` 的 `OnWheelZoom`）。漏掉 `EnsureNegativeCover` 的后果与别家同源：深缩放（`Scale ≲ 0.4`）下负侧内容越出固定负偏移、连线永久截断（[../extension.md](../extension.md) §二 #13）。JS 侧读到的 `reachW/H` 是浏览器里的可达内容宽度，不是模型值，夹取时用两者的大者（`OnWheelZoom` 里 `contentW/H` 的夹取）；不这样做，一次边缘平移过的宿主会被缩回去。

### 3. `WorkflowRuntimeIds` 的反向索引

`Ids` 是 `ConditionalWeakTable<object,string>`；`TryFind` 查 `ById` 字典（`Dictionary<string, WeakReference<object>>`），命中已死项时摘除，每 4096 次发号做一次全表清扫（`WorkflowRuntimeIds.cs` 的 `ById` / `SweepDeadLocked`）。不要退回遍历 CWT 的线性扫描 —— 那是 O(组件总数) × 每批每槽。

### 4. 两处「注释与代码不符」——按代码为准

- `WorkflowSlotLayoutBehavior.razor.cs` 的类文档与 `ChildContent` 文档说插槽元素暴露 **`data-slot-id`**，实际属性是 **`data-veloxdev-slot-id`**（`WorkflowSlotConnectionBehavior.razor` 的 `data-veloxdev-slot-id="@SlotId"`；JS 全部按 `data-veloxdev-slot-id` 查，见 `wwwroot/veloxdev.workflow.js` 的 `initSlotConnection` 与 `initSlotLayout` 的 `measure`）。照注释写会拿不到任何测量结果且不报错。
- `ViewPool.razor.cs` 类文档说渲染器自己做 diff/pooling、这里只是薄包装，但 `OnParametersSet` 做了「只在集合引用变化时才重快照」的优化 —— 只看注释会以为可以每帧随便 `StateHasChanged`；真那样做，父组件每渲染一次就 `ToArray()` 一次 O(N) 分配。`ItemsSource` 传引用稳定的集合并让它自己发 `CollectionChanged`。

### 5. 异步回调与组件生命周期的边界

`WorkflowMinimapOverlay.razor.cs` 现在有 `volatile bool _disposed` 守卫：`OnPipelineRenderRequested` 先看 `_disposed` 与 `_rebuildScheduled`，`RebuildAfterThrottleAsync` 醒来与 `InvokeAsync` 内都再判一次（`DisposeAsync` 置位），使「circuit 导航走了、16ms `Task.Delay` 回调还在路上」不会撞已释放组件。`WorkflowGridDecorator.razor.cs` 的 `OnFeedChanged` 直接 `InvokeAsync(StateHasChanged)`，没有 `_disposed` 判断；若该处出现 `ObjectDisposedException` 或「渲染已被释放的组件」，根因在那里（这是别家没有的一类窗口 —— 别家窗口活到进程结束，没有组件比进程先死）。

### 6. `WorkflowCanvasTransformBehavior` 是静态助手，不是组件

`WorkflowCanvasTransformBehavior.cs` 的类文档：Blazor 没有元素属性系统，它把 translate 偏移以数据和 CSS 串两种形态暴露出去。它不写任何东西、也不申请任何所有权；左右上扩展由 surface 自己的内容层做（`WorkflowSurfaceBehavior.razor` 的 `veloxdev-wf-canvas-content` div）；消费方再套一次 `transform` 会让坐标算两次。

### 7. `_Imports.razor` 一删，本工程所有 `.razor` 的 `@on…` 静默失效

`Src/Adapters/VeloxDev.Razor/_Imports.razor` 只做一件事：`@using Microsoft.AspNetCore.Components.Web`。删掉它不报错、不警告，但每个 `.razor` 的 `@on…` 都会被编成字面属性 `__builder.AddAttribute(10, "@onkeydown", "OnSurfaceKeyDown")`，浏览器不认识，表面根一个事件都收不到：Delete / Escape / 指针路由 / 右键菜单一起失效，而 `@ref`、组件标签照常工作。`@on…:preventDefault` / `:stopPropagation` 也落在这里 —— 少了它，页面上的原生右键菜单压不掉。这是工程级配置，与文件内容无关：把 demo 里能正常绑定的 `.razor` 搬进本工程也一样变字面量。

判据是生成代码那一句：名字不带 `@`、值是 `EventCallback` 才对（`AddAttribute(10, "onkeydown", EventCallback.Factory.Create<KeyboardEventArgs>(this, …))`），`:preventDefault` 要编成 `AddEventPreventDefaultAttribute`。看生成代码：`dotnet build … -t:Rebuild -p:EmitCompilerGeneratedFiles=true -p:CompilerGeneratedFilesOutputPath=<dir>`。

---

## 五、demo 侧的动画：`LateUpdate` 在纯组件 demo，连线流光归 JS

**`LateUpdate` 重渲染在 demo，不在适配器。** 订阅在 `Examples/Workflow/Blazor/Demo/Demo/Components/Workflow/TemplateSlotView.razor.cs` 的 `BuildSpin()`（注释：「它在当帧的写入落地后才触发，渲染的是刚写下的那帧」），写法是 `effect.LateUpdate += (_, _) => InvokeAsync(StateHasChanged);` —— 必须 `InvokeAsync`：循环在第一个 `pacer` 缺失的宿主上跑在线程池线程（见 `memory/modules/TransitionSystem/adapters/razor.md` §二·2）。`Src/Adapters/VeloxDev.Razor/` 下没有 `LateUpdate` 使用。这条 demo 里动画对象就是那个 `.razor` 组件自身（`Transition<TemplateSlotView>`，`BuildSpin()`），属性写入与重渲染在同一对象上 —— 别家是常态，这家是特例。

**连线流光已改为 JS 拥有**：`Examples/Workflow/Blazor/Demo/Demo/Components/Workflow/TemplateLinkView.razor.cs` 的 `Flow effect (JS-owned)` 区只做登记/更新（`flow.js` 的 `register` / `update` / `unregister`，`OnAfterRenderAsync` 里按 `_flowVersion` 推），逐帧动画在 `Examples/Workflow/Blazor/Demo/Demo/wwwroot/flow.js` 的共享 `requestAnimationFrame`（30fps、IntersectionObserver 关掉屏外链接）。Blazor 渲染频率因此回到「几何变了才画」，与动画时钟彻底脱钩。

---

## 六、连线交互（悬停命中 / Delete / 右键菜单）

连线交互是库与模板的能力：连线视图只画曲线并发布，**命中**由 Core 共享判定承担，高亮/删除归宿主/demo，`Blazor Trimmed` 与 Razor item template 同样开箱可用（判据见 `memory/specifications/item-template-specifications.md` §五）。

**右键菜单接线整体在适配器组件 `WorkflowSurfaceBehavior`** —— Razor 没有附着属性，用「参数 + RenderFragment」对应 Avalonia 的 `LinkMenuKey` + ContextMenu 资源：条目归宿主（`<LinkMenu Context="link">`），右键入口、坐标记录、定位、弹出、开合上报、Escape 全在组件里。宿主 code-behind 没有链接菜单接线；两个 demo 与模板的 `<LinkMenu>` 条目形状一致。

**重渲染订阅与展示助手在适配器**：订阅（树的节点/连线集合、树自身、虚拟连线与每个节点的 `Anchor`/`Size`，变化时 `StateHasChanged` 重渲染整棵子树）整在 `WorkflowSurfaceBehavior.razor.cs`，不在 `workflow-tree-view` code-behind（`SyncTreeSubscriptions` / `SubscribeTree` / `UnsubscribeTree` + 逐节点订阅；换树按模型实例比对重接，`DisposeAsync` 先摘订阅）。模板标记长在组件 `ChildContent` 里（`WorkflowSurfaceBehavior.razor` 渲染 `ChildContent` 那段）：表面 `StateHasChanged` 会重新执行 `ChildContent`，该 `RenderFragment` 由宿主在渲染期创建、闭包读宿主实例成员（`Tree`、`GridSpacing` 等），标记照常拿到新值。Trimmed 的 `TreeView` code-behind 只剩 `[Parameter]`；无头 Chrome + CDP 实测拖一条线进 `tree.Links` 后连线出现、节点拖拽同样工作。边界：表面重渲染不重渲染宿主页面本身，「表面之外」的读（非 Trimmed 侧栏的节点/连接计数）仍由页面自己订 `Nodes`/`Links` 维持。

模板标记用到的展示助手在公开静态类 `WorkflowPresentation.cs`：调色板（`MinorGridColor`/`RulerBackground`/`RulerTickColor`/`RulerDividerColor`/`NodeForegroundCss`）、`ToCss`/`HexByte`、默认节点标记用的 `InputSlotsOf`/`OutputSlotsOf`/`SlotNamesOf`（命名空间同适配器，标记里 `@WorkflowPresentation.X` 直接调）。模板符号 `surfaceBackground`（`template.json` 把 `TemplateSurfaceBackground` 替成 `#1E1E1E`）保留替换目标：模板把它直接传进表面的 `Background` 参数（`Src/Templates/VeloxDev.Razor.Templates/working/content/workflow-tree-view/TemplateClass.razor` 的 `Background="TemplateSurfaceBackground"`）—— 与 `surfaceBorderBrush/Thickness/CornerRadius` 三个无目标参数不同。

**单主守卫由树的 `LinkRemoved` 提供**：菜单所指连线一旦离开 `tree.Links`（Delete / Agent / Undo / 任何删除路径），树报 `LinkRemoved`（`Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Components/Helpers/ITreeHelper.cs` 的 `LinkRemoved`、`Templates/Helpers/TreeHelper.Generic.cs` 的 `LinkRemoved`）—— 输入路由不自行解 `IsSuspended`。Razor 处理在组件内：`WorkflowSurfaceBehavior.razor.cs` 的 `WireLinkMenu` 在订 `Input.PointerPressed` 的同一处订 `LinkRemoved`（`_menuLinkRemoved`），只做「是我这份菜单（`ReferenceEquals(MenuLink, link)`）就 `CloseLinkMenu()`」；`CloseLinkMenu` 照常复位 `IsSuspended`。

| 事 | 落点 |
|---|---|
| 命中 | `Examples/Workflow/Blazor/Demo/Demo/Components/Workflow/TemplateLinkView.razor` 里画线的 `<g>` —— 只给它一层 `pointer-events="@HitTargetCss"`（`"stroke"`，虚拟连线 `"none"`，`TemplateLinkView.razor.cs` 的 `HitTargetCss`）；`<svg>` 的 `pointer-events:none` 未动 |
| 悬停转发 | `TemplateLinkView.razor.cs` 的 `OnPointerEnter` / `OnPointerExit` —— 把 `SurfacePointerKind.Entered/Exited` 交给表面的 `RoutePointerAsync`；没有 `IsSuspended` 判断（挂起由 `WorkflowInput.ApplyDefault` 在 `IsSuspended` 时直接返回挡掉：`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Events/WorkflowInput.cs` 的 `ApplyDefault`） |
| 右键入口 | `WorkflowSurfaceBehavior.razor` 的表面根 —— `@oncontextmenu="OnSurfaceContextMenu"` + `@oncontextmenu:preventDefault="true"`；`OnSurfaceContextMenu`（`.razor.cs`）先把客户端坐标取整成整数字符串（避开区域设置），再 `RoutePointerAsync(SurfacePointerKind.Pressed, e.ClientX, e.ClientY, Wf.MouseButton.Right)`。demo 的 `div.wf-canvas-wrapper` 上另有一条 `@oncontextmenu="OnCanvasContextMenu"`，那是**节点多选组的右键菜单**（`NodeSelection`），不是链接菜单；链接菜单入口只有表面根一条 |
| 弹菜单 | 组件 `WireLinkMenu` 订输入面 `Input.PointerPressed` → `ShowLinkMenu`：判右键、`e.Target` 是连线且 `LinkMenu` 非空，再判 `e.Handle.PreventDefault`（连线自己可否决），通过后 `MenuLink = link` 并置 `input.IsSuspended = true`（`WorkflowSurfaceBehavior.razor.cs` 的 `ShowLinkMenu`）。输入路由按树取用（`WorkflowInput.For`，Core 缓存），换树按实例比对重接 |
| 收菜单 | 组件 `CloseLinkMenu` 清 `MenuLink` 后复位 `input.IsSuspended` —— 点面板（`OnMenuPanelClick`）、点透明 backdrop、按 Escape（`OnSurfaceKeyDown`）三处都走它。`WireLinkMenu` 内的 `LinkRemoved` 处理只判 `ReferenceEquals(MenuLink, link)` 后调它 |
| 菜单 chrome | `WorkflowSurfaceBehavior.razor` 里 `MenuLink` 非空时的 backdrop + 面板，类名 `.wf-link-menu-backdrop` / `.wf-link-menu` / `.wf-link-menu-item`；样式在 `Src/Adapters/VeloxDev.Razor/wwwroot/veloxdev.workflow.css`（宿主经 `App.razor` 已加载），demo `wwwroot/app.css` 的 `.wf-link-menu*` 基础样式保留同名与红色 hover 覆盖 |
| 条目 | 宿主传给组件的 `LinkMenu`（`RenderFragment<ILinkComponent>`，`WorkflowSurfaceBehavior.razor.cs` 的 `[Parameter]`）。demo `Components/Pages/Workflow.razor` 的 `<button class="wf-link-menu-item" @onclick="() => link.DeleteCommand.Execute(null)">Delete</button>`；模板与 Trimmed 的 `TreeView.razor` 同形。与 Avalonia `Command="{ReflectionBinding DeleteCommand}"` 同义，宿主 code-behind 零接线 |
| 选中视觉 | `TemplateLinkView.razor.cs` 的 Interaction 区（`SelectedColor = "#FFFFFFFF"`、`SelectedWidthBonus = 1.5`、`BodyOpacity` 0.55→0.85；`IsLit` = `_hover` 或 `IsSelected`）。`IsSelected` 来自组件公开的 `MenuLink`：`IsSelected="@(_surface?.MenuLink == link)"`（demo 页，表面 `@ref`）—— 指针移到菜单上后连线本地 `_hover` 会灭，选中态由菜单状态维持。这是 demo 独有；模板/Trimmed 的连线视图没有选中态 |
| 键盘焦点 | 悬停收焦点由组件做：`RoutePointerAsync` 命中后 `_surfaceRoot.FocusAsync(preventScroll: true)`（`WorkflowSurfaceBehavior.razor.cs`）。`Delete` 与 `Escape` 都由表面根的 `@onkeydown`（`.razor` 表面根 → `OnSurfaceKeyDown`）收口；demo 连线层没有 `tabindex` / `@ref` / `@onkeydown` |

1. **命中半径 = 画出来的最外圈管壁的半宽（实测 ±5.5px）**，靠浏览器原生 `pointer-events: stroke` 拿到，没加额外透明宽描边、没加元素。静止态最外层管壁宽 = `LitThickness + 9 = 11px`（`TemplateLinkView.razor.cs` 的 `HaloOuterWidth`），半宽 5.5；选中态 `LitThickness = 2 + 1.5` ⇒ 12.5px，命中面随画出来的范围一起变大。实测（无头 Chrome + CDP 真手势）：沿弧长中点做法向二分，边界正好 `stroke-width: 11px` 的一半；8px / 20px 处 `elementFromPoint` 落到 `<div>`；整块 svg 盒子（2580×1252px）的左上角也落到 `<div>` ⇒ 不是包围盒。七家一致的不是半径数值，而是「不超出画出来的范围」。
2. **`@foreach (var link in tree.Links)` 必须带 `@key="link"`**（`Components/Pages/Workflow.razor`）。没有它时删掉一条连线，DOM 会少两个 svg —— `TemplateLinkView` 的 `CanRender` / `IsVirtual` / 端点订阅只在 `OnInitialized` 里 `Sync(Link)` 播种（`TemplateLinkView.razor.cs` 的 `Sync`），按位置复用会把这几样连同悬停状态交给旁边那条线；模型只少 1 条（`tree.Serialize()` 可证）。
3. **`FocusAsync` 的 `preventScroll: true` 是必须的**：表面根和画布一样大，让它自己滚进来会把画布拽走；`outline:none` 也是必须的（缺少会让整张画布套焦点框；选中线的白色就是焦点指示）。焦点这一路不触发页面重渲染 —— 收焦点在组件里（`RoutePointerAsync`），高亮是每条线自己的本地态（`TemplateLinkView.razor.cs` 的 `IsLit` / `BodyOpacity`，订自己的 `Input.PointerEntered/Exited`），页面不订按组件事件。
4. **原生右键菜单被整个表面无条件压掉**：`@oncontextmenu:preventDefault="true"` 是渲染期指令（值渲染时定死，没法按「这一次有没有命中连线」逐次决定）；表面对整块画布一律 `preventDefault`，筛选只能放进事件里做（`e.Target` 不是连线才不弹，`ShowLinkMenu`）。否决菜单在更靠前一级（连线自己）订同一条 `Input.PointerPressed` 置 `e.Handle.PreventDefault`，`ShowLinkMenu` 读它。

**右键入口只有表面根一条**：连线视图 `<g>` 上没有 `@oncontextmenu`，`TemplateLinkView` 没有右键参数（`TemplateLinkView.razor` 的 `<g>` 只有 `pointer-events` / `onmouseenter` / `onmouseleave`）—— 留两条时同一次右键会被 `g` 与表面根各喂输入路由一次。宿主页上也没有链接右键入口（`Workflow.razor` 的 `wf-canvas-wrapper` 上那条属于节点多选组菜单，见上表）。

已知代价：菜单打开时透明 backdrop 会吞掉画布手势（`WorkflowSurfaceBehavior.razor` 的 `MenuLink` 非空分支），此时右键另一条线只是先关掉菜单。悬停/选中的重绘只落在连线视图自己（`TemplateLinkView.razor.cs` 的 `IsLit` / `BodyOpacity`），不会整页重渲染。demo 页为选中态保留唯一的链接菜单相关代码：一个 `_surface`（`@ref`）读组件的 `MenuLink`。

---

## 七、核不到的东西

- **多 circuit（Blazor Server）下的选中/菜单状态**：`MenuLink` 是组件实例字段（`WorkflowSurfaceBehavior.razor.cs`，一个表面一份；demo 的选中态读的就是它）。刻意不是 static，避开 Avalonia 那种进程级 static 在 Server 上串户，但只跑了单标签页。
- **触摸/笔**：CDP 只打了鼠标；`pointer-events: stroke` 本身与指针类型无关，未实测。

## 八、并发边界

- `ComputeCanvasSize` 与 `SubscribeNodeChanges` 先对 `Tree.Nodes` 取 `ToArray`：节点几何 getter 可能改动集合（`WorkflowSurfaceConcurrencyHeadlessTests.Surface_SurvivesNodesChangingDuringTheCanvasSizeScan`）。
- `TransitionSystem/UIThreadInspector.PostCore` 把 `context.Post` 的异常转成 false；`PostAsync` 不会拿着永不完成的 TCS 等下去（`UIThreadInspectorHeadlessTests.PostAsync_ReturnsFalseWhenTheContextThrows`）。静默丢弃仍只能由帧侧取消标记兜住。
