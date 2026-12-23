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
| JS 侧加一个能被 C# 调的入口 | IIFE 里加函数 + 底部 `export const` 加一行 | `wwwroot/veloxdev.workflow.js`（`window.veloxdevWorkflow` IIFE；`export const` 区） |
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
| 1 | 把工作流那份 JS/CSS 复制到宿主的 `wwwroot/` 里改 | 组件 import 的是包内路径 `./_content/VeloxDev.Razor/veloxdev.workflow.js`（表面导入一次、子孙经共享句柄借用，回退也走同一路径）；宿主那份永远不会被加载，改了没反应也不报错 | 改适配器的 `wwwroot/`，宿主只管 `<link>` 与包引用 | `WorkflowSurfaceBehavior.OnAfterRenderAsync`、`WorkflowJsModuleHandle`、各组件的 `ResolveModuleAsync` |
| 2 | 在 `AttachedBehaviors/` 的组件里直接驱动 `Transition<T>` / `ThemeManager` | 三条轴在程序集内互不引用是既成事实；跨一条就再也拆不开 | 想跨轴在宿主侧接线 | `architecture.md` §一 |
| 3 | 把 `IsEnabled` / `ZoomEnabled` / `ScrollViewerId` 的变更当成启停或重初始化 | 这些参数只在首帧闸门处被读（`OnAfterRenderAsync(firstRender)`），之后改它们什么都不会发生；XAML 适配器有 `OnIsEnabledChanged`，这家没有 | 启停 = 挂载/卸载组件；要「运行时可变」就在组件内部自己订阅参数变化并自己重初始化 | `WorkflowSurfaceBehavior`、`WorkflowSlotLayoutBehavior`、`WorkflowMinimapOverlay` 的 `OnAfterRenderAsync`；对照 `WorkflowSystem/adapters/razor.md` 的注册差异表 |
| 4 | 缩放时让节点/插槽/连线各自按模型自己算几何 | 缩放手势期间会与 JS 的原子提交打架 —— 一次 `applyZoomSurface` 才是一个帧的权威，散写的几何会被画成半新半旧 | 在这家让开：几何写手检查 `WorkflowGeometryScope.IsZooming` 后 `return` | `WorkflowNodeDragBehavior.OnNodePropertyChanged`、`WorkflowSurfaceBehavior.OnNodePropertyChanged`、`WorkflowGeometryScope.cs` |
| 5 | 在跨端参数里传「C# 自己算的」host / scroll / 内容尺寸 | 边缘预留（自动扩建的那部分）只有 JS 知道；.NET 的 `_offsetX/_offsetY` 只是「不小于标尺厚度」的镜像，是滞后的 | 传有效长度（`DOM 值 − 边缘预留`），让 JS 再把自己那份预留加回去 | `veloxdev.workflow.js` 的 `applyZoomSurface` 注释；`WorkflowSurfaceBehavior.OnWheelZoom` 的 `applyZoomSurface` 调用 |
| 6 | 省掉节点/插槽上的 `data-veloxdev-*` 属性 | JS 靠它们建 `{id → wrapper}` 映射与量插槽；找不到就静默跳过 | 每个 node wrapper 写 `data-veloxdev-node-id`，每个 slot 写 `data-veloxdev-slot-id`（id 来自 `WorkflowRuntimeIds.Get`） | `WorkflowNodeDragBehavior.razor`、`WorkflowSlotConnectionBehavior.razor`；JS 的 `applyZoomSurface` / `applyZoomGeometrySettle`、`initSlotLayout` 的 `measure()` |
| 7 | 两个 surface 都用默认的 `ScrollViewerId` / `CanvasId` | 那组模块级字典都以滚动器 id 为键，同页第二个 surface 会覆盖第一个的注册项 ⇒ 前者滚动不上报、边缘不扩张，两个小地图一起指向后者。不报错 | 同页多画布必须显式传不同的 `ScrollViewerId` | JS 的 `surfaceRegistry`、`minimapMappings`、`minimapRects`、`minimapLastWorld`、`surfaceLayouts`、`surfaceSizers`、`surfaceNodeWrappers`、`surfaceZoomState`、`surfaceSettleRunning`、`surfaceReporters`；默认值在 `WorkflowSurfaceBehavior.ScrollViewerId` |
| 8 | 让 surface 自己去「轮询模型」来刷新节点 | 服务端没有元素，模型变化不会自己过桥；适配器只有一个 `SurfaceViewportFeed` 是给装饰器用的廉价通道（`WorkflowSurfaceBehavior._feed`、`WorkflowGridDecorator.razor.cs` 的 `ViewportFeed`），节点位置/尺寸走 `setNodePosition`/`setNodeSize`，节点/连线的视图重渲染归模板 | 模型 → `PropertyChanged` → `StateHasChanged`，由模板组件负责（`memory/modules/Templates/adapters/razor.md` §二·2） | `WorkflowSurfaceBehavior` 的订阅与 `OnNodePropertyChanged`、`WorkflowNodeDragBehavior` |
| 9 | 给 `WorkflowMinimapOverlay` 不传 `ScrollViewerId`，指望它自己找 | 参数没有默认值（可空），`initMinimap` 被 `!string.IsNullOrWhiteSpace(ScrollViewerId)` 挡住 ⇒ 小地图只画不动；id 与 surface 不一致时表面不会向它推视口块 | surface 与 minimap 各传一次同样的 id | `WorkflowMinimapOverlay.ScrollViewerId`、`OnAfterRenderAsync`；宿主 |
| 10 | 把 `CanvasId` 当有用的参数去配 | 它被渲染成元素 id（`.razor` 的 `id="@CanvasId"`），但 JS 全部用 class 找画布，`initSurface` 的形参里也没有它 | 忽略它（改它没有任何后果） | `WorkflowSurfaceBehavior.CanvasId`；JS 的 `initSurface` |
| 11 | 在 `TransitionSystem/Samplers/` 加个 `ISampler` 类就以为生效了 | 注册表是开关，不登记 = 永不运行；而这家还多一道：手写 `Property` 表没有对应重载时，用户在 `.Property(...)` 里根本写不出来 | 建文件 → 静态构造登记 → 补 `Transition.cs` 的重载 → 补测试条目 | `Interpolator` 的静态构造 |
| 12 | 采样器类名与别家重名 | 七家共用同一个命名空间 `VeloxDev.Adapters.NativeSamplers`；同时引用两家的工程会类型歧义 | 类名跨适配器不重名（这家只提供 `StringSampler`） | `Samplers/StringSampler.cs` |
| 13 | 加新的 CSS 时按「纯外观」对待 | 本家有几处 CSS 是测量契约（宿主尺寸、内容层定位、插槽盒贴字形），改动会改几何行为 | 改前先读 `architecture.md` §2.5 那张表 | `veloxdev.workflow.css` |
| 14 | 给跨端数字用文化敏感的 `ToString()`/`Parse()` | 服务器区域设置会让小数点变成逗号，写进 CSS/SVG/JS 就崩 | 一律 `"0.###"` + `InvariantCulture`；解析同样 | `WorkflowGridDecorator.Css` / `FormatGridValue`、`WorkflowSlotLayoutBehavior.OnSlotLayoutBatch`、`WorkflowMinimapOverlay` 的 `RectWidthCss` / `RectHeightCss` / `NodeRadiusCss` / `ViewportStrokeWidthCss` |

