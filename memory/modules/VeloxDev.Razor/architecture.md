# VeloxDev.Razor — 架构

> 代码：`Src/Adapters/VeloxDev.Razor/`（`WorkflowSystem/AttachedBehaviors/` 是 `.cs` 与 `.razor` 两组文件；`WorkflowSystem/Input/RazorInputMapper.cs`、`PointerInputPacket.cs`、`PointerHitResult.cs`；`TransitionSystem/`；`Src/Adapters/VeloxDev.Razor/DynamicTheme/ThemeValueConverters.cs`；顶层 `GlobalUsings.cs`、`Scripts/*.ts`、`tsconfig.json`），另有 `_Imports.razor`、`wwwroot/veloxdev.workflow.css`、构建产物 `wwwroot/veloxdev.workflow.js`。本包依赖 `VeloxDev.Core` + `VeloxDev.Core.WebAssembly`（浏览器帧时钟、`BrowserFrames` 与 WASM 基座在后者）。
> **本模块没有 `adapters/` 子目录**（模块名即平台）。三条轴的平台差异分别落在
> `memory/modules/WorkflowSystem/adapters/razor.md`、`memory/modules/TransitionSystem/adapters/razor.md`、
> `memory/modules/Templates/adapters/razor.md`。

---

## 一、一个项目、三条轴

Razor 类库（`Microsoft.NET.Sdk.Razor`），带 `wwwroot/`。三条轴的契约在 C#；WorkflowSystem 的几何与手势决策在 Core/C#，浏览器层只做 DOM 测量、属性写入、指针捕获与回调转发。

| 轴 | Core 契约 | 本项目落点 | 平台差异记在哪 |
|---|---|---|---|
| WorkflowSystem | 七个视图角色 + 模型事件 + 输入路由 + 表面帧 | `WorkflowSystem/AttachedBehaviors/`（`.cs` + `.razor`）+ `WorkflowSystem/Input/` + `Scripts/veloxdev.workflow.ts` | `memory/modules/WorkflowSystem/adapters/razor.md` |
| TransitionSystem | 宿主 / 解释器 / 调度器 / 采样器 | `TransitionSystem/`（平台类型 + 一个采样器） | `memory/modules/TransitionSystem/adapters/razor.md` |
| DynamicTheme | `IThemeValueConverter` | `DynamicTheme/ThemeValueConverters.cs` | `memory/modules/DynamicTheme/architecture.md` §六 |

**三条轴在程序集内互不引用**：`AttachedBehaviors/` 下零 `Transition<T>` / `Interpolator` / `ThemeManager` 符号，`TransitionSystem/` 下零 `Workflow` 符号。跨轴只能在宿主侧接线。

**不解决什么（常被误以为在这里）：**

