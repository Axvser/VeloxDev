# VeloxDev.Razor — 扩展

> 读法：七角色契约与注册位置在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3；
> 三条轴上「这家和别家不一样」的地方在 `memory/modules/{WorkflowSystem,TransitionSystem,Templates}/adapters/razor.md`。
> 目录与轴的对照、`wwwroot/` 的角色划分、C#↔JS 契约的四张表、csproj 的取值见 `architecture.md`。

---

## 一、扩展点地图

| 我想加 | 官方挂点（具体成员） | 位置 |
|---|---|---|
| 让一个类型可动画 | 实现 `ISampler`，再 `RegisterInterpolator(typeof(T), new XSampler())`，**并补手写 `Property` 重载** | `TransitionSystem/Interpolator.cs` 的静态构造；`TransitionSystem/Samplers/`；`TransitionSystem/Transition.cs` 的重载表（`#if !NETSTANDARD2_0` 块） |
| 换线程句柄 / 优先级 / 解释器 | 改 `TransitionSchedulerCore<UIThreadInspector, TransitionInterpreter, NonPriority>` 的型参 | `TransitionSystem/TransitionScheduler.cs` |
| 让 DynamicTheme 在这家真动画 | 覆写 `InterpolatorCore.CreateScheduler` | `TransitionSystem/Interpolator.cs` 的 `CreateScheduler` |
| 主题字符串 → 值 | 实现 `IThemeValueConverter` | `DynamicTheme/ThemeValueConverters.cs`（一组 public 类） |
| 一条过渡时长预设 | `TransitionEffects` 的三个静态属性（可 `set`，进程级） | `TransitionSystem/TransitionEffects.cs`（Empty 0s / Theme 0.46s / Hover 0.32s） |
| 一个新的画布操作面 / 换七角色之一 | 在 `WorkflowSystem/AttachedBehaviors/` 加一个组件：`.razor`（首行 `@namespace VeloxDev.WorkflowSystem.AttachedBehaviors`）+ `.razor.cs`（`ComponentBase, IAsyncDisposable`），在 `OnAfterRenderAsync(firstRender)` 里过闸门 → `ResolveModuleAsync()` → `init*` | `WorkflowSystem/AttachedBehaviors/` |
| 在已有画布上插一个覆盖层（装饰器 / 小地图 / HUD / 连线菜单） | 实现 `IWorkflowGridDecorator` / `IWorkflowMinimapOverlay` 的组件，作为 surface 的 `GridDecorator` / `Minimap`（或 `LinkMenu`）片段参数传入 | `WorkflowSurfaceBehavior.razor.cs` 的 `GridDecorator`、`Minimap`、`ChildContent`、`LinkMenu` 这些 `[Parameter]` |
| 模板共用的展示助手（调色板 / CSS 颜色 / 插槽切分） | 加进 `WorkflowPresentation`（不是模板 code-behind） | `WorkflowSystem/AttachedBehaviors/WorkflowPresentation.cs` |
| 模型事件接到宿主 sink | 调 `WorkflowEvents.Attach(node/slot/tree, sink)` 并保管返回的 `IDisposable` | `WorkflowSystem/AttachedBehaviors/WorkflowEvents.cs`（Core `WorkflowEventRelay`） |
| 画布平移偏移给模板 | 用 `WorkflowCanvasTransformBehavior.GetOffset/ToCss/GetTransformStyle` | `WorkflowSystem/AttachedBehaviors/WorkflowCanvasTransformBehavior.cs` |
| 平台输入 → Core 输入 | 在 `RazorInputMapper` 加租借/路由方法 | `WorkflowSystem/Input/RazorInputMapper.cs` |
| JS 侧加一个能被 C# 调的入口 | 在 TS 里加函数 + 底部 `export const` 加一行，并在 `globals.d.ts` 声明；构建期 `tsc` 生成 `wwwroot/veloxdev.workflow.js` | `Scripts/veloxdev.workflow.ts`（`window.veloxdevWorkflow` IIFE；`export const` 区）、`Scripts/globals.d.ts` |
| 加一份静态资源（新的 css/js/字体） | 放进 `wwwroot/`，宿主用 `_content/VeloxDev.Razor/<文件>` 取 | `VeloxDev.Razor.csproj` 的 Razor SDK |
| 换视图池的实现 | 同名组件（这家没有 `ViewManager` —— `ViewPool` 是 `ComponentBase, IDisposable` 的薄包装，池化交给 Blazor 渲染器） | `WorkflowSystem/AttachedBehaviors/ViewPool.razor(.cs)` |