---

## 三、步骤清单

### A. 加一个可动画的类型（加一个采样器）—— 最常见的路径

1. **建文件** `TransitionSystem/Samplers/XxxSampler.cs`，命名空间 `VeloxDev.Adapters.NativeSamplers`，实现 `ISampler`。
   端点约定：`t == 0` / `t == 1` 原样交出调用方给的起点/终点**实例**（本家范式 `StringSampler.cs`，字符串有损，端点不能归一化）。
2. **登记**：`TransitionSystem/Interpolator.cs` 的静态构造里加一行 `RegisterInterpolator(typeof(X), new XxxSampler());`。**不登记 = 永不运行**。
3. **补手写重载**（这家独有的一步）：若新类型要能被用户声明出来，在 `TransitionSystem/Transition.cs` 的 `Property` 重载表里加一个 —— 这张表是手写的，没有泛型兜底。只加采样器不加重载的后果是「写不出来」。已知缺口见 `memory/modules/TransitionSystem/adapters/razor.md` §二·3。
4. **补验证条目**：`Src/Test/AutoTest/Samplers/RazorEntries.cs` 里加一个带目标属性的私有 `Target` 类、一条 `EntryFactory.Create<XxxSampler, Target, T>(...)`、放进 `All`。判定是反射所有 `VeloxDev.*` 程序集里的 `ISampler` 再与 `SamplerRegistry.Entries` 求差（`Samplers/SamplerCoverageTests.cs` 的 `EveryShippedSampler_IsAccountedFor`），而 `VeloxDev.Razor` 必须在 `ExpectedAdapterAssemblies` 名单里且被实际加载（`EveryAdapterAssembly_IsLoadedSoItsSamplersAreCounted`）。
5. **同步** `memory/modules/TransitionSystem/adapters/razor.md` 的清单。

> 判断「我登记对了没」：`RegisterInterpolator` 什么也不告诉你，`TryGetInterpolator` 才告诉你。没有「列出全部登记项」的公开 API。

### B. 加一个视图行为 / 视图角色（这家独有的路径）