| 不在模块内 | 实际归谁 |
|---|---|
| 七个角色的职责、契约成员、注册位置 | `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 |
| 表面帧、滚动器、恢复、缩放、连线曲线、槽位/连接/拖拽规则 | Core `WorkflowSurfaceFrameBuilder`、`SurfaceScrollerCore`、`SurfaceViewportRestoreCore`、`WorkflowSurfaceMath`、`LinkCurve`、`SlotLayoutPipelineCore`、`SlotHitTestEx`、`MinimapPipelineCore` |
| 平台输入到 Core 输入的翻译 | `WorkflowSystem/Input/RazorInputMapper.cs`（键名、修饰位、鼠标键、租借与路由） |
| 模型事件到宿主 sink 的转发 | `WorkflowSystem/AttachedBehaviors/WorkflowEvents.cs`（`Attach` 转调 Core `WorkflowEventRelay`） |
| 画布平移偏移供模板使用 | `WorkflowSystem/AttachedBehaviors/WorkflowCanvasTransformBehavior.cs`（`GetOffset` / `ToCss` / `GetTransformStyle`） |
| 生成器 / 分析器 | 本项目不引用分析器包，`VeloxDev.Razor.csproj` 只引用 `VeloxDev.Core` |
| `dotnet new` 模板包 | `Src/Templates/VeloxDev.Razor.Templates/`（形状见 `memory/modules/Templates/adapters/razor.md`） |
| 人面向的「怎么用模板搭 Blazor 工作流视图」 | `skills/veloxdev-create-workflow/references/practices/gui/razor.md` |

---

## 二、TypeScript 源码与浏览器层

### 2.1 源码与构建契约

| 文件 | 角色 |
|---|---|
| `Scripts/veloxdev.workflow.ts` | 唯一的适配器 JS 源码；构建到 `wwwroot/veloxdev.workflow.js`（被 `.gitignore` 忽略） |
| `Scripts/globals.d.ts` | TS 全局类型与 `window.veloxdevWorkflow` 的公开 API 声明 |
| `tsconfig.json` | ES2020 / strict / `noEmitOnError`；`rootDir: Scripts`，`outDir: wwwroot` |
| `wwwroot/veloxdev.workflow.css` | 外观与测量契约（见 §2.5） |

`VeloxDev.Razor.csproj` 的 `Microsoft.TypeScript.MSBuild` 7 在构建前运行 `tsc -p tsconfig.json`；输出不纳入 git，改 JS 只改 `.ts`。Demo 的 `Scripts/*.ts` 走同一模式编译到各自 `wwwroot/`（忽略）。
`veloxdev.workflow.ts` 包在 `window.veloxdevWorkflow` IIFE 里，底部另有 ES 模块 `export const` 块；C# 通过模块导入调用，`window` 面留给宿主脚本。JS 里另有两个 `window` 级工具函数 `downloadFile` / `openFileDialog`，适配器自己不用，只有 demo 调。

### 2.2 谁调用谁：表面导入一次，子孙借用，`init*` 返回句柄

适配器不注入 CSS（宿主自己在 `App.razor` 写 `<link href="_content/VeloxDev.Razor/veloxdev.workflow.css">`）。JS 路径硬编码为

```
import "./_content/VeloxDev.Razor/veloxdev.workflow.js"
```

由 `WorkflowSurfaceBehavior` 在 `OnAfterRenderAsync(firstRender)`（`IsEnabled` 为真时）导入一次，并把它包进 `CascadingValue TValue="WorkflowJsModuleHandle"`（`WorkflowSurfaceBehavior.razor`；表面同时级联自身与 `SurfaceViewportFeed`）。子孙组件（`WorkflowNodeDragBehavior`、`WorkflowSlotLayoutBehavior`、`WorkflowSlotConnectionBehavior`、`WorkflowMinimapOverlay`）在 `OnAfterRenderAsync` 里经 `ResolveModuleAsync()` 等待 `SharedModule.Ready` 借用同一份 `IJSObjectReference`；表面未启用或导入失败时 `WorkflowJsModuleHandle.SetUnavailable()` 让它们各自回退到自己的导入，只有 fallback 的拥有者负责释放。

表面支持运行时 `IsEnabled` / `ZoomEnabled` 变化：`WorkflowSurfaceBehavior` 在 `OnParametersSet` 记录变更，`OnAfterRenderAsync` 里调用 `InitializeSurfaceAsync` / `TeardownSurfaceAsync` 与 `SyncWheelZoomAsync`；`WorkflowMinimapOverlay` 的 `IsMinimapVisible` 变化会重建 JS 句柄。其余组件的 `IsEnabled` 仍在 `firstRender && IsEnabled` 读一次，运行时换开关 = 重新挂载。

**模块内部是「按 scroller id 键控的模块级字典」**（坑见 §六·2）：
`surfaceStates`（每表面全部状态）、`slotLayoutEntries`、`minimapRects`，另有一个全局递增的 `nodeDragSessionSeq`。键一律是滚动器的 DOM id（即 `WorkflowSurfaceBehavior.ScrollViewerId`，默认 `"veloxdev-wf-scroll"`）。

### 2.3 DOM 钩子与跨端契约

**（a）JS 用 `document.getElementById(scrollerId)` 找滚动器，其余靠 class 找**：`.veloxdev-wf-canvas-host` / `-canvas-content` / `-grid` / `-axis-x` / `-axis-y` / `-canvas` 一律 `querySelector`。`CanvasId`（默认 `"veloxdev-wf-canvas"`）只渲染成元素 id；它只用于对齐 XAML 那几家的 `CanvasName`，JS 不读它。

**（b）适配器写、JS 读的 DOM 钩子：**

| 钩子 | 写在哪 | JS 拿它做什么 |
|---|---|---|
| `data-veloxdev-node-id` | `WorkflowNodeDragBehavior.razor`（id 来自 `WorkflowRuntimeIds.Get`） | 节点拖拽、`hitTargetOf`、帧应用到节点包装元素 |
| `data-veloxdev-slot-id` | `WorkflowSlotConnectionBehavior.razor` | `hitTargetOf`、槽位测量、连接手势起点 |
| `data-veloxdev-layer` | `WorkflowNodeDragBehavior.razor` / `WorkflowSlotConnectionBehavior.razor` | `hitTargetOf` 读回图层，随 `PointerInputPacket.Layer` / `PointerHitResult.Layer` 交给输入路由 |
| `data-veloxdev-ruler-thickness` | `WorkflowGridDecorator.razor` | JS 测量标尺带厚度，随 `OnSurfaceMetricsMeasured` 回报；标尺刻度位置由组件参数自身渲染 |

**（c）消费方（模板 / demo）写、JS 读的钩子 —— 适配器保证不了：**

| 钩子 | 谁写 | 漏了会怎样 |
|---|---|---|
| `.veloxdev-wf-node-card` | 模板/demo 的 node-view | 节点包装元素仍定位/定尺寸，卡片不按 `cardScale` 缩放 |
| `.veloxdev-wf-slot-svg` | 模板/demo 的 slot-view | `glyphRect` 退化成量整个插槽盒，锚点会因内联 SVG 的基线间隙漂 |
| `data-veloxdev-link-id` | 模板/demo 的 link-view | `applySurfaceFrame` 找不到该连线 SVG；缩放/拖拽/插槽更新不改曲线，不报错 |
| `data-veloxdev-link-curve` | 模板/demo 里画曲线的那一个元素 | 该视图只收折线路径；标记元素收三次曲线；缺失时不报错 |

**（d）JS → .NET 载荷：**

| 方向 | 名字 | 形状 |
|---|---|---|
| JS → .NET | `OnPointerInput`（`WorkflowSurfaceBehavior.razor.cs`） | `PointerInputPacket`：`kind`、`localX/Y`、`clientX/Y`、`button`、`clickCount`、`modifiers`、`targetId`、`layer`、`epoch`、`frameId`、`scrollX/Y`、`viewportWidth/Height`、`fromMinimap` |
| JS → .NET | `RequestPressVerdict`（表面/节点/插槽）/ `RequestWheelVerdict` / `RequestWheelScroll` | 局部坐标、按键、修饰位、命中 id；`RequestWheelScroll` 返回 `WorkflowWheelScrollResult { Prevented, Frame }`；`initWheelScroll` 在发请求前先 `applyLocalScrollPrediction`，被否决（无帧）时调 `CaptureSurfaceFrame` 取权威帧校准本地滚动 |
| JS → .NET | `OnWheelZoomRequest` / `OnWheelZoom` | `OnWheelZoomRequest` 一次往返内先路由滚轮否决、未否决再缩放（`initWheelZoom` 用这条）；`OnWheelZoom` 保留为不路由否决的旧入口；两者共用 `ZoomCoreAsync`；另 `CaptureSurfaceFrame` 返回当前视口/滚动帧 |
| JS → .NET | `OnSurfaceScroll` / `OnSurfaceMetricsMeasured` | 实时滚动/视口，以及 DOM 事实 `surfaceWidth/Height, verticalScrollBar, horizontalScrollBar, rulerBand` |
| JS → .NET | `OnSurfacePan` | 平移增量，返回 `WorkflowSurfaceFrame` |
| JS → .NET | `OnSlotMeasurementBatch`（`WorkflowSlotLayoutBehavior.razor.cs`） | `SlotMeasurementBatch`：`epoch/frameId/requestId/nodeId/expectedSlotCount/hostWidth/hostHeight/slots[]` |
| JS → .NET | `OnNodeDrag` / `OnNodeDragEnd`；`OnSlotConnectionStart/Move/End/Release/Cancel` | 返回 `WorkflowSurfaceFrame`（带 `drag` 元数据）或 void；见对应行为组件 |
| JS → .NET | `OnMinimapPointerInput`（`WorkflowMinimapOverlay.razor.cs`） | `PointerInputPacket` 的 minimap 子集（overlay-local 坐标、按键）；返回是否开始拖拽 |
| JS → .NET | `OnMinimapAreaMeasured` / `OnMinimapScrollRange` | 独立小地图（无表面指标 feed）的 DOM 测量回退 |
| .NET → JS | `applySurfaceFrame`（`WorkflowSurfaceFrame`） | 平移/宿主范围/滚动/节点折叠几何/连线最终 `d`/标尺预留；按 `epoch` + `frameId` 过滤过期帧；初始帧经 `BuildContentGeometry` 也携带全量节点与连线控制点 |
| .NET → JS | `initSurface` / `initWheelZoom` / `initWheelScroll` / `initNodeDrag` / `initSlotConnection` / `initSlotLayout` / `initMinimap` | 句柄（`dispose`）；`initSlotLayout` 另带 `request()` |
| .NET → JS | `setNodePosition` / `setNodeSize` | 节点包装元素位置 / 尺寸与卡片缩放 |
| .NET → JS | `setMinimapViewportRect` / `refreshMinimapNodes` / `setMinimapNodeRect` / `applyMinimapNodeRects` | 小地图视口块与节点矩形；JS 只写 SVG 属性 |
| .NET → JS | `resolvePointerHit`（右键菜单）/ `toCanvasLocal`（公开 `RoutePointerAsync`）/ `getViewportSize` / `scrollToPosition` / `scrollToRatio` | 单次查询 / 导航辅助 |

周期与时钟字段统一由 `WorkflowSurfaceFrame` 携带：`epoch` 标识表面实例，`frameId` 在表面内单调递增；JS 拒绝不匹配的 epoch 与不新于已应用帧号的帧。`WorkflowSurfaceFrameBuilder.BuildFrame` 决定 `translate = rulerReserve + ActualOffset`、`extent = rulerReserve + contentExtent`，滚动目标按调用方给的物理滚动坐标原样下发。

### 2.4 Core/C# 决策与 JS 薄层

| 领域 | 权威实现 | JS 负责 |
|---|---|---|
| 表面平移/滚轮/越界/居中/恢复 | Core `SurfaceScrollerCore`（经 `RazorSurfaceScrollHost`）、`SurfaceViewportRestoreCore`、`WorkflowSurfaceMath.ClampScrollOffset`（`DefaultPanExtendRatio = 0.15`） | 写 `scrollLeft/Top`、应用帧、读滚动/视口事实、本地乐观平移与滚轮预测（一次请求在飞、pending 合并，由返回帧校正；否决时用 `CaptureSurfaceFrame` 帧校准） |
| 缩放 | `WorkflowSurfaceBehavior.OnWheelZoomRequest` / `OnWheelZoom` → `ZoomCoreAsync`：`WorkflowSurfaceMath.ZoomFactor/NextZoomScale/WorldAtViewportCenter/PivotCenterScroll/EnsureNegativeCover`；`PredictSlotAnchors` + `RecordSlotAnchorScale` 先把模型槽位锚点折叠到新尺度，两个 `ZoomCenter` 分支都提交一帧 | `initWheelZoom` 合并滚轮净增量、同步 `preventDefault`、`armZoomGuard` 后一次 `OnWheelZoomRequest`（否决与缩放同一次往返）；应用帧 |
| 节点几何/连线 | `WorkflowSurfaceFrameBuilder`（节点折叠 rect/cardScale；`LinkCurve.LinkCurvePoints` + `WorkflowLinkPathFormatter`；`BuildLink` 的 `slotScaleSelector`/`currentScale` 按端点实测缩放预测） | `applySurfaceFrame` 写 wrapper/card 样式与路径 `d`；`measureSlotCenters` 只测量 |
| 节点/组选拖拽 | `WorkflowNodeDragBehavior.OnNodeDrag/OnNodeDragEnd` → `INodeDeltaMove.MoveBy` / `MoveCommand` + `WorkflowNodeDragFrame`；组选由 `[data-veloxdev-group-drag]` 句柄与 `[data-veloxdev-group-selected]` / `[data-veloxdev-selection-frame]` 标记驱动本地预览 | 节点拖拽乐观本地位置、pointer capture、rAF 合并、应用返回帧、拒绝时回滚、`data-veloxdev-dragging`；组选按下按指针位移同步平移选中 wrapper 与选择框/阻断层，`setNodePosition` 与服务端选择框样式写回按权威位置 rebase 本地 base 并立即刷新 DOM（持续 overflow 跟随），释放后回齐；两类拖拽都用最近帧控制点为相连连线生成 `linkPreviews`（组选同步重算）并由帧校正 |
| 插槽连接 | `WorkflowSlotConnectionBehavior`：`SendConnectionCommand`、`StandardSetPreviewReceiver`、`SlotHitTestEx` 预览/落手、`ReceiveConnectionCommand` / `ResetVirtualLink`；`SlotMeasurementAnchor` | pointer capture、rAF 合并、发送局部坐标、应用虚拟连线帧；DOM id 只作为未测量槽位回退 |
| 槽位测量 | `SlotLayoutPipelineCore`（`RequestMeasure` + `SlotMeasurementBatch` + `WorkflowLayoutStamp`：0.01 容差、NaN 首写、图层保留、完整性认证） | `initSlotLayout` 量中心/可见性并带 `epoch/frameId/requestId` 回报；`ResizeObserver` + `childList` `MutationObserver` + 窗口 resize 作为 DOM-only 触发 |
| 输入路由 | `WorkflowInput` + `RazorInputMapper`（唯一翻译点）；`OnPointerInput` 路由 `Moved/Entered/Exited/Pressed/Released/Wheel/CaptureGained/CaptureLost` | 计算 canvas-local 坐标、DOM 命中 id/layer、hover 生命周期事件、pointer capture 通知、同步 `preventDefault` 与手势裁决调用 |
| 小地图 | `MinimapPipelineCore`：映射、放置、`PointerPressed/Moved/Released/CaptureLost`、`NavigateTo`；`SurfaceMetrics`/`SurfaceViewportFeed` 驱动 `MappedViewport` | `initMinimap` 发 overlay-local 指针包、写视口块/节点矩形属性、处理 pointer capture、`lostpointercapture` |
| 标尺/网格 | `WorkflowGridDecorator` 只渲染刻度窗口（`EnsureWindow`）与带背景；`SurfaceMetricsPush.PushGrid` 写偏移并同步虚拟化 inset | `applyRulerPosition` 是刻度层 transform 的唯一实时写手：`translate = frame.translate − scroll`；标尺带固定在滚动视口 |
| 覆盖层/可用区 | 表面从 JS 回报的 DOM 事实构造 `SurfaceMetrics`（`BuildSurfaceMetrics`），`SurfaceMetricsPush.PushViewport` 写树视口并持久化；`SurfaceViewportFeed.Publish(viewport, metrics)` 同时广播视口与指标 | 只量 `offsetWidth/clientWidth`、标尺带厚度；不计算可用区 |

`WorkflowGeometryScope`（`AsyncLocal<int>` 深度）罩住 `ZoomCoreAsync`：缩放事务内节点的 `PropertyChanged` 几何写手让位，`applySurfaceFrame` 是该帧唯一几何权威。`WorkflowNodeDragBehavior` 缓存最近已同步/盖章的 `Anchor`/`Size`，虚拟化 tick 每 100ms 无条件重发相同值时跳过 `setNodePosition`/`setNodeSize`。`WorkflowSurfaceBehavior` 另有 300 ms 的 `GUARD_TAIL_MS` MutationObserver 守卫：迟到 Blazor 渲染若改写守卫窗口内的节点包装样式或连线 `d`，JS 用守卫几何覆写。缩放请求发出前 `armZoomGuard` 先以当前 DOM 或上次帧几何（`lastNodes`/`lastLinks`）预装守卫，帧到达后 `ensureGuard` 再换成帧几何；真实 `pointerdown` 清空守卫。

### 2.5 CSS 是测量契约的一部分

| 声明 | 为什么承重 |
|---|---|
| `.veloxdev-wf-canvas-host { width:0; height:0 }`（`veloxdev.workflow.css`） | 宿主尺寸只由 JS 写；给 CSS 一个初值会让 Blazor 重渲染把已有尺寸缩回去 |
| `.veloxdev-wf-canvas-content { position:absolute; left:0; top:0 }` | 内容层靠 `left/top` 被 JS 平移到 `rulerReserve + ActualOffset`，世界原点落在网格/坐标轴交点 |
| `.veloxdev-wf-slot { display:inline-flex; align-items:center; justify-content:center; line-height:0 }` | 让插槽包装盒紧贴字形，`getBoundingClientRect` 的中心落在图形上 |
| `.veloxdev-wf-slot-svg { display:block }` | 同上的另一半（消除内联 SVG 基线间隙） |
| `.veloxdev-wf-ruler` + `.veloxdev-wf-ruler-inner` | 标尺覆盖层在滚动容器内，JS 把外层钉到滚动视口、内层按帧平移；C# 不写 transform |
| `.veloxdev-wf-minimap-inner` 的内联 `top/right/width/height` | 放置由 `SurfaceMetrics.Available` 与组件宽度/高度计算；内层 `pointer-events:auto`，外层层 `none` |

### 2.6 小地图、指标与覆盖层

- 表面收到 `OnSurfaceMetricsMeasured` 后调用 `UpdateViewportMetrics`：`SurfaceMetrics.Create(scroll, contentActualOffset, viewport, surfaceWidth/Height, rulerBand, vertical/horizontalScrollBar, margin:0)` → `SurfaceMetricsPush.PushViewport` → `_feed.Publish(_viewport, metrics)`。`WorkflowSurfaceViewportFeed`（Core 类型 `SurfaceViewportFeed`）的订阅者在收到 `Changed` 时同时读 `Current` 与 `CurrentMetrics`。
- `WorkflowGridDecorator.OnFeedChanged` 用 `SurfaceMetricsPush.PushGrid(metrics, this, vp.Tree)` 写偏移/虚拟化 inset，再 `EnsureWindow` 决定是否重渲染刻度窗口；标尺刻度层无 C# transform，JS `applyRulerPosition` 独占实时 transform。
- `WorkflowMinimapOverlay` 订阅同一 feed：滚动时只 `InvalidateViewport` + `Refresh` 更新 Core 的 `MappedViewport`，把精确 `x/y/w/h` 用 `setMinimapViewportRect` 推给 JS；节点映射不变时不重算。映射/放置变化才 `Recompute`（Core `Render` → `UpdateNodeLayer`；`MinimapNodeLayer` 只在挂载/层重建或 `Fill`/`RadiusCss` 变化时渲染）。
- 小地图指针：JS `initMinimap` 以 `.veloxdev-wf-minimap` 浮层原点计算 overlay-local 坐标，随 `PointerInputPacket`（`fromMinimap: true`）发给 `WorkflowMinimapOverlay.OnMinimapPointerInput`；Core 管线决定命中、导航与拖动。`RazorMinimapViewportHost` 以逻辑滚动坐标（物理滚动 − 表面 `RulerReserve`）喂 Core，`ApplyScroll` 调 `WorkflowSurfaceBehavior.ApplyMinimapScroll` 走表面帧路（模型越界写入 `NegativeOffset`/`PositiveOffset`，再经 feed 推回视口块）。表面输入路由忽略 `fromMinimap` 包；小地图 JS 的 pointer/contextmenu 事件 `stopPropagation`，不进入表面路由。
- 独立小地图（无表面 feed）仍可用 `OnMinimapAreaMeasured` / `OnMinimapScrollRange` 的 JS 测量回退；`RazorMinimapViewportHost.ApplyScroll` 在其模块可用时退回 `scrollToPosition`。
- `InfoOverlay` 是 demo 组件（`Examples/Workflow/Blazor*/.../InfoOverlay.razor.cs`），读 `SurfaceViewportFeed` 与模型；适配器不实现 HUD。

---

## 三、`TransitionSystem/`：注册与工厂

| 要注册的东西 | 注册点 | 什么时候真的发生 |
|---|---|---|
| 采样器（`string`） | `Interpolator` 的静态构造（`TransitionSystem/Interpolator.cs`） | 第一次构造 `Transition<T>` 时（Core 的字段初始化器 `new()`） |
| 宿主/解释器/优先级 | `TransitionScheduler` 的类型实参（`TransitionScheduler.cs`） | 编译期写死 |
| DynamicTheme 的调度器工厂 | `Interpolator.CreateScheduler` | 宿主必须显式调 `ThemeManager.SetPlatformInterpolator(new Interpolator())` |

没有程序集级入口，也没有 `Initialize()`；只有 `Interpolator` 的静态构造。工厂写 `FindOrCreate` 而不是 `new`（`Interpolator.CreateScheduler`）—— 只有它会把调度器按 target 归档。

`Transition<T>` 的 `Property` 是逐类型手写的重载表（`Src/Adapters/VeloxDev.Razor/TransitionSystem/Transition.cs`，首个重载是 `int` 版本；`#if !NETSTANDARD2_0` 块包住 `Vector2` / `Vector3` / `Vector4` / `Quaternion`，本家两个 TFM 都不是 `NETSTANDARD2_0`，恒为真）。缺口（`long` 声明不出来、`decimal` 声明得出但无采样器）在 `memory/modules/TransitionSystem/adapters/razor.md` §二·3；在这家，漏登记采样器的症状是「写不出来」（该表没有泛型兜底）。`TransitionInterpreter.CreateFramePacer` 返回 `BrowserFrames.CreateFramePacer()`（已附着的 WASM 宿主按 rAF 出帧，Server 无 pacer 时退回基类等待）；过渡值由 Core 插值，逐帧重绘由宿主 `InvokeAsync(StateHasChanged)` 或 demo `Scripts/flow.ts` 承担。

