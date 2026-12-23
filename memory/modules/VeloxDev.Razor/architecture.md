# VeloxDev.Razor — 架构

> 代码：`Src/Adapters/VeloxDev.Razor/`（`WorkflowSystem/AttachedBehaviors/` 是 `.cs` 与 `.razor` 两组文件；`WorkflowSystem/Input/RazorInputMapper.cs`；`TransitionSystem/` 有直子文件 + `Samplers/StringSampler.cs`；`DynamicTheme/ThemeValueConverters.cs`；顶层 `GlobalUsings.cs`），另有 `_Imports.razor`、`wwwroot/veloxdev.workflow.js`、`wwwroot/veloxdev.workflow.css`。
> **本模块没有 `adapters/` 子目录**（模块名即平台）。三条轴的平台差异分别落在
> `memory/modules/WorkflowSystem/adapters/razor.md`、`memory/modules/TransitionSystem/adapters/razor.md`、
> `memory/modules/Templates/adapters/razor.md`。

---

## 一、一个项目、三条轴，外加 `wwwroot/`

Razor 类库（`Microsoft.NET.Sdk.Razor`），带 `wwwroot/`。三条轴的契约在 C#，很大一部分平台实现跑在 JS 与 CSS 里。

| 轴 | Core 契约 | 本项目落点 | 平台差异记在哪 |
|---|---|---|---|
| WorkflowSystem | 七个视图角色 + 模型事件 | `WorkflowSystem/AttachedBehaviors/`（`.cs` + `.razor`）+ `wwwroot/` | `memory/modules/WorkflowSystem/adapters/razor.md` |
| TransitionSystem | 宿主 / 解释器 / 调度器 / 采样器 | `TransitionSystem/`（平台类型 + 一个采样器） | `memory/modules/TransitionSystem/adapters/razor.md` |
| DynamicTheme | `IThemeValueConverter` | `DynamicTheme/ThemeValueConverters.cs` | `memory/modules/DynamicTheme/architecture.md` §六 |

**三条轴在程序集内互不引用**：`AttachedBehaviors/` 下零 `Transition<T>` / `Interpolator` / `ThemeManager` 符号，`TransitionSystem/` 下零 `Workflow` 符号。跨轴只能在宿主侧接线。

**不解决什么（常被误以为在这里）：**