1. **建一对文件** `WorkflowSystem/AttachedBehaviors/Xxx.razor` + `Xxx.razor.cs`；`.razor` **第一行**必须是 `@namespace VeloxDev.WorkflowSystem.AttachedBehaviors`（七家共用的同一份命名空间；换它 = 宿主找不到、且不报错）。
2. **类声明**：`public partial class Xxx : ComponentBase, IAsyncDisposable`，`[Inject] private IJSRuntime JS { get; set; }`。
3. **参数**：`[Parameter]`，按七角色的契约成员一一对应（契约清单在 `WorkflowSystem/extension.md` §3.9）。对外参数给默认值 —— 反面案例：`WorkflowMinimapOverlay.ScrollViewerId` 没有默认值，忘了传的表现是「组件还在、只是永远不动」。
4. **初始化**：`OnAfterRenderAsync(bool firstRender)` 里过闸门 → `await ResolveModuleAsync()`（等表面级共享 `WorkflowJsModuleHandle.Ready`；表面未启用或导入失败时回退自己的导入）→ `InvokeAsync<IJSObjectReference>("init*", element, DotNetObjectReference.Create(this))` → 存句柄。`IsEnabled` 组件用 `firstRender && IsEnabled`，`WorkflowMinimapOverlay` 用 `firstRender && !string.IsNullOrWhiteSpace(ScrollViewerId)`。`firstRender` 是闸门：组件若第一帧被 `@if` 挡住，之后再出现也不会初始化。
5. **每元素状态**：放组件实例字段。不要写 `static Dictionary<...>` 存状态 —— Blazor Server 一个进程多个 circuit，static 是跨用户共享的。跨组件共享用 `CascadingValue`（本家的范式是 `SurfaceViewportFeed`、表面自身与 `WorkflowJsModuleHandle`）。
6. **释放**：`DisposeAsync` 里逐项 `try/catch` + `await _handle.InvokeVoidAsync("dispose")` → `_handle.DisposeAsync()`；只有 fallback 拥有模块的组件才 `_module.DisposeAsync()`（共享模块由 `WorkflowSurfaceBehavior` 释放）。模型/`SurfaceViewportFeed` 的订阅与延时回调按既有形状收尾（见 `architecture.md` §六·7）；不要假设全模块都有统一的 `_disposed` 标记。
7. **JS 侧**：新的注册表/状态一律以滚动器 id 为键，别用常量键；`init*` 要返回一个带 `dispose` 的句柄对象。
8. **联动**见 §四·2。

### C. 改 JS 契约（加一个跨端入口或参数）

1. 在 IIFE 里加函数；**要给 C# 用的，在底部 `export const` 区补一行** —— C# 是通过 ES 模块导入的，导出漏了 C# 调不到。给宿主 DOM 用的则挂 `window`（两个 `window.*` 工具函数就是这种）。
2. **参数形状**：跨端数组用 `string[][]`（既有形状：`OnSlotLayoutBatch` 与 `applyZoomSurface` 的 `nodeGeometry`），数字在 C# 侧用 `"0.###"` + `InvariantCulture` 格式化。写 CSS/SVG 的 `double` 必须不变文化，解析侧同样。
3. **问一句「这个长度是谁在权威维护」**：涉及边缘预留/宿主尺寸的，按 §二·5 传有效长度。
4. **若它参与缩放**：必须落在 `applyZoomSurface` 的同一个同步块里，并把结果写进 `surfaceZoomState` 的戳（否则会被 250ms 尾窗之外的一次迟到渲染盖回去）。改完自查 `architecture.md` §2.4 的顺序。
5. **同步文档**：`architecture.md` §2.3 的四张表（JS→.NET 载荷、.NET→JS 载荷、两侧的 DOM 钩子）—— 那是契约清单。

### D. 加一个网格装饰器 / 小地图实现

在组件里实现 `IWorkflowGridDecorator`（`ScrollOffsetX/Y`、`ContentOffsetX/Y`、只读 `RulerBand`）或 `IWorkflowMinimapOverlay`（额外 `ViewportWidth/Height`、`WorkflowTree`、`IsMinimapVisible`），然后作为片段参数传进 surface（`WorkflowGridDecorator.razor.cs` 的 `ViewportFeed` 是廉价刷新通道）。
- 标尺避让由表面用自身 `RulerThickness` 调 `Tree.SetVirtualizeInset(left: …, top: …)`（`WorkflowSurfaceBehavior`）；装饰器的 `RulerBand` 返回自己的 `RulerThickness`。改标尺厚度要同时对齐表面的 `RulerThickness` 与装饰器。
- 小地图数学在 Core 的 `WorkflowSurfaceMath`（`MinimapFit` / `MinimapLocal` …）—— 别自己推。
- 现成实现的 `RulerBand` 返回 `0`（`WorkflowMinimapOverlay.RulerBand`），是「标尺避让在模板里做」的产物，不是漏写。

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
- [ ] `Src/Test/AutoTest/Samplers/RazorEntries.cs`：`Target` 属性 + 一条 `Entry` + 放进 `All`（漏了直接红）
- [ ] `memory/modules/TransitionSystem/adapters/razor.md`
- [ ] 这条类型在别家也该有时：各家 `Interpolator.cs` 各加一份 —— 各家清单不同，别按这家猜