---

## 四、`WorkflowSystem/AttachedBehaviors/`：没有附着属性系统，组件即行为

Blazor 没有附着属性系统；七个角色是 Razor 组件，靠 `[Parameter]` + `RenderFragment` 槽装配：

- 画布宿主 `WorkflowSurfaceBehavior`（`.razor`）用三个 `CascadingValue` 把自身、`SurfaceViewportFeed` 与 `WorkflowJsModuleHandle` 发给子树，用 `RenderFragment` 形参接收 `GridDecorator` / `Minimap` / `ChildContent`（`SurfaceCanvas`）/ `LinkMenu`（`ILinkComponent`）。
- `@namespace VeloxDev.WorkflowSystem.AttachedBehaviors` 写在每个 `.razor` 第一行 —— 七家共用的同一份命名空间（Core 里不存在它），宿主必须 `@using VeloxDev.WorkflowSystem.AttachedBehaviors`。换命名空间 = 宿主找不到组件且不报错。

组件形状：

- **有 JS 句柄的组件**：`WorkflowSurfaceBehavior` 在 `OnAfterRenderAsync(firstRender)`（`IsEnabled`）导入模块并调 `initSurface`（+ `initWheelZoom` / `initWheelScroll`）；`WorkflowNodeDragBehavior`、`WorkflowSlotLayoutBehavior`、`WorkflowSlotConnectionBehavior` 在 `firstRender && IsEnabled` 时调 `ResolveModuleAsync()` 再 `init*`；`WorkflowMinimapOverlay` 的门槛是 `firstRender && !string.IsNullOrWhiteSpace(ScrollViewerId)`（没有 `IsEnabled`）。
- `WorkflowGridDecorator` 与 `ViewPool` 不接 JS。
- **`IsEnabled` / `ZoomEnabled` 在表面支持运行时变更**（`InitializeSurfaceAsync` / `TeardownSurfaceAsync` / `SyncWheelZoomAsync`）；其余组件仍在首帧读一次（见 §2.2）。
- **`firstRender` 是闸门**：组件若在第一帧被条件渲染挡住，之后再出现也不会初始化。模板在 `@if (Tree is not null)` 里包住整个 surface，就是这个形状的实例。
- **`WorkflowMinimapOverlay.ScrollViewerId` 没有默认值**（可空 string）；不传它时只有画面不初始化 JS；表面与小地图的 id 要一致，`BoundSurface` 才把导航接到表面帧路。`CanvasId` 是空转参数（见 §2.3(a)）。