**这里没有的扩展点（别去找）：**

- **没有附着属性、没有 `IsEnabled` 回调、没有程序集级入口，也没有 `Initialize()`。** 只有 `Interpolator` 的静态构造；「启停一个行为」在这家不是回调，而是组件的挂载与卸载（见 §二·3）。
- **没有 `ViewManager` / 模板缓存**：与 WPF/WinUI/Avalonia/MAUI/Jalium 五家的结构差异。
- **没有「注册一个 ViewModel 类型」的地方**：适配器不 `new` Tree/Node，只消费宿主给的模型（`memory/modules/WorkflowSystem/extension.md` 二·20）。

---

## 二、官方做法 vs 看着能编译、但错的捷径

下面每一条捷径都能编译通过，其中几条跑起来还像是好的。

| # | 错的捷径 | 为什么错 | 官方做法 | 依据 |
|---|---|---|---|---|
| 1 | 把工作流那份 JS/CSS 复制到宿主的 `wwwroot/` 里改 | 组件 import 的是包内路径 `./_content/VeloxDev.Razor/veloxdev.workflow.js`（表面导入一次、子孙经共享句柄借用，回退也走同一路径）；宿主那份不会被加载 | 改适配器的 `Scripts/veloxdev.workflow.ts`（构建输出到 `wwwroot/`）与 `wwwroot/veloxdev.workflow.css`，宿主只管 `<link>` 与包引用 | `WorkflowSurfaceBehavior.OnAfterRenderAsync`、`WorkflowJsModuleHandle`、各组件的 `ResolveModuleAsync`；`VeloxDev.Razor.csproj` 的 TS 构建目标 |
| 2 | 在 `AttachedBehaviors/` 的组件里直接驱动 `Transition<T>` / `ThemeManager` | 三条轴在程序集内互不引用是既成事实；跨一条就再也拆不开 | 想跨轴在宿主侧接线 | `architecture.md` §一 |
| 3 | 把 `IsEnabled` / `ZoomEnabled` 的变更当成自动重初始化 | 表面在 `OnParametersSet` 记录变化并在 `OnAfterRenderAsync` 里 `InitializeSurfaceAsync` / `TeardownSurfaceAsync` / `SyncWheelZoomAsync`；其余行为组件仍在首帧读一次，运行时换开关 = 重新挂载 | 表面可直接切这两个参数；节点/插槽/布局行为的启停靠挂载/卸载 | `WorkflowSurfaceBehavior.OnParametersSet` / `InitializeSurfaceAsync`；`WorkflowSlotLayoutBehavior`、`WorkflowMinimapOverlay` 的 `OnAfterRenderAsync` |
| 4 | 缩放时让节点/插槽/连线各自按模型自己算几何 | 缩放手势期间与后端帧的原子提交冲突；一帧 `applySurfaceFrame` 是唯一几何权威，散写的几何会落后或覆盖 | 在这家让开：几何写手检查 `WorkflowGeometryScope.IsZooming` 后 `return` | `WorkflowNodeDragBehavior.OnNodePropertyChanged`、`WorkflowSurfaceBehavior.OnNodePropertyChanged`、`WorkflowGeometryScope.cs` |
| 5 | 在 JS 里重算平移/缩放/夹取/小地图映射或滚动范围（节点/组选拖拽的临时预览见 #18/#19） | 表面帧、滚动器、恢复、缩放枢轴、连线控制点与最终 `d`、槽位/连接目标、小地图映射都由 Core/C# 决定；JS 写下的第二份几何会与帧抢 DOM | 几何决策放 C#/Core，JS 只读 DOM 事实、写属性、做 pointer capture 与同步 `preventDefault`；需要新几何就扩帧/契约 | `WorkflowSurfaceBehavior.BuildFrame`、`WorkflowSurfaceFrameBuilder`、`SurfaceScrollerCore`、`MinimapPipelineCore`；`Scripts/veloxdev.workflow.ts` 的 `applySurfaceFrameToState` / `initMinimap` |
| 6 | 省掉节点/插槽上的 `data-veloxdev-*` 属性 | JS 靠它们找命中目标、量插槽、定位 wrapper、把帧落到节点；找不到就静默跳过 | 每个 node wrapper 写 `data-veloxdev-node-id` + `data-veloxdev-layer`，每个 slot 写 `data-veloxdev-slot-id` + `data-veloxdev-layer`（id 来自 `WorkflowRuntimeIds.Get`） | `WorkflowNodeDragBehavior.razor`、`WorkflowSlotConnectionBehavior.razor`；JS `hitTargetOf` / `applyNodeGeometryEntry` / `buildSlotMeasurementBatch` |
| 7 | 两个 surface 都用默认的 `ScrollViewerId` / `CanvasId` | 模块级字典以滚动器 id 为键，同页第二个 surface 会覆盖第一个的 `surfaceStates` / `minimapRects` 项 ⇒ 前者不回传/不接帧、小地图指向后者。不报错 | 同页多画布必须显式传不同的 `ScrollViewerId` | JS 的 `surfaceStates`、`slotLayoutEntries`、`minimapRects`；默认值在 `WorkflowSurfaceBehavior.ScrollViewerId` |
| 8 | 让 surface 自己去「轮询模型」来刷新节点 | 服务端没有元素，模型变化不会自己过桥；`SurfaceViewportFeed` 只广播视口与 `SurfaceMetrics`（装饰器/小地图/InfoOverlay 的廉价通道），节点位置/尺寸走帧与 `setNodePosition`/`setNodeSize`，节点/连线的视图重渲染归模板 | 模型 → `PropertyChanged` → `StateHasChanged`，由模板组件负责（`memory/modules/Templates/adapters/razor.md` §二·2） | `WorkflowSurfaceBehavior` 的订阅与 `OnNodePropertyChanged`、`WorkflowNodeDragBehavior`、`SurfaceViewportFeed` |
| 9 | 给 `WorkflowMinimapOverlay` 不传 `ScrollViewerId`，指望它自己找 | 参数没有默认值（可空），`initMinimap` 被 `!string.IsNullOrWhiteSpace(ScrollViewerId)` 挡住 ⇒ 小地图只画、指针导航不初始化；id 与 surface 不一致时 `BoundSurface` 为空，导航退回独立 `scrollToPosition` | surface 与 minimap 各传一次同样的 id | `WorkflowMinimapOverlay.ScrollViewerId` / `BoundSurface`、`OnAfterRenderAsync`；宿主 |
| 10 | 把 `CanvasId` 当有用的参数去配 | 它被渲染成元素 id（`.razor` 的 `id="@CanvasId"`），但 JS 全部用 class 找画布，`initSurface` 的形参里也没有它 | 忽略它（改它没有任何后果） | `WorkflowSurfaceBehavior.CanvasId`；JS 的 `initSurface` |
| 11 | 在 `TransitionSystem/Samplers/` 加个 `ISampler` 类就以为生效了 | 注册表是开关，不登记 = 永不运行；而这家还多一道：手写 `Property` 表没有对应重载时，用户在 `.Property(...)` 里根本写不出来 | 建文件 → 静态构造登记 → 补 `Transition.cs` 的重载 → 补测试条目 | `Interpolator` 的静态构造 |
| 12 | 采样器类名与别家重名 | 七家共用同一个命名空间 `VeloxDev.Adapters.NativeSamplers`；同时引用两家的工程会类型歧义 | 类名跨适配器不重名（这家只提供 `StringSampler`） | `Samplers/StringSampler.cs` |
| 13 | 加新的 CSS 时按「纯外观」对待 | 本家有几处 CSS 是测量契约（宿主尺寸、内容层定位、插槽盒贴字形），改动会改几何行为 | 改前先读 `architecture.md` §2.5 那张表 | `veloxdev.workflow.css` |
| 14 | 给跨端数字用文化敏感的 `ToString()`/`Parse()` | 服务器区域设置会让小数点变成逗号，写进 CSS/SVG/JS 就崩 | 一律 `"0.###"` / `"0.#"` + `InvariantCulture`；解析同样 | `WorkflowGridDecorator.Css` / `FormatGridValue`、`WorkflowSlotLayoutBehavior.OnSlotLayoutBatch` / `ApplyDragSlotMeasurement`、`WorkflowMinimapOverlay` 的 `Css` / `RectWidthCss` / `RectHeightCss` / `NodeRadiusCss` / `ViewportStrokeWidthCss` |
| 15 | 缩放只在表面帧里按比例预测连线，不更新模型 `slot.Anchor` | 迟到的 Blazor 连线模板重渲染会按旧尺度锚点重算 `d`，在下一帧前把连线拉回错位；后续缩放还会基于旧锚点重复换算 | `OnWheelZoom` 里先 `PredictSlotAnchors` 按各槽位实测缩放折叠模型锚点并 `RecordSlotAnchorScale`，再 `BuildLinks`；`BuildLink` 的 `slotScaleSelector`/`currentScale` 兜底未预测槽位 | `WorkflowSurfaceBehavior.PredictSlotAnchors` / `RecordSlotAnchorScale`、`WorkflowSurfaceFrameBuilder.BuildLink` |
| 16 | 拖动期间照常生成 `Entered`/`Exited` 悬停包，或不给画布手势设 DOM pointer capture | Core 捕获把显式 `Exited` 以空目标送到树，demo 组选/框选随即取消；指针离开滚动口后收不到 `pointerup` | `initSurface` 在 canvas 内非节点/插槽/控件的按下上设 `scrollerEl.setPointerCapture`，`e.buttons !== 0` 时不发悬停切换；`lostpointercapture`/`pointercancel`/blur 收尾 | `Scripts/veloxdev.workflow.ts` 的 `onUserPointerDown`、`onPointerMove`、`onLostPointerCapture` |
| 17 | 缩放守卫只在帧应用后才安装，且首帧不带几何时守卫为空 | 缩放引起的 Blazor 重渲染可能先于帧到达：节点先按新尺度缩放、内容平移/滚动还是旧值，整个画布内容跳一次再到帧位置 | `initWheelZoom` 发 `OnWheelZoom` 前调 `armZoomGuard`，由 `captureDomGeometry` 从当前 DOM 的 wrapper/card 与连线路径捕获旧几何预装守卫，帧到达后 `ensureGuard` 换成帧几何 | `Scripts/veloxdev.workflow.ts` 的 `armZoomGuard` / `captureDomGeometry`；`WorkflowSurfaceBehavior` 的 `GUARD_TAIL_MS` |
| 18 | 节点拖拽或外部移动（组选拖动等）只让节点 wrapper 本地跟随，连线等后端帧回来再更新；或首帧不携带连线控制点 | 节点每帧先走、连线端点落后一帧到整个 RTT；首帧没有控制点时第一次拖动无从预览；组选每节点一次 `setNodePosition` 与槽位重测帧之间还有额外往返 | 初始帧 `BuildContentGeometry` 带全量节点与连线控制点；拖拽中 JS 按最近帧控制点对相连连线做临时端点/控制点预览，`setNodePosition` 按 rAF 合并用插槽 DOM 中心预览；`linkPreviews` 压过守卫，帧节点负载或端点匹配预览时替换/清除，帧几何仍是权威 | `WorkflowSurfaceBehavior.InitializeSurfaceAsync` / `BuildContentGeometry`；`Scripts/veloxdev.workflow.ts` 的 `previewLinkGeometry` / `applyOptimisticLinks` / `scheduleExternalLinkPreviews` / `updateExternalLinkPreviews` / `guardedLinkGeometry` |
| 19 | 分组拖动只等服务端 `setNodePosition` 回写节点，或每个 pointermove 都发一个指针包 | 高频快速拖动时服务端队列、60Hz 节流与 RTT 叠加让整组节点、选择框与连线一起落后指针；按帧到达的包被严格 16.7ms 阈值隔帧吞掉时掉到 30Hz 一顿一顿 | 宿主在拖动手柄与选中节点/选择框上打 `data-veloxdev-group-drag` / `data-veloxdev-group-selected` / `data-veloxdev-selection-frame`；`initSurface` 按下即在指针任务内同步平移选中 wrapper、选择框/阻断层并同步刷新相连连线预览，`setNodePosition` 只记权威位置、释放后回齐；指针 Moved 包 8ms 前沿 + rAF 尾合并；`NodeSelectionViewModel` 阈值留帧抖动余量 | `Scripts/veloxdev.workflow.ts` 的 `beginGroupDrag` / `updateGroupDragVisual` / `finishGroupDragPointer` / `endGroupDrag` 与 `onPointerMove` 合并；`WorkflowNodeDragBehavior.IsGroupSelected`、`Examples/Workflow/Blazor/Demo/Demo/Components/Pages/Workflow.razor` 的数据属性、`NodeSelectionViewModel.DragApplyThresholdMs` |