### 4.2 加 / 换一个视图组件，或改 JS 契约

- [ ] `Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/` 的 `.razor` + `.razor.cs`
- [ ] `wwwroot/veloxdev.workflow.js`（`init*` / 函数 / 底部 `export const`）与 `wwwroot/veloxdev.workflow.css`
- [ ] `Src/Templates/VeloxDev.Razor.Templates/working/content/` 下各条目里对应的那个（`workflow-tree-view` / `-node-view` / `-slot-view` / `-link-view` / `-grid-decorator` / `-minimap-overlay` / `-template-selector`）
- [ ] **消费方要写的 DOM 钩子**：`.veloxdev-wf-node-card`、`.veloxdev-wf-slot-svg`、`data-veloxdev-link-id` / `-sender-slot` / `-receiver-slot`、`data-veloxdev-link-curve` 是模板/demo 提供的，适配器保证不了它们（见 `architecture.md` §2.3(c)）—— 模板改了这几处，深缩放的连线/卡片就会静默不跟手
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

1. **`SETTLE_TAIL_MS = 250`** 是「一轮 SignalR 往返 + 渲染」的量级估计：改小会漏掉迟到的 .NET 渲染（闪烁回来），改大会与用户的真实平移/拖拽抢。配套的 `pointerdown` 删戳（`initSurface` 的 `onUserPointerDown`）保证它不跟手势打架。
2. **设计宽 `260`**（`applyNodeGeometry` 与 `applyZoomGeometrySettle` 里的 `/ 260`）是「消费方卡片的设计宽」：改它要同时改模板 node-view 的定尺寸卡片，否则缩放因子按错误的分母算（模板侧的另一份 260 见 `memory/modules/Templates/adapters/razor.md` P7）。
3. **CSS 里那几处承重声明**（`architecture.md` §2.5）：宿主尺寸归 JS、内容层靠 `left/top` 平移、插槽盒贴字形。把 `.veloxdev-wf-canvas-host` 的 `width:0;height:0` 改成初值、或删掉 `line-height:0`，行为都会变。
4. **`GlobalUsings.cs` 三行与七家逐字相同** —— 它不是这家的差异点，改它等于改七家（且 `global using` 不随包传）。
5. **那几个零 C# 调用的导出**（`getCanvasTranslate` / `getViewportSize` / `scrollToRatio` / `scrollByDelta` / `ensureCanvasSize` / `measureMinimapArea`）：
   它们是 `window.veloxdevWorkflow` 的公开面（`scrollByDelta`、`measureMinimapArea` 在 JS 内部也用）；`Examples/` 下零命中，是留给宿主 JS 互操作的。`ensureCanvasSize` 的注释仍写着工作区缩放路径用它，实际缩放路径走 `applyZoomSurface`。
6. **`WorkflowMinimapOverlay.ViewportFill` 的适配器默认值改了不影响生成的项目**：
   模板写死 `transparent`（见 `Templates/adapters/razor.md` P4），要改观感得改模板那一行。
7. **`Interpolator` 静态构造里加错类型不会报错**，只会让某个类型静默走到「无采样器」路径（`decimal` 在本家有 `Property` 重载但没有采样器）。
8. **JS 与 .NET 的连线几何共用同一套规则**：`veloxdev.workflow.js` 的 `linkEndsFromSlotElements` / `portNormal` / `pullControl` 与 Core `LinkCurve.PortOutward` / `CurvePoints` / `LinkCurvePoints` 一致（端口沿所在边外法线出发，水平/竖直归一化比较）。改连线几何时两处都要动；Trimmed 走四点三次曲线，完整 demo 走 128 点折线。
9. **Blazor 的字符串组件参数必须写 `@`。** `Fill="NodeFill"` 传的是字面量 `"NodeFill"`，不是父组件的属性值；SVG 收到无效 fill 会按黑色画。`WorkflowMinimapOverlay.razor` 的 `Fill` / `RadiusCss` 就是这类；改组件参数时先看参数类型，`string` 且要传属性值就写 `@`。
10. **Razor 适配器的颜色默认值是 CSS，不是 XAML ARGB。** `#DC38BDF8` 在 CSS 里是另一种颜色（或无效）；模板的 `ToCss` 负责把符号的 `#AARRGGBB` 转成 `rgba()`，适配器自身的默认值也必须是 `rgba()`。