**重渲染与几何**：`WorkflowSurfaceBehavior` 订阅树/节点集合/可见集；结构变化才重建内容子树，纯位置变化不重建（`OnNodePropertyChanged`）；节点的位置与尺寸由 `WorkflowNodeDragBehavior` 经 JS `setNodePosition` / `setNodeSize` 写 DOM，缩放中让位给 `applySurfaceFrame`。节点/连线视图重渲染由模板负责（`memory/modules/Templates/adapters/razor.md` §二·2）。

**输入与焦点**：`OnSurfaceKeyDown/Up` 与 `OnSurfaceContextMenu` 走 Blazor 事件；指针移动/松开/悬停进入离开与捕获由 JS `initSurface` 以 `PointerInputPacket` 经 `[JSInvokable] OnPointerInput` 送入 `WorkflowSurfaceBehavior`；右键菜单用 `resolvePointerHit` 取得局部坐标与节点/插槽/图层命中。`initSurface` 在 canvas 内的宿主手势（组选、框选、空白平移）按下时给 `.veloxdev-wf-scroll` 设 DOM pointer capture（排除节点/插槽/输入控件与原生滚动条），`pointercancel`/`lostpointercapture`/blur 结束并补 `Exited`；`e.buttons !== 0` 期间不合成 `Entered`/`Exited` 悬停包，避免跨过节点时取消 Core 捕获中的手势。悬停连线时 `FocusAsync(preventScroll:true)` 仅在 `input.HoveredLink` 变化时发起（`HoverFocusRequestCount` 为无头测试钩子）。`onPointerMove` 的包按 8ms 前沿 + rAF 尾合并发送，避免高频移动把 SignalR 队列打满；`pointerup`/`pointerleave` 先冲刷待发包。公开的 `RoutePointerAsync(kind, clientX, clientY, ...)` 保留给模板连线 hover 与 demo 手势；它仍经 JS `toCanvasLocal` 换局部坐标。