---

## 三、步骤清单

### A. 加一个可动画的类型（加一个采样器）—— 最常见的路径

1. **建文件** `TransitionSystem/Samplers/XxxSampler.cs`，命名空间 `VeloxDev.Adapters.NativeSamplers`，实现 `ISampler`。
   端点约定：`t == 0` / `t == 1` 原样交出调用方给的起点/终点**实例**（本家范式 `StringSampler.cs`，字符串有损，端点不能归一化）。
2. **登记**：`TransitionSystem/Interpolator.cs` 的静态构造里加一行 `RegisterInterpolator(typeof(X), new XxxSampler());`。**不登记 = 永不运行**。
3. **补手写重载**（这家独有的一步）：若新类型要能被用户声明出来，在 `TransitionSystem/Transition.cs` 的 `Property` 重载表里加一个 —— 这张表是手写的，没有泛型兜底。只加采样器不加重载的后果是「写不出来」。已知缺口见 `memory/modules/TransitionSystem/adapters/razor.md` §二·3。
4. **补验证条目**：`Src/Test/Functional/AutoTest/Samplers/RazorEntries.cs` 里加一个带目标属性的私有 `Target` 类、一条 `EntryFactory.Create<XxxSampler, Target, T>(...)`、放进 `All`。判定是反射所有 `VeloxDev.*` 程序集里的 `ISampler` 再与 `SamplerRegistry.Entries` 求差（`Samplers/SamplerCoverageTests.cs` 的 `EveryShippedSampler_IsAccountedFor`），而 `VeloxDev.Razor` 必须在 `ExpectedAdapterAssemblies` 名单里且被实际加载（`EveryAdapterAssembly_IsLoadedSoItsSamplersAreCounted`）。
5. **同步** `memory/modules/TransitionSystem/adapters/razor.md` 的清单。