| 不在模块内 | 实际归谁 |
|---|---|
| 七个角色的职责、契约成员、注册位置 | `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 |
| 缩放/平移/虚拟化/槽位锚点的数学 | Core `WorkflowSurfaceMath`、`WorkflowSlotUpdateGate`、`SlotLayoutPipelineCore` 等 |
| 手势 `PreventDefault` 裁决 | JS 末尾「GESTURE VERDICT」段的 `requestPressVerdict` / `requestWheelVerdict` / `pressWhenAllowed`，C# 侧 `WorkflowSurfaceBehavior.razor.cs` 的 `RequestPressVerdict` / `RequestWheelVerdict` / `RequestWheelScroll` / `RoutePress` / `RouteComponentPress` / `ResolveComponentTarget` |
| 平台输入到 Core 输入的翻译 | `WorkflowSystem/Input/RazorInputMapper.cs`（键名、修饰位、鼠标键、租借与路由） |
| 模型事件到宿主 sink 的转发 | `WorkflowSystem/AttachedBehaviors/WorkflowEvents.cs`（`Attach` 转调 Core `WorkflowEventRelay`） |
| 画布平移偏移供模板使用 | `WorkflowSystem/AttachedBehaviors/WorkflowCanvasTransformBehavior.cs`（`GetOffset` / `ToCss` / `GetTransformStyle`） |
| 生成器 / 分析器 | 本项目不引用分析器包，`VeloxDev.Razor.csproj` 只引用 `VeloxDev.Core` |
| `dotnet new` 模板包 | `Src/Templates/VeloxDev.Razor.Templates/`（形状见 `memory/modules/Templates/adapters/razor.md`） |
| 人面向的「怎么用模板搭 Blazor 工作流视图」 | `skills/veloxdev-create-workflow/references/practices/gui/razor.md` |

---

## 二、`wwwroot/`：平台实现跑在浏览器里

### 2.1 JS 与 CSS：两类角色

| 文件 | 角色 |
|---|---|
| `veloxdev.workflow.js` | 几何与手势权威：平移/滚动/边缘扩张、节点拖拽、插槽连接与槽位测量、滚轮缩放与分流、小地图视口块与节点矩形、刻度带平移。包在 `window.veloxdevWorkflow` IIFE 里，底部另有 ES 模块 `export const` 块 |
| `veloxdev.workflow.css` | 不只是外观，还是测量契约的一部分（见 §2.5） |

JS 里另有两个 `window` 级工具函数 `downloadFile` / `openFileDialog`，适配器自己不用，只有 demo 调。

### 2.2 谁调用谁：表面导入一次，子孙借用，`init*` 返回句柄

适配器不注入 CSS（宿主自己在 `App.razor` 写 `<link href="_content/VeloxDev.Razor/veloxdev.workflow.css">`）。JS 路径硬编码为

```
import "./_content/VeloxDev.Razor/veloxdev.workflow.js"
```

由 `WorkflowSurfaceBehavior` 在 `OnAfterRenderAsync(firstRender)` 导入一次，并把它包进 `CascadingValue TValue="WorkflowJsModuleHandle"`（`WorkflowSurfaceBehavior.razor`；表面同时级联自身与 `SurfaceViewportFeed`）。子孙组件（`WorkflowNodeDragBehavior`、`WorkflowSlotLayoutBehavior`、`WorkflowSlotConnectionBehavior`、`WorkflowMinimapOverlay`）在 `OnAfterRenderAsync` 里经 `ResolveModuleAsync()` 等待 `SharedModule.Ready` 借用同一份 `IJSObjectReference`；表面未启用或导入失败时 `WorkflowJsModuleHandle.SetUnavailable()` 让它们各自回退到自己的导入，只有 fallback 的拥有者负责释放。

**模块内部是「按 scroller id 键控的一组模块级字典」**（这家独有，坑见 §六·2）：
`surfaceRegistry`、`minimapMappings`、`minimapRects`、`minimapLastWorld`、`surfaceLayouts`、`surfaceSizers`、`surfaceNodeWrappers`、`surfaceZoomState`、`surfaceSettleRunning`、`surfaceReporters`。键一律是滚动器的 DOM id（即 `WorkflowSurfaceBehavior.ScrollViewerId`，默认 `"veloxdev-wf-scroll"`）。

### 2.3 C# ↔ JS 的数据形状

**（a）JS 只用 `document.getElementById(scrollerId)` 找滚动器，其余靠 class 找**：`.veloxdev-wf-canvas-host` / `-canvas-content` / `-grid` / `-axis-x` / `-axis-y` / `-canvas` 一律 `querySelector`。`CanvasId`（默认 `"veloxdev-wf-canvas"`）只渲染成元素 id（`WorkflowSurfaceBehavior.razor` 的 `id="@CanvasId"`），`initSurface` 的形参里没有它，JS 也不读它；它是给 XAML 那几家 `CanvasName` 对齐的空转参数。

**（b）适配器写、JS 读的 DOM 钩子：**

| 钩子 | 写在哪 | JS 拿它做什么 |
|---|---|---|
| `data-veloxdev-node-id` | `WorkflowNodeDragBehavior.razor`（id 来自 `WorkflowRuntimeIds.Get`） | 拖拽起手、`setNodePosition`/`setNodeSize`、缩放的节点几何（`applyZoomSurface` 与 `applyZoomGeometrySettle` 扫 `.veloxdev-wf-node-drag` 建 `{id: wrapper}` 映射） |
| `data-veloxdev-slot-id` | `WorkflowSlotConnectionBehavior.razor` | 槽位实时测量（`initSlotLayout` 的 `measure()` 扫 `[data-veloxdev-slot-id]`）与连接手势的命中判定（`initSlotConnection` 的 `resolveSlotAt`） |

**（c）消费方（模板 / demo）写、JS 读的钩子 —— 适配器保证不了：**

| 钩子 | 谁写 | 漏了会怎样 |
|---|---|---|
| `.veloxdev-wf-node-card` | 模板/demo 的 node-view | 深缩放时卡片不跟着 wrapper 缩放与 settle 重断言；不报错 |
| `.veloxdev-wf-slot-svg` | 模板/demo 的 slot-view | `glyphRect` 退化成量整个插槽盒，锚点会因内联 SVG 的基线间隙漂 |
| `data-veloxdev-link-id` / `-sender-slot` / `-receiver-slot` | 模板/demo 的 link-view | 深缩放时曲线端点折不动（`syncLinksForNode` / `applyZoomLinkCurves` 读这几个属性）；不报错 |
| `data-veloxdev-link-curve` | 模板/demo 里画曲线的那一个元素 | 同上：JS 只写带这个标记的元素，少了它那条线在缩放帧里停在旧端点；不报错 |

**（d）两个方向的载荷：**

| 方向 | 名字 | 形状 |
|---|---|---|
| JS → .NET | `OnSurfaceScroll`（`WorkflowSurfaceBehavior.razor.cs`） | 八个 `double`：`scrollLeft, scrollTop, viewportW, viewportH, canvasW, canvasH, offsetX, offsetY`（JS `initSurface` 的 `report()`） |
| JS → .NET | `OnWheelZoom`（`initWheelZoom` 回调） | `wheelDelta` 与有效长度 `scrollX/Y`、`viewportW/H`、`reachW/H` |
| JS → .NET | `RequestWheelScroll`（同上，`initWheelScroll` 回调） | `localX, localY, deltaX, deltaY, modifiers, targetId`，返回是否被订阅者否决；普通滚轮整笔走它 |
| JS → .NET | `OnSlotLayoutBatch`（`WorkflowSlotLayoutBehavior.razor.cs`） | `string[][]`，每项 `[id, cx, cy]`，数字是 JS `toFixed(2)` 的字符串；C# 用 `InvariantCulture` 解析后喂 `SlotLayoutPipelineCore.Measure` |
| JS → .NET | `OnNodeDrag(dx,dy)` / `OnNodeDragEnd` / `OnSlotConnectionStart/Move/End` | 见 `WorkflowNodeDragBehavior.razor.cs`、`WorkflowSlotConnectionBehavior.razor.cs` |
| JS → .NET | `RequestPressVerdict`（表面/节点/插槽，返回 bool）/ `RequestWheelVerdict`（表面，返回 bool）/ `OnHoverTarget(id)` | `(localX, localY, button, modifiers, targetId)`；滚轮加 delta；协议见 `WorkflowSystem/adapters/razor.md` §二·6 |
| JS → .NET | `OnMinimapAreaMeasured` / `OnMinimapScrollRange`（`WorkflowMinimapOverlay.razor.cs`） | 可用角与滚动上限；小地图据此算映射与视口块 |
| .NET → JS | `applyZoomSurface` 的 `nodeGeometry`（`WorkflowSurfaceBehavior.OnWheelZoom` 调用） | `string[][]`，每项 `[nodeId, left, top, w, h]`，由 C# 用 `"0.###"` + `InvariantCulture` 写成 |
| .NET → JS | `applySurfaceNavigation` | `Locate` 的落点（`CenterOnAsync` 调它） |
| .NET → JS | `setMinimapMapping` / `setMinimapViewport` / `refreshMinimapViewport` / `refreshMinimapNodes` / `setMinimapNodeRect` / `applyMinimapNodeRects` | 小地图映射、视口块、节点矩形（`MinimapNodeLayer.razor` 首渲，之后 JS 按索引改属性） |
| .NET → JS | `setSurfaceLayout` / `setNodePosition` / `setNodeSize` / `scrollToPosition` / `scrollSurfaceBy` / `toCanvasLocal` | 一维数值 + id / 元素引用 |

硬规则（`veloxdev.workflow.js` 的 `applyZoomSurface` 附近注释）：除布局偏移外所有长度都是有效（画布/世界）长度；JS 拥有边缘预留并自行加回；.NET 不得传入用它自己（滞后的）边缘算出的原始 host/scroll 值。

边缘扩张只有 JS 知道；.NET 的 `_offsetX/_offsetY` 只是「不小于标尺厚度」的镜像（`WorkflowSurfaceBehavior.OnParametersSet` 的 `Math.Max(_offsetX, RulerThickness)`），落后于 JS 自动扩张。

### 2.4 必须同帧完成的事：`applyZoomSurface` 是一个原子事务

Ctrl+滚轮由 `initWheelZoom` 监听：JS 先把净 `deltaY` 加总再发一次 `OnWheelZoom`。C# 侧一个 `using var _zoomScope = WorkflowGeometryScope.Zoom()` 罩住整段（`OnWheelZoom` 里），然后：

1. 写出枢轴 → `Scale`（复合 `count` 次）→ `EnsureNegativeCover`；
2. 用 `reachW/H`（JS 现读）夹一次 `contentW/H`、算一次 `PivotCenterScroll` + `ClampScrollOffset`，再用夹完之后的新 offset 重算一次 scroll；
3. `await _module.InvokeVoidAsync("applyZoomSurface", …)`。

JS 的 `applyZoomSurface` 在一个同步块里：内容/网格/坐标轴平移 → 宿主尺寸增长 → 节点 wrapper 与卡片折叠几何 → 现读槽位中心重写带 `data-veloxdev-link-curve` 的曲线 → `scrollLeft/Top` → 打戳 `surfaceZoomState` 并启动 settle → 回报 `surfaceReporters`。节点几何若走 .NET 要经过「JS 测量 → `OnSlotLayoutBatch` → 写 `slot.Anchor` → 重渲染」一圈 SignalR 往返；这一家把最终几何在 JS 里就地写定，.NET `await` 到底。

**settle 尾窗**：`stampedAt` + `SETTLE_TAIL_MS = 250`。每帧重断言被戳节点几何与连线端点（`scheduleZoomSettle`），直到最后一次戳后 250 ms 内无新戳，盖住上一轮突发的迟到 .NET 渲染。真实 pointerdown 会删戳（`initSurface` 的 `onUserPointerDown`）。250 约等于一轮 SignalR 往返 + 渲染：改小漏帧、改大与用户平移打架。

**普通滚轮整笔归适配器**：`initWheelScroll` 挂在表面根上（小地图与标尺是 `.veloxdev-wf-scroll` 的兄弟，挂在容器上收不到）。它在轮事件内同步 `preventDefault`，先走 `innerScrollerHasRoom` 让有可用余量的内层滚动框整笔吃掉这一格，再调 `RequestWheelScroll` 定夺；没被拦下时默认竖滚由 `SurfaceScroller` → `scrollSurfaceBy` 补上。与 `initWheelZoom` 按 `ctrlKey` 互斥，一笔物理滚轮只路由一次。

### 2.5 CSS 是测量契约的一部分

| 声明 | 为什么承重 |
|---|---|
| `.veloxdev-wf-canvas-host { width:0; height:0 }`（`veloxdev.workflow.css`） | 宿主尺寸只由 JS 写；给 CSS 一个初值会让 Blazor 重渲染把已扩张的尺寸缩回去 |
| `.veloxdev-wf-canvas-content { position:absolute; left:0; top:0 }` | 内容层靠 `left/top` 被 JS 平移到 `边缘 + 布局偏移`，世界原点才落在网格/坐标轴的交点 |
| `.veloxdev-wf-slot { display:inline-flex; align-items:center; justify-content:center; line-height:0 }` | 让插槽包装盒紧贴字形，`getBoundingClientRect` 的中心才落在图形上而不是被内联 `<svg>` 的基线间隙带偏。`line-height:0` 是契约 |
| `.veloxdev-wf-slot-svg { display:block }` | 同上的另一半 |

### 2.6 手势进行时的逐帧视觉归 JS

拖动进行时每帧等一次 SignalR 往返会让连线慢一拍、标尺慢一拍。修复在适配器层：

- **拖动节点 → 连线**：`initNodeDrag` 的 `flushDelta` 在写节点 `left/top` 的同一 rAF 里调 `syncLinksForNode`：从实时槽位 DOM 量端点（`linkEndsFromSlotElements`），按 `LinkCurve.PortOutward`/`CurvePoints`/`Sample` 的公式重写曲线 —— 无 `data-veloxdev-link-curve` 按 128 点折线，有标记按三点控制曲线。写过的 path 装 MutationObserver 挡迟到的旧渲染，拖放后守卫保留 400ms；每次写完 `dispatchEvent('veloxdev-link-geometry')`，`flow.js` 据此作废缓存的 `getTotalLength()`。
- **平移画布 → 标尺**：标尺在滚动容器外，`initSurface` 的 `applyRulerPosition` 每帧写 `.veloxdev-wf-ruler-inner` 的 translate，公式同 `WorkflowGridDecorator.TopTransform`：`布局偏移 + max(0, 边缘偏移 − 标尺厚度) + 标尺厚度 − scroll`。厚度读装饰器的 `data-veloxdev-ruler-thickness`（不能读 `offsetHeight`，标尺带带 1px 分隔线）。MutationObserver 同样挡迟到渲染。
- **装饰器只负责「刻度够用」**：`EnsureWindow` 按「可见范围 ± 一个视口」渲染，视口移出窗口余量的一半才 `StateHasChanged`；`@key="tick.Pos"` 只增删边缘刻度。
- 依据：`veloxdev.workflow.js` 的 `syncLinksForNode` / `applyRulerPosition`，`WorkflowGridDecorator.razor.cs` 的 `EnsureWindow`。验证用 `Src/Test/Harness/agent-web-harness.ps1`：服务端必须以 `--launch-profile Demo` 启动（不带 profile 时静态资源返回空响应）；拖动态测 path 起点与实时槽位中心的距离，滚动后测标尺 transform 与刻度覆盖。

---

## 三、`TransitionSystem/`：注册与工厂

| 要注册的东西 | 注册点 | 什么时候真的发生 |
|---|---|---|
| 采样器（`string`） | `Interpolator` 的静态构造（`TransitionSystem/Interpolator.cs`） | 第一次构造 `Transition<T>` 时（Core 的字段初始化器 `new()`） |
| 宿主/解释器/优先级 | `TransitionScheduler` 的类型实参（`TransitionScheduler.cs`） | 编译期写死 |
| DynamicTheme 的调度器工厂 | `Interpolator.CreateScheduler` | 宿主必须显式调 `ThemeManager.SetPlatformInterpolator(new Interpolator())` |

没有程序集级入口，也没有 `Initialize()`；只有 `Interpolator` 的静态构造。工厂写 `FindOrCreate` 而不是 `new`（`Interpolator.CreateScheduler`）—— 只有它会把调度器按 target 归档。

`Transition<T>` 的 `Property` 是逐类型手写的重载表（`TransitionSystem/Transition.cs`，首个重载是 `int` 版本；`#if !NETSTANDARD2_0` 块包住 `Vector2` / `Vector3` / `Vector4` / `Quaternion`，本家两个 TFM 都不是 `NETSTANDARD2_0`，恒为真）。缺口（`long` 声明不出来、`decimal` 声明得出但无采样器）在 `memory/modules/TransitionSystem/adapters/razor.md` §二·3；在这家，漏登记采样器的症状是「写不出来」（该表没有泛型兜底）。