**`WorkflowRuntimeIds`** 给节点/插槽分配稳定 id（`ConditionalWeakTable` + 反向弱索引），同一对象跨重渲染同一 `data-*-id`；小地图节点层也用它作 `@key`。**`WorkflowPresentation.cs`** 是模板共用的展示助手（调色板、`ToCss`、插槽切分）。

**`ViewPool` 是渲染器原生的视图池，不走 Core 的视图系统。** `ViewPool.razor(.cs)` 订阅 `INotifyCollectionChanged` → 按 `ItemsSource` 引用变化快照（合并到 renderer 下一回合）→ 用 `ItemTemplate` / `KeySelector` 渲染；diff、节点复用与生命周期归 Blazor 渲染器，不接 `ViewSourcePipelineCore` / `ViewPoolCore`（`Src/Core/VeloxDev.Core/WorkflowSystem/ViewHosting/`）。

---

## 五、`GlobalUsings.cs`、`VeloxDev.Razor.csproj`

`GlobalUsings.cs` 三行，七个适配器逐字相同（`global using VeloxDev.TransitionSystem` / `…Abstractions` / `VeloxDev.Threading`）。`VeloxDev.TransitionSystem.Abstractions` 是在 `TransitionSystem/` 的文件里声明的命名空间，不存在 `Abstractions/` 目录。它不含 `VeloxDev.WorkflowSystem`，于是 `AttachedBehaviors/` 的文件各自写 `using VeloxDev.WorkflowSystem;`。`global using` 是编译期的，不随包传给消费者。