> 判断「我登记对了没」：`RegisterInterpolator` 什么也不告诉你，`TryGetInterpolator` 才告诉你。没有「列出全部登记项」的公开 API。

### B. 加一个视图行为 / 视图角色（这家独有的路径）

1. **建一对文件** `WorkflowSystem/AttachedBehaviors/Xxx.razor` + `Xxx.razor.cs`；`.razor` **第一行**必须是 `@namespace VeloxDev.WorkflowSystem.AttachedBehaviors`（七家共用的同一份命名空间；换它 = 宿主找不到、且不报错）。
2. **类声明**：`public partial class Xxx : ComponentBase, IAsyncDisposable`，`[Inject] private IJSRuntime JS { get; set; }`。
3. **参数**：`[Parameter]`，按七角色的契约成员一一对应（契约清单在 `WorkflowSystem/extension.md` §3.9）。对外参数给默认值 —— 反面案例：`WorkflowMinimapOverlay.ScrollViewerId` 没有默认值，忘了传的表现是「组件还在、只是永远不动」。
4. **初始化**：`OnAfterRenderAsync(bool firstRender)` 里过闸门 → `await ResolveModuleAsync()`（等表面级共享 `WorkflowJsModuleHandle.Ready`；表面未启用或导入失败时回退自己的导入）→ `InvokeAsync<IJSObjectReference>("init*", element, DotNetObjectReference.Create(this))` → 存句柄。行为组件用 `firstRender && IsEnabled`，`WorkflowMinimapOverlay` 用 `firstRender && !string.IsNullOrWhiteSpace(ScrollViewerId)`；表面另在参数变化后调 `InitializeSurfaceAsync` / `TeardownSurfaceAsync` / `SyncWheelZoomAsync`。`firstRender` 是闸门：组件若第一帧被 `@if` 挡住，之后再出现也不会初始化。
5. **每元素状态**：放组件实例字段。不要写 `static Dictionary<...>` 存状态 —— Blazor Server 一个进程多个 circuit，static 是跨用户共享的。跨组件共享用 `CascadingValue`（本家的范式是 `SurfaceViewportFeed`、表面自身与 `WorkflowJsModuleHandle`）。
6. **释放**：`DisposeAsync` 里逐项 `try/catch` + `await _handle.InvokeVoidAsync("dispose")` → `_handle.DisposeAsync()`；只有 fallback 拥有模块的组件才 `_module.DisposeAsync()`（共享模块由 `WorkflowSurfaceBehavior` 释放）。模型/`SurfaceViewportFeed` 的订阅与延时回调按既有形状收尾（见 `architecture.md` §六·7）；不要假设全模块都有统一的 `_disposed` 标记。
7. **JS 侧**：新的注册表/状态以滚动器 id 为键加入 `surfaceStates` 或 `minimapRects`，别用常量键；`init*` 要返回一个带 `dispose` 的句柄对象。
8. **联动**见 §四·2。