---

## 四、`WorkflowSystem/AttachedBehaviors/`：没有附着属性系统，组件即行为

Blazor 没有附着属性系统；七个角色是 Razor 组件，靠 `[Parameter]` + `RenderFragment` 槽装配：

- 画布宿主 `WorkflowSurfaceBehavior`（`.razor`）用三个 `CascadingValue` 把自身、`SurfaceViewportFeed` 与 `WorkflowJsModuleHandle` 发给子树，用 `RenderFragment` 形参接收 `GridDecorator` / `Minimap` / `ChildContent`（`SurfaceCanvas`）/ `LinkMenu`（`ILinkComponent`）。
- `@namespace VeloxDev.WorkflowSystem.AttachedBehaviors` 写在每个 `.razor` 第一行 —— 七家共用的同一份命名空间（Core 里不存在它），宿主必须 `@using VeloxDev.WorkflowSystem.AttachedBehaviors`。换命名空间 = 宿主找不到组件且不报错。

组件形状：

- **有 JS 句柄的组件**：`WorkflowSurfaceBehavior` 在 `firstRender && IsEnabled` 时导入模块并调 `initSurface`（+ `initWheelZoom` / `initWheelScroll`）；`WorkflowNodeDragBehavior`、`WorkflowSlotLayoutBehavior`、`WorkflowSlotConnectionBehavior` 在 `firstRender && IsEnabled` 时调 `ResolveModuleAsync()` 再 `init*`；`WorkflowMinimapOverlay` 的门槛是 `firstRender && !string.IsNullOrWhiteSpace(ScrollViewerId)`（没有 `IsEnabled`）。
- `WorkflowGridDecorator` 与 `ViewPool` 不接 JS。
- **`IsEnabled` / `ZoomEnabled` 只在第一次渲染读一次**，之后改这两个参数不会重新初始化；与 XAML 适配器各自注册 `OnIsEnabledChanged` 的做法刻意背离（WinForms 也用基类而非回调；差异清单见 `WorkflowSystem/adapters/razor.md`）。要换开关 = 重新挂载组件。
- **`firstRender` 是闸门**：组件若在第一帧被条件渲染挡住，之后再出现也不会初始化。模板在 `@if (Tree is not null)` 里包住整个 surface，就是这个形状的实例。
- **`WorkflowMinimapOverlay.ScrollViewerId` 没有默认值**（可空 string），`initMinimap` 被 `!string.IsNullOrWhiteSpace(ScrollViewerId)` 挡住 ⇒ 不传它的小地图只画不动；宿主传的 id 也要与 surface 的 `ScrollViewerId` 一致，表面才会登记并逐帧推视口块。`CanvasId` 是空转参数（见 §2.3(a)）。