参数默认值以代码为准：`WorkflowMinimapOverlay.ViewportFill` 默认 `rgba(255,255,255,0.15)`，而模板写死 `transparent`（见 `Templates/adapters/razor.md` P4）。

`VeloxDev.Razor.csproj` 里影响代码的取值：

| 事实 | 元素 | 后果 |
|---|---|---|
| `Microsoft.NET.Sdk.Razor` | `Sdk` | 让 `.razor` 成为编译输入、`wwwroot/` 成为静态资源 |
| `<TargetFrameworks>net6.0;net10.0</TargetFrameworks>` | `TargetFrameworks` | 无 `netstandard2.0` ⇒ `Transition.cs` 的 `#if !NETSTANDARD2_0` 恒真 |
| `<FrameworkReference Include="Microsoft.AspNetCore.App" />` | `FrameworkReference` | 提供 `ComponentBase` / `IJSRuntime` / `DotNetObjectReference`；不是 `PackageReference` |
| Core 双轨（Debug `ProjectReference` / 非 Debug `PackageReference`） | `ProjectReference` / `PackageReference` | 与生成器那套同形；改一条要同时看另一条 |
| `Microsoft.TypeScript.MSBuild` 7 + `CompileTypeScriptWithTSConfig` | `PackageReference` / `Exec tsc` | `Scripts/**/*.ts` → `wwwroot/veloxdev.workflow.js`（忽略不提交）；`TypeScriptCompileBlocked` 关掉 SDK 自带目标 |
| net10.0 打开 `EnableTrimAnalyzer` / `EnableAotAnalyzer` | 同名属性 | 只做分析告警，不产出裁剪元数据 |

`obj/` 里可能有 csproj 未声明的 TFM 目录（来自树外的 `-p:TargetFramework=…` 覆盖）—— 不要按 `obj/` 推本项目的 TFM。

---

## 六、陷阱（带依据）