### C. 改 JS 契约（加一个跨端入口或参数）

1. 改 `Scripts/veloxdev.workflow.ts` 的 IIFE；**要给 C# 用的，在底部 `export const` 区补一行**，并在 `Scripts/globals.d.ts`（适配器与 full demo 各一份）声明。构建时 `VeloxDev.Razor.csproj` 的 `tsc` 把 `Scripts/**/*.ts` 写到忽略的 `wwwroot/veloxdev.workflow.js`；不要手改生成文件。
2. **参数形状**：跨端结构化载荷用 DTO（`PointerInputPacket` / `PointerHitResult` / `SlotMeasurementBatch` / `WorkflowSurfaceFrame` / `WorkflowWheelScrollResult`），字段与 System.Text.Json camelCase 对齐；槽位既有批量仍用 `string[][]`。数字写 CSS/SVG 用不变文化，JS 侧 `toFixed`/`String` 恒用 `.`。
3. **先定所有权**：几何/偏移/夹取/命中/映射归 Core/C#；JS 只做 DOM 测量、属性写入、pointer capture、`preventDefault` 与 rAF 合并。新决策先找 Core 契约，不往 JS 里放算术。
4. **若它参与缩放/拖拽/连接**：返回或应用 `WorkflowSurfaceFrame`（带 `frameId`/`epoch`），由 `applySurfaceFrameToState` 单一写入；`WorkflowGeometryScope` 罩住 C# 缩放事务；不要新增第二个 DOM 几何写手。
5. **同步文档**：`architecture.md` §2.3 的载荷表、§2.4 的权威表与 §七入口表。