**重渲染与几何**：`WorkflowSurfaceBehavior` 订阅树/节点集合/可见集；结构变化才重建内容子树，纯位置变化不重建（`OnNodePropertyChanged`）；节点的位置与尺寸由 `WorkflowNodeDragBehavior` 经 JS `setNodePosition` / `setNodeSize` 写 DOM，缩放中全部让位给 `applyZoomSurface`。节点/连线的视图重渲染由模板负责（`memory/modules/Templates/adapters/razor.md` §二·2）。`SurfaceViewportFeed` 是给装饰器的廉价通道（`WorkflowSurfaceBehavior` 的 `_feed`；`WorkflowGridDecorator.razor.cs` 的 `ViewportFeed` 订阅）。

**`WorkflowRuntimeIds`** 给节点/插槽分配稳定 id（`ConditionalWeakTable` + 反向弱索引），同一对象跨重渲染同一 `data-*-id`；小地图节点层也用它作 `@key`。**`WorkflowPresentation.cs`** 是模板共用的展示助手（调色板、`ToCss`、插槽切分）。

**`ViewPool` 是渲染器原生的视图池，不走 Core 的视图系统。** `ViewPool.razor(.cs)` 订阅 `INotifyCollectionChanged` → 按 `ItemsSource` 引用变化快照（合并到 renderer 下一回合）→ 用 `ItemTemplate` / `KeySelector` 渲染；diff、节点复用与生命周期归 Blazor 渲染器，不接 `ViewSourcePipelineCore` / `ViewPoolCore`（`Src/Core/VeloxDev.Core/WorkflowSystem/ViewHosting/`）。三条不成立的契约（Factory / Container / Scheduler）见 `memory/modules/WorkflowSystem/adapters/razor.md` §二·7。