1. **默认 id 在同一页上不能重复。** §2.2 那组字典以滚动器 id 为键，默认值是常量（`WorkflowSurfaceBehavior.ScrollViewerId` 的 `"veloxdev-wf-scroll"`）。两个 surface 都不传 id 时，第二个 `initSurface` 覆盖第一个的 `surfaceStates` 项 ⇒ 前者滚动不上报、帧写到后者；两个小地图一起指向后一个滚动器。不报错。
2. **首次 `OnSurfaceMetricsMeasured` 在首帧之后量。** JS `initSurface` 先用 `deferFacts` 阻止 `applySurfaceFrameToState` 早报，再以首帧后的 `offsetWidth/clientWidth` 发 DOM 事实；在归零的 host 尺寸上量会漏掉滚动条，minimap `right` 少让 15 px。
3. **`fromMinimap` 包不进表面路由，小地图 DOM 事件也不冒到表面。** 小地图监听在 `.veloxdev-wf-minimap-inner` 上 `stopPropagation`；表面指针监听挂在 `.veloxdev-wf-scroll` 上；`WorkflowSurfaceBehavior.OnPointerInput` 另有 `packet.FromMinimap` 早退。
4. **有若干 ES 导出在 C# 侧零调用点**：`getCanvasTranslate` / `scrollToRatio` / `scrollByDelta` / `scrollSurfaceBy` 在 C# 侧没有调用点（`scrollByDelta` / `scrollSurfaceBy` 转发 `panSurfaceBy`）；它们是 `window.veloxdevWorkflow` 的公开面，留给宿主 JS 互操作。`measureMinimapArea` 只在 JS 独立小地图回退里用；`getViewportSize` 由 `InitializeSurfaceAsync` 调用，`scrollToPosition` 由独立小地图 fallback 调。
5. **`ScrollViewerId` / `CanvasId` 之外，宿主还要给 `Minimap` 传一次同样的 id。** surface 的 id 只管自己，小地图要再传一次并与 surface 一致；两者是各自独立的参数，不是级联。
6. **`WorkflowGeometryScope` 是 `AsyncLocal`，不是线程静态。** `WorkflowSystem/AttachedBehaviors/WorkflowGeometryScope.cs` 用 `AsyncLocal<int>` 计深度（在本适配器里，不在 Core），`IsZooming` 期间各几何写手自己让开（`WorkflowNodeDragBehavior.razor.cs`、`WorkflowSurfaceBehavior.OnNodePropertyChanged`）。一次缩放手势里所有 await 之后仍在同一 `ExecutionContext` 的代码都能读到它；放到 `Task.Run` 或另一个 circuit 的线程上就读不到。
7. **组件收尾按各自形状**：`WorkflowGridDecorator` 在 `Dispose` 里退订 `SurfaceViewportFeed`；`WorkflowMinimapOverlay` 用 `_disposed` 配 16 ms 去抖（`RebuildAfterThrottleAsync` 的 `Task.Delay(16)`），`DisposeAsync` 调 `_pipeline.Dispose()`、退订 feed、释放句柄与自有模块；`WorkflowSurfaceBehavior.DisposeAsync` 用 `DisposeHandleAsync` 释放三个 JS 句柄并释放 `_sharedModule`（模块由表面持有）；子孙只在 fallback 自有模块时释放。`WorkflowGeometryScope.ScopeHandle` 另有自己的 `_disposed`。新增组件照对应形状收尾。
8. **跨端数字解析用不变文化。** `WorkflowSlotLayoutBehavior.OnSlotLayoutBatch` 与 `ApplyDragSlotMeasurement` 用 `double.TryParse` + `NumberStyles.Float` + `InvariantCulture`；写 CSS/SVG 的长度一律 `"0.###"` / `"0.#"` + `InvariantCulture`。JS `toFixed` / `String` 恒用 `.`；JS 推回 C# 的浮点由 System.Text.Json 处理。
9. **「Blazor Trimmed」这个 demo 没有被裁剪。** `Examples/Workflow/Blazor Trimmed/Demo/Demo.csproj` 里没有 `PublishTrimmed`；本项目也从不产出裁剪元数据。不要拿它当「Blazor 侧过了裁剪验证」的证据。
10. **ES 模块导出与 `window` 全局是两套面。** C# 用模块导入（§2.2），只有底部的 `export const` 与 `init*` 返回值进得来；`window.downloadFile` / `openFileDialog` 是给宿主的普通脚本面。
11. **构建产物 JS 不进 git，且压缩指纹可能滞后。** 增量重建 `VeloxDev.Razor` 后，若直接运行带过期静态资源清单的 demo 产物，`Accept-Encoding: gzip` 会拿到 0 字节（清单里的 `.gz` 指纹与 `obj/Debug/net10.0/compressed` 新文件名不一致）；重编 demo 或清掉输出目录可恢复。
12. **公开 `RoutePointerAsync` 与 `PointerInputPacket` 两条输入口。** 表面指针移动/松开/悬停走 `OnPointerInput`（局部坐标，无 `toCanvasLocal` 往返）；模板连线的 `mouseenter/mouseleave` 与 demo 工具箱走 `RoutePointerAsync`（视口坐标，一次 JS 换算）。两条都经 `RazorInputMapper`。
13. **缩放预测必须同时改模型槽位锚点。** `PredictSlotAnchors` 在 `layout.Scale` 之后、组帧之前把 `slot.Anchor` 折到新尺度并 `RecordSlotAnchorScale`；只给帧算预测会让迟到 Blazor 连线模板按旧锚点重写 `d`。`WorkflowSurfaceFrameBuilder.BuildLink` 的 `slotScaleSelector`/`currentScale` 只是未预测槽位的兜底。

---