### D. 加一个网格装饰器 / 小地图实现

在组件里实现 `IWorkflowGridDecorator`（`ScrollOffsetX/Y`、`ContentOffsetX/Y`、只读 `RulerBand`）或 `IWorkflowMinimapOverlay`（额外 `ViewportWidth/Height`、`WorkflowTree`、`IsMinimapVisible`），然后作为片段参数传进 surface（`WorkflowGridDecorator.razor.cs` 的 `ViewportFeed` 是廉价刷新通道）。
- 标尺避让由表面用自身 `RulerThickness` 调 `Tree.SetVirtualizeInset(left: …, top: …)`，`WorkflowGridDecorator.OnFeedChanged` 也经 `SurfaceMetricsPush.PushGrid` 以装饰器 `RulerBand` 设置同一项；改标尺厚度要同时对齐表面的 `RulerThickness`、装饰器的 `RulerThickness` 与模板/宿主参数。
- 小地图数学在 Core 的 `MinimapPipelineCore` / `WorkflowSurfaceMath`（`MinimapFit` / `MinimapLocal` / `MinimapViewportRect` / `MinimapToCanvasLocal` / `MinimapToScroll`）—— 别自己推；视口块与节点矩形由 C# 推 `x/y/w/h` 属性。
- 小地图视口/放置来自 `SurfaceViewportFeed.CurrentMetrics`（Core 构造的 `SurfaceMetrics`）；`WorkflowMinimapOverlay.RulerBand` 报告 feed 里的标尺带厚度（独立小地图为 0）。
- 自定义装饰器/小地图实现 `IWorkflowGridDecorator` / `IWorkflowMinimapOverlay` 时，视口与指标都经 `SurfaceViewportFeed.Changed` 读 `Current` 与 `CurrentMetrics`；不要另起时钟或用 `@onwheel` 抢表面滚轮。

### E. 改 TFM / 引用方式