**小地图节点层**：`MinimapNodeLayer.razor` 只在挂载/层重建时渲染一次矩形（`ShouldRender` 返回 false 之后）；之后 `WorkflowMinimapOverlay` 走 `setMinimapNodeRect` / `applyMinimapNodeRects` 由 JS 改属性，避免每次映射变化重渲整层。拖拽导航仍在 JS（Core 的越界模型写 `NegativeOffset`/`PositiveOffset`，适配器的越界在 JS 侧，直接套 Core 会平移两次）。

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
| net10.0 打开 `EnableTrimAnalyzer` / `EnableAotAnalyzer` | 同名属性 | 只做分析告警，不产出裁剪元数据 |

`obj/` 里可能有 csproj 未声明的 TFM 目录（如 `net8.0`，来自树外的 `-p:TargetFramework=…` 覆盖）—— 不要按 `obj/` 推本项目的 TFM。

---

## 六、陷阱（带依据）

1. **`refreshMinimapViewport` 只在重算过映射的渲染后调用**（`WorkflowMinimapOverlay._refreshViewport`，由 `Recompute` 置位；`OnAfterRenderAsync` 里才触发），不是每次渲染。JS 的 `refreshMinimapViewport` 注释说重渲染会用过期的 .NET 状态（`MappedViewport`）覆盖视口块；`MappedViewport` 在全仓只出现在这条注释里，没有任何声明。调用不是空转（JS 重放 `minimapLastWorld` 并重读 SVG 尺寸），但注释描述的机制不存在。
2. **默认 id 在同一页上不能重复。** §2.2 那组字典以滚动器 id 为键，默认值是常量（`WorkflowSurfaceBehavior.ScrollViewerId` 的 `"veloxdev-wf-scroll"`）。两个 surface 都不传 id 时，第二个 `initSurface` 覆盖第一个的注册项 ⇒ 前者滚动不上报、边缘不扩张，两个小地图一起指向后一个滚动器。不报错。
3. **小地图导航在 JS，不在 C# 侧管线**：`initMinimap` 实现 always-center（按下点即视口中心，无抓取锚点；与 Jalium 同形），拖拽靠 JS 的越界偏移；`WorkflowMinimapOverlay` 的 C# 侧只保留管线契约形状（拖拽路径未启用）。改导航前先对齐 JS 与 Core 的越界模型。
4. **有若干 ES 导出在 C# 侧零调用点**：`getCanvasTranslate` / `getViewportSize` / `scrollToRatio` / `scrollByDelta` / `ensureCanvasSize` / `measureMinimapArea` 在 C# 侧没有调用点（`measureMinimapArea`、`scrollByDelta` 在 JS 内部使用；全部是 `window.veloxdevWorkflow` 的公开面，也是宿主 JS 的口子）。`scrollToPosition` 由适配器走模块导入调（`WorkflowSurfaceBehavior.OnAfterRenderAsync`、`CenterOnAsync` 等）；`applySurfaceNavigation` 是 `Locate` 的落点（`CenterOnAsync` 调它）。删这些之前先确认没有宿主在用它们。
5. **`ScrollViewerId` / `CanvasId` 之外，宿主还要给 `Minimap` 传一次同样的 id。** surface 的 id 只管自己，小地图要再传一次并与 surface 一致；两者是各自独立的参数，不是级联。
6. **`WorkflowGeometryScope` 是 `AsyncLocal`，不是线程静态。** `WorkflowSystem/AttachedBehaviors/WorkflowGeometryScope.cs` 用 `AsyncLocal<int>` 计深度（在本适配器里，不在 Core），`IsZooming` 期间各几何写手自己让开（`WorkflowNodeDragBehavior.razor.cs`、`WorkflowSurfaceBehavior.OnNodePropertyChanged`）。一次缩放手势里所有 await 之后仍在同一 `ExecutionContext` 的代码都能读到它；放到 `Task.Run` 或另一个 circuit 的线程上就读不到。
7. **组件收尾按各自形状**：`WorkflowGridDecorator` 在 `Dispose` 里退订 `SurfaceViewportFeed`；`WorkflowMinimapOverlay` 用 `_disposed` 配 16 ms 去抖（`RebuildAfterThrottleAsync` 的 `Task.Delay(16)`，不是 `CancellationTokenSource`），`DisposeAsync` 调 `_pipeline.Dispose()`、向表面注销视口、释放句柄与自有模块；`WorkflowSurfaceBehavior.DisposeAsync` 释放三个 JS 句柄与 `_sharedModule`（模块由表面持有）；子孙只在 fallback 自有模块时释放。`WorkflowGeometryScope.ScopeHandle` 另有自己的 `_disposed`。新增组件照对应形状收尾。
8. **`OnSlotLayoutBatch` 的解析是不变文化的。** `WorkflowSlotLayoutBehavior.OnSlotLayoutBatch` 用 `double.TryParse` + `NumberStyles.Float` + `InvariantCulture`。新增跨端数字解析时照这个形状。
9. **「Blazor Trimmed」这个 demo 没有被裁剪。** `Examples/Workflow/Blazor Trimmed/Demo/Demo.csproj` 里没有 `PublishTrimmed`；本项目也从不产出裁剪元数据。不要拿它当「Blazor 侧过了裁剪验证」的证据。
10. **ES 模块导出与 `window` 全局是两套面。** C# 用模块导入（§2.2），只有底部的 `export const` 与 `init*` 返回值进得来；`window.downloadFile` / `openFileDialog` 是给宿主的普通脚本面。