## 七、入口：我要改 X 先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 表面帧、滚动、平移、缩放提交、视口恢复 | `WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.razor.cs`（`BuildFrame`、`OnWheelZoomRequest` / `ZoomCoreAsync`、`ApplyMinimapScroll`）与 Core `SurfaceScrollerCore` / `WorkflowSurfaceFrameBuilder` / `WorkflowSurfaceMath` |
| 浏览器帧应用、DOM 测量、指针捕获 | `Scripts/veloxdev.workflow.ts` 的 `applySurfaceFrameToState`、`initSurface`、`init*`；`wwwroot/veloxdev.workflow.css` |
| 输入包、右键命中、焦点聚合 | `WorkflowSystem/Input/PointerInputPacket.cs`、`PointerHitResult.cs`、`RazorInputMapper.cs`、`WorkflowSurfaceBehavior.razor.cs` 的 `OnPointerInput` / `RouteContextMenuAsync` / `FocusHoveredLinkAsync` |
| 节点拖拽的落点、包装盒尺寸、z-index | `WorkflowNodeDragBehavior.razor(.cs)` + JS 的 `initNodeDrag` / `setNodePosition` / `setNodeSize` |
| 插槽连接的两阶段命令 | `WorkflowSlotConnectionBehavior.razor(.cs)` |
| 槽位锚点回传与写回 | `WorkflowSlotLayoutBehavior.razor.cs`（`OnSlotLayoutBatch` / `OnSlotMeasurementBatch`）+ Core `SlotLayoutPipelineCore` + JS `initSlotLayout` |
| 标尺/网格装饰器 | `WorkflowGridDecorator.razor(.cs)`（模板侧形状见 `Templates/adapters/razor.md`）；JS `applyRulerPosition` |
| 小地图外观、指针导航、视口块 | `WorkflowMinimapOverlay.razor(.cs)` + `MinimapNodeLayer.razor` + JS `initMinimap` |
| 表面指标/可用区 | `WorkflowSurfaceBehavior.BuildSurfaceMetrics` / `OnSurfaceMetricsMeasured` / `UpdateViewportMetrics`；Core `SurfaceMetrics` / `SurfaceMetricsPush` / `SurfaceViewportFeed` |
| 视图池（渲染器原生，不接 Core 视图系统） | `ViewPool.razor(.cs)` |
| 输入翻译 / 手势裁决 | `WorkflowSystem/Input/RazorInputMapper.cs`、`WorkflowSurfaceBehavior.razor.cs`、JS「GESTURE VERDICT」段 |
| 模型事件 → 宿主 sink | `WorkflowEvents.cs`（转调 Core `WorkflowEventRelay`） |
| 画布变换给模板用 | `WorkflowCanvasTransformBehavior.cs` |
| 组件 ↔ DOM 的挂钩名 | `architecture.md` §2.3 的四张表 |
| 线程、优先级、pacer、采样器 | `TransitionSystem/` —— 差异与坑见 `TransitionSystem/adapters/razor.md` |
| 主题字符串 → 值 | `DynamicTheme/ThemeValueConverters.cs` |
| 包结构、TFM、双轨引用、TS 构建 | `VeloxDev.Razor.csproj` |
| **宿主怎么把这些接起来（最小可读样本）** | `Examples/Workflow/Blazor Trimmed/Demo/Components/Workflow/TreeView.razor`；完整版在 `Examples/Workflow/Blazor/Demo/Demo/Components/Pages/Workflow.razor` |

---

## 八、这份文件没写的东西

- 七个角色各自要暴露什么成员、职责表 —— `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 与 `skills/veloxdev-create-workflow/references/practices/view-layer.md`。
- 本家的平台硬限制与逐条坑（服务端没有元素、几何往返、区域设置全量清单、`TryFind` 是线性扫描等）—— `memory/modules/WorkflowSystem/adapters/razor.md`。
- Core 的视图池为什么不接这家（Factory / Container / Scheduler 三条契约不成立）—— `WorkflowSystem/view-hosting.md` §七。
- TransitionSystem 侧为什么只有一个采样器、`Property` 手写表的两个缺口、circuit 级同步上下文、编组没有失败信号 —— `memory/modules/TransitionSystem/adapters/razor.md`。
- 模板侧的形状、多个 `ToCss` 副本、双重 `GridDecorator` 命名、树模型自订阅 —— `memory/modules/Templates/adapters/razor.md`。

## Demo 工作台外壳（示例侧）

`Examples/Workflow/Blazor/Demo/` 的 UI 是 Razor + 一份全局 `wwwroot/app.css`，没有 XAML/适配器契约可复用，改外壳只动这两个地方：

- `Components/Layout/MainLayout.razor` 只有 `wf-body`；32px 标题条在 `Components/Pages/Workflow.razor`（`wf-topbar` + 品牌 + 文件/编辑/视图/帮助 + 居中「搜索命令」）（菜单与命令中心调页面自己的 `SaveWorkflow` / `LoadWorkflow` / `ResetDemo` / `Undo` / `Redo`）。品牌图是 `wwwroot/veloxdev-logo.png`。菜单用原生 `<details>`，`copy.js` 的 `closeWorkbenchMenus` 负责点外部关闭。
- `Components/Pages/Workflow.razor` 是四区工作台：48px `wf-activity-bar` + 272px `wf-sidebar-panel` + 主区（`流程图`/`输出` 两个标签）+ 348px `wf-inspector` + 24px `wf-statusbar`。侧栏页是资源管理器 / 运行 / MCP；检查器页是属性 / AI 助手。画布/标尺/小地图的颜色以组件参数形式写在这一页，改色板时要连同这里的参数一起改。
- **全局快捷键走 DOM，不走 Blazor interop**：页面渲染四个 `display:none` 的 `wf-shortcut-*` 按钮，`copy.js` 的 keydown 监听器点击它们（Ctrl+S/O/Z/Y）；Ctrl+Shift+P 直接打开 `.wf-command` 的 `<details>`。输入框/可编辑元素里不抢 Z/Y。
- **运行管理器**的行从 `TreeViewModel.Runs.Tasks` 的 `SourceText/RootLabel/StateText/StartedText/ElapsedText/ProgressText` 与 `Can*` 属性渲染，选中行写 `Runs.Selected`；「清除已完成」调 `ClearFinishedRuns()` → `Runs.ClearFinished()`。输出页绑定 `ExecutionLog`，`copy.js` 的 `scrollElementToEnd(id)` 负责自动滚到底。
- **Agent 对话在右侧检查器**（侧栏没有）；Blazor 没有 markdown 渲染器，对话用纯文本 `AgentLog`（窗口为最后 400 条）。子代理树用 `Components/Workflow/SubAgentNodeView.razor` 递归渲染。
- **窄屏**：1100px 以下侧栏/检查器变成覆盖层（活动栏打开），640px 以下进一步收窄；覆盖层 z-index 500、backdrop 400。`scrollWidth == innerWidth` 在 1440×900 与 390×844 下都验过。
- 节点卡的色板在 `app.css` 的 `:root` 自定义属性里；Python/Controller/Timer/Enum 的 `Accent` 在 `Workflow.razor` 里取 `--wf-accent-*`。
- Demo 的全局脚本在 `Scripts/*.ts`（`flow.ts` / `copy.ts` / `toolbox.ts`），经 `tsconfig.json` 编译为忽略的 `wwwroot/*.js`；`flow.ts` 是连线流光的共享 rAF（30fps、`IntersectionObserver` 停屏外链接、`veloxdev-link-geometry` 同步重算尾部）。