1. 本家是 `net6.0;net10.0` TFM 组（`VeloxDev.Razor.csproj` 的 `TargetFrameworks`），两个都不是 `NETSTANDARD2_0`，`Transition.cs` 的 `#if !NETSTANDARD2_0` 因此恒为真；加回 `netstandard2.0` 会让那组 `System.Numerics` 重载消失。加 TFM 还会改变 `wwwroot/` 的静态资源打包面。
2. csproj 里的 `ProjectReference` / `PackageReference` 是一对互斥的双轨（Debug `ProjectReference` / 非 Debug `PackageReference`），改一条要同时看另一条。
3. 别用 `obj/` 下的目录推断 TFM：那里可能有 csproj 未声明的 `net8.0` 产物目录（来自树外的属性覆盖）。

---

## 四、联动清单（加一个 X 时必须同步修改的所有位置）

漏一处通常不报错，只是静默少一个能力。

### 4.1 加一个采样器

- [ ] `TransitionSystem/Samplers/XxxSampler.cs`（命名空间 `VeloxDev.Adapters.NativeSamplers`，类名跨适配器不重名）
- [ ] `TransitionSystem/Interpolator.cs` 的静态构造登记（不登记 = 永不运行）
- [ ] `TransitionSystem/Transition.cs` 补手写 `Property` 重载（这家独有；缺了是「声明不出来」）
- [ ] `Src/Test/Functional/AutoTest/Samplers/RazorEntries.cs`：`Target` 属性 + 一条 `Entry` + 放进 `All`（漏了直接红）
- [ ] `memory/modules/TransitionSystem/adapters/razor.md`
- [ ] 这条类型在别家也该有时：各家 `Interpolator.cs` 各加一份 —— 各家清单不同，别按这家猜

### 4.2 加 / 换一个视图组件，或改 JS 契约

- [ ] `Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/` 的 `.razor` + `.razor.cs`
- [ ] `Scripts/veloxdev.workflow.ts`（`init*` / 函数 / 底部 `export const`）、`Scripts/globals.d.ts`（及 full demo 镜像）与 `wwwroot/veloxdev.workflow.css`；生成文件 `wwwroot/veloxdev.workflow.js` 不提交
- [ ] `Src/Templates/VeloxDev.Razor.Templates/working/content/` 下各条目里对应的那个（`workflow-tree-view` / `-node-view` / `-slot-view` / `-link-view` / `-grid-decorator` / `-minimap-overlay` / `-template-selector`）
- [ ] **消费方要写的 DOM 钩子**：`.veloxdev-wf-node-card`、`.veloxdev-wf-slot-svg`、`data-veloxdev-link-id` / `-sender-slot` / `-receiver-slot`、`data-veloxdev-link-curve` 是模板/demo 提供的，适配器保证不了它们（见 `architecture.md` §2.3(c)）—— 模板改了这几处，帧写入的卡片缩放/连线路径会静默找不到元素
- [ ] 两套 demo 都要过：`Examples/Workflow/Blazor/Demo/` 与 `Examples/Workflow/Blazor Trimmed/Demo/`
- [ ] `skills/veloxdev-create-workflow/references/practices/gui/razor.md`
- [ ] `memory/modules/WorkflowSystem/adapters/razor.md`；模板侧形状变了才动 `memory/modules/Templates/adapters/razor.md`
- [ ] `VeloxDev.slnx` 只在新增项目时才动

### 4.3 以这家为模板搬一个新平台（多数东西不能抄）

| 这家的东西 | 能抄吗 |
|---|---|
| `wwwroot/` + `_content/` 模块导入路径、表面级共享 `WorkflowJsModuleHandle` | 不能 —— 这是「服务端 + 浏览器」两家制才有的形状 |
| 「组件即行为」+ `[Parameter]` + `RenderFragment` 槽 | 不能 —— 别家有附着属性/`DataTemplate`/基类那套；契约成员相同、装配方式不同 |
| `firstRender && IsEnabled` 的闸门 | 不能直接抄 —— 这是「没有 `IsEnabled` 回调」的结果；XAML 那几家有 `OnIsEnabledChanged` |
| `WorkflowGeometryScope`（`AsyncLocal` 深度计数）「缩放中让开」 | 思路可抄，但它在 Razor 适配器里（`AttachedBehaviors/WorkflowGeometryScope.cs`），别家要自己保留一份而不是引用本程序集 |
| 原子提交顺序（枢轴 → `Scale` → `EnsureNegativeCover` → 重布局 → `PivotCenterScroll` → `ClampScrollOffset`） | 该抄的在这里 —— 但它是契约，见 `memory/modules/WorkflowSystem/extension.md` §3.9 与 `WorkflowSurfaceMath` |
| `WorkflowGridDecorator` 放在适配器里（而非模板包） | Razor 与 WinForms 都这么做；另几家放模板包（见 `WorkflowSystem/extension.md` §4.3 的对照表） |