---

## 七、入口：我要改 X 先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 滚轮缩放、平移、滚动上报、边缘扩张、每帧原子提交 | `wwwroot/veloxdev.workflow.js` 的 `initSurface` / `applyZoomSurface` / `scheduleZoomSettle` / `initWheelZoom` / `initWheelScroll`，C# 侧是 `WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.razor.cs` |
| 缩放的枢轴与夹取顺序 | `WorkflowSurfaceBehavior.razor.cs` 的 `OnWheelZoom` —— 数学在 Core `WorkflowSurfaceMath` |
| 节点拖拽的落点、包装盒尺寸、z-index | `WorkflowSystem/AttachedBehaviors/WorkflowNodeDragBehavior.razor(.cs)` + JS 的 `initNodeDrag` / `setNodePosition` / `setNodeSize` |
| 插槽连接的两阶段命令 | `WorkflowSystem/AttachedBehaviors/WorkflowSlotConnectionBehavior.razor(.cs)` |
| 槽位锚点回传与写回 | `WorkflowSlotLayoutBehavior.razor.cs`（`OnSlotLayoutBatch`）+ Core `SlotLayoutPipelineCore` + JS 的 `initSlotLayout` |
| 标尺/网格装饰器 | `WorkflowGridDecorator.razor(.cs)`（模板侧的形状见 `Templates/adapters/razor.md`） |
| 小地图外观与导航 | `WorkflowMinimapOverlay.razor(.cs)` + `MinimapNodeLayer.razor` + JS 的 `initMinimap` |
| 视图池（渲染器原生，不接 Core 视图系统） | `ViewPool.razor(.cs)` |
| 输入翻译 / 手势裁决 | `WorkflowSystem/Input/RazorInputMapper.cs`、`WorkflowSurfaceBehavior.razor.cs`、JS「GESTURE VERDICT」段 |
| 模型事件 → 宿主 sink | `WorkflowEvents.cs`（转调 Core `WorkflowEventRelay`） |
| 画布变换给模板用 | `WorkflowCanvasTransformBehavior.cs` |
| 组件 ↔ DOM 的挂钩名 | `architecture.md` §2.3 的四张表 |
| 线程、优先级、pacer、采样器 | `TransitionSystem/` —— 差异与坑见 `TransitionSystem/adapters/razor.md` |
| 主题字符串 → 值 | `DynamicTheme/ThemeValueConverters.cs` |
| 包结构、TFM、双轨引用 | `VeloxDev.Razor.csproj` |
| **宿主怎么把这些接起来（最小可读样本）** | `Examples/Workflow/Blazor Trimmed/Demo/Components/Workflow/TreeView.razor`；完整版在 `Examples/Workflow/Blazor/Demo/Demo/Components/Pages/Workflow.razor` |

---

## 八、这份文件没写的东西

- 七个角色各自要暴露什么成员、职责表 —— `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3 与 `skills/veloxdev-create-workflow/references/practices/view-layer.md`。
- 本家的平台硬限制与逐条坑（服务端没有元素、几何往返、区域设置全量清单、`TryFind` 是线性扫描等）—— `memory/modules/WorkflowSystem/adapters/razor.md`。
- Core 的视图池为什么不接这家（Factory / Container / Scheduler 三条契约不成立）—— `WorkflowSystem/adapters/razor.md` §二·7。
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