其余注册位置（`VeloxDev.slnx`、各模板条目、两套 demo、skill 平台页、`adapters/<平台>.md`）见 `memory/modules/WorkflowSystem/extension.md` §4.3。

---

## 五、几个「以为能改、其实不该改」的地方

1. **`GUARD_TAIL_MS = 300`** 是迟到 Blazor 渲染的守卫窗口：帧写入节点/连线后，MutationObserver 在窗口内把被改写的包装样式或 `d` 覆盖回最新帧值；真实 `pointerdown` 调 `clearGuard`。帧按 `epoch` + `frameId` 过滤，过期帧不发 DOM 写入。
2. **节点卡片的设计宽由 `WorkflowNodeDragBehavior.DesignWidth` 登记到表面**（`WorkflowSurfaceBehavior.RegisterDesignWidth`），`WorkflowSurfaceFrameBuilder` 算 `CardScale = width / designWidth` 并随 `WorkflowNodeGeometry` 下发。`cardDesignWidth`（`data-veloxdev-node-design-width` → 内联 `width` → 260）只作未传 `DesignWidth` 的模板兜底；消费方卡片的 `.veloxdev-wf-node-card` 类不能省，漏掉时 JS 不改卡片缩放（模板侧约定见 `memory/modules/Templates/adapters/razor.md` P7）。
3. **CSS 里那几处承重声明**（`architecture.md` §2.5）：宿主尺寸归 JS、内容层靠 `left/top` 平移、插槽盒贴字形。把 `.veloxdev-wf-canvas-host` 的 `width:0;height:0` 改成初值、或删掉 `line-height:0`，行为都会变。
4. **`GlobalUsings.cs` 三行与七家逐字相同** —— 它不是这家的差异点，改它等于改七家（且 `global using` 不随包传）。
5. **那几个零 C# 调用的导出**（`getCanvasTranslate` / `scrollToRatio` / `scrollByDelta` / `scrollSurfaceBy`）：
   它们是 `window.veloxdevWorkflow` 的公开面；`scrollByDelta` / `scrollSurfaceBy` 转发 `panSurfaceBy`。`Examples/` 下零命中，删之前先确认宿主互操作。`getViewportSize` 由表面初始化调用，`measureMinimapArea` 只在 JS 独立小地图回退里用。
6. **`WorkflowMinimapOverlay.ViewportFill` 的适配器默认值改了不影响生成的项目**：
   模板写死 `transparent`（见 `Templates/adapters/razor.md` P4），要改观感得改模板那一行。
7. **`Interpolator` 静态构造里加错类型不会报错**，只会让某个类型静默走到「无采样器」路径（`decimal` 在本家有 `Property` 重载但没有采样器）。
8. **连线几何只在 C#/Core 算，JS 只写 `d`**：`WorkflowSurfaceFrameBuilder.BuildLink` 调 Core `LinkCurve.LinkCurvePoints` 并经 `WorkflowLinkPathFormatter` 生成最终 `CubicPath` / `PolylinePath`；JS `applyLinkGeometryToSvg` 按标记元素选一种并写 `d`、派发 `veloxdev-link-geometry`。模板连线视图用 `LinkCurve.BuildLinkCubic` 算自己的绘制并 `PublishCurve` 供命中。改连线几何改 Core/C#。
9. **Blazor 的字符串组件参数必须写 `@`。** `Fill="NodeFill"` 传的是字面量 `"NodeFill"`，不是父组件的属性值；SVG 收到无效 fill 会按黑色画。`WorkflowMinimapOverlay.razor` 的 `<MinimapNodeLayer Fill="@NodeFill" RadiusCss="@NodeRadiusCss" />` 就是这类；改组件参数时先看参数类型，`string` 且要传属性值就写 `@`。
10. **Razor 适配器的颜色默认值是 CSS，不是 XAML ARGB。** `#DC38BDF8` 在 CSS 里是另一种颜色（或无效）；模板的 `ToCss` 负责把符号的 `#AARRGGBB` 转成 `rgba()`，适配器自身的默认值也必须是 `rgba()`。
