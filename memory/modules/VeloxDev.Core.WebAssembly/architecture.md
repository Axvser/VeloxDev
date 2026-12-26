# VeloxDev.Core.WebAssembly — 架构

> 代码：`Src/Core/VeloxDev.Core.WebAssembly/`。这是 **Core 的浏览器/WASM 基座包**（不是适配器，不进七家适配器矩阵）：
> 提供 TS 对象模型、组件基类、C#↔TS 桥、浏览器帧时钟与 Core 几何后端；`VeloxDev.Razor` 和任何 TS 宿主依赖它。
> 平台无关的模型/几何/时间轴仍在 `VeloxDev.Core`。

---

## 一、边界

| 层 | 内容 |
|---|---|
| TS 模型 (`Scripts/core/workflow.ts`) | 取代 C# 源生成开发模型：`WorkflowComponent` / `TreeComponent` / `NodeComponent` / `SlotComponent` / `WorkflowLink` 的 OOP 继承与 `on<Prop>Changing/Changed`、`initializeWorkflowCore`、`initializeTickable/closeTickable`、`awake/start/update/lateUpdate/fixedUpdate` 钩子；`*.createXxxCommand` 懒建 `VeloxCommand`；`TreeHelper`/`NodeHelper`/`SlotHelper`/`LinkHelper` 按 Core StandardEx 语义实现连接能力检查、`ConnectionPreviewState` 预览状态、`previewChanged`/`previewValidating`/`connecting`/`connected` 事件顺序、同向/单端清理、`slot.channel` 变更清理、`updateState` 保留预览位、节点/插槽/连线删除与 undo/redo（`submit` 立即执行 redo）、`NodeGroup` 与 `NodeMoveGesture` |
| TS 值/事件/命令 | `geometry.ts`（Anchor/Size/Offset/Scale/Viewport/CanvasLayout，Collapse/Expand 与 Core 同式）；`events.ts`（ObservableObject 通知顺序 = 事件→通用钩子→具体 `on<Prop>Changing`→赋值→具体 Changed→通用钩子→事件；copy-on-write emitter 空监听零分配）；`commands.ts`（队列化 VeloxCommand：semaphore 排队不丢弃、Lock/Unlock、Interrupt/Clear、Created→Started→Completed/Canceled/Failed→Exited/Enqueued/Dequeued） |
| TS 视图基类 (`views.ts`) | `ViewComponent` 生命周期 `initialize→onInitialized→setParameters/onParametersSet→requestRender/render/onAfterRender→dispose`；`DomComponent`/`NodeViewBase`/`SlotViewBase`/`LinkViewBase`/`OverlayViewBase`、`TemplateRegistry`；`loadViewTemplate(htmlUrl, cssUrl?)` 用 fetch 取 HTML 片段（移除开发服务器注入的 `<script>`）并 `ensureStyleSheet` 按 href 去重挂载样式；`SurfaceViewBase` 经 `WebAssemblyClient` 走 `surface.sync/frame/zoom/scroll/pan/center/arrange/overflow`、`surface.hitTestSlot/hitTestLink/minimapMap`（hit/link 命中先 sync，`minimapMap` 避开 demo 的 `minimap` 覆盖层属性）、`workflow.connectionCheck/groupBounds/forkPlan`、`selection.*`、`input.escape`、`input.overflow.reset`（`resetOverflowDrive` 只清平滑驱动）与 `input.overflow.clear`（`clearOverflowRequest` 停止 ticker 并清活动请求；`arrange` solve-only 写回 TS 锚点；选择/escape 委托 Core `WorkflowSelection`/`WorkflowInput`，overflow 走区域检测平滑驱动管道），`snapshotSurface` 把 TS 树折成后端载荷（节点/连线/插槽锚点、插槽 `channel`）；不含具体模板/CSS/交互 |
| TS 帧/桥 (`bridge.ts`, `tick.ts`) | `attachCore`/`dispatchToTs`（C# 事件入口）、`startFrameLoop`/`stopFrameLoop`（C# `BrowserFrameDriver` 调用）、共享 rAF `scheduleFrame`/`cancelFrame`（零闭包 tick）；`WebAssemblyClient` + `DotNetTransport`/`InMemoryTransport`；`TickManager` 频道（Update/FixedUpdate 独立泵，`handled` 在同帧跳过后续 Update 与 LateUpdate） |
| C# 运行/后端 | `WebAssemblyCore.AttachAsync(IJSRuntime)` 导入 `_content/VeloxDev.Core.WebAssembly/veloxdev.webassembly.js` 并注册 `BrowserFrameTimeSource` + `ITimerWaitScheduler`；`BrowserFrameDriver/Pacer/TimerWait`、`BrowserFrames`（Razor 只调用 `BrowserFrames.CreateFramePacer()`）；`WebAssemblyRuntime` 以 `Invoke(command, payloadJson)` 分发命令，`OnBrowserFrame`/`OnVisibilityChanged` 进帧时钟；`WebAssemblySurfaceService` 维护 `surface.sync` 快照的 `WebTree/WebNode/WebSlot/WebLink` 代理模型（实现 Core `I*Component` 契约；sync 增量对齐 `Tree.Nodes`，不 `Clear`；插槽同步 `channel`；sync 末尾用 `VisibleItems` 发布全量节点/可见连线并由 `WebLinkHelper` 的 `ILinkHitTestable` 发布 `LinkCurve`），用 Core `WorkflowSurfaceFrameBuilder`/`SurfaceScrollerCore`/`WorkflowSurfaceMath` 回答 frame/zoom/scroll/pan/center，并暴露 `selection.state/set/add/remove/clear`、`input.escape`（预设已注册）、`input.overflow.reset`（只清平滑驱动）、`input.overflow.clear`（清请求并停 ticker）、`input.overflow.expect`（替换活动预期视口）、`surface.overflow`（`ReserveAwareScrollHost` 扣掉 `rulerReserve` 对齐 `ActualOffset`）、`surface.hitTestSlot`（`SlotHitTestEx`）、`surface.hitTestLink`（`LinkHitTestEx.HitTestVisibleLinks`）、`surface.minimap`（`WorkflowSurfaceMath.MinimapFit/MinimapLocal/MinimapViewportRect/MinimapToCanvasLocal/MinimapToScroll`，导航结果附带 `scrollX/Y` 加上 `rulerReserve`；选满 2 个节点时附带 `hasSelectionFrame` 与 canvas/小地图坐标的 `selection*` / `mappedSelection*`）、`workflow.connectionCheck`（`WorkflowTreeEx.StandardCheckConnection`）、`workflow.groupBounds`（`Tree.SelectGroup`/`NodeGroup.Bounds`）与 `workflow.forkPlan`（Core 节点选择/内部连线/平移量，不克隆宿主状态） |

## 二、关键不变量 / 语义

1. **C# 与 TS 双端缩放同式**：TS `NodeComponent.anchor/size` getter 用父 `layout.scale` 做 `Collapse`；`snapshotSurface` 回传世界坐标（`expand(scale)`），C# `WebNode` 用同一 `Collapse` 读折叠值；`surface.zoom` 返回 `slotAnchors` 预测（factor = measuredScale 或 previousScale / nextScale，`measuredScale` 记为新尺度）并同步更新 C# 代理。
2. **帧号/epoch**：`WorkflowSurfaceFrame.FrameId` 单调，JS/`SurfaceViewBase.acceptFrame` 拒绝 `epoch` 不符或不新于已应用帧的帧；后端 `WebSurfaceSession.ResolveFrameId` 对不大于当前内部帧号的请求分配新帧号，客户端接受帧时同步推进本地请求计数，因此 `surface.overflow` 事件帧不会把后续 `refresh` 几何帧挤掉。
3. **Hook 顺序**：TS setter 相等即返回（不触发任何通知）；不相等时依次 `raisePropertyChanging`（事件→通用 `onPropertyChanging`）→ 具体 `on<Prop>Changing` → 赋值 → 具体 Changed → `raisePropertyChanged`（通用→事件）。`notifyPropertyChanged` 只走通用钩子与事件（对应 C# `OnPropertyChanged(string)`）。
4. **命令**：生成模型里的 `XxxCommand` 在 TS 是只读 getter 懒建；`Execute`/`ExecuteAsync` 在 semaphore 满或 Lock 时入队而不是丢弃，事件顺序同 `VeloxCommand`；`clear()` 取消运行并拒绝队列，`interrupt()` 只取消运行。
5. **Tickable**：`WorkflowComponent.initializeTickable()` 按 `tickChannel`/`tickTargetFPS` 设 FPS 再注册；`invokeUpdate` 的 `FrameEventArgs` 与 `invokeLateUpdate` 共用，`handled=true` 跳过剩余行为与整个 LateUpdate；`invokeFixedUpdate` 每步新参数对象。
6. **桥协议**：TS→C# 统一 `Invoke(command, payloadJson)`，错误返回 `{error,message,detail}`，`DotNetTransport` 转 `WebAssemblyBridgeError`；C#→TS 统一 `dispatchToTs(eventName, payloadJson)`，`WebAssemblyClient.on` 订阅。`BrowserFrameDriver.SyncLoop` 只在有已武装等待项时调用 `startFrameLoop/stopFrameLoop`，与 C# 时钟共用一条 rAF 循环。
7. **几何后端**：`surface.sync` 增量更新代理并返回 `content/actual/offset/scale`；`surface.frame` 按 `includeNodes/includeLinks` 只带所需几何；`surface.scroll`/`pan` 用 `SurfaceScrollerCore` + `WheelProfile.FromPixels(120,120)`；`surface.zoom` 复刻 `OnWheelZoom` 的 ViewportCenter/WorldOrigin 分支、`EnsureNegativeCover`、`ClampScrollOffset`、槽位锚点预测。
8. **连接 / 命中 / 小地图共享 Core**：`WebSurfaceSession.Apply` 每次 sync 后把 `VisibleItems` 设为树节点 + 可见连线并清除未绘制连线的曲线；`WebLinkHelper` 实现 `ILinkHitTestable`，`LinkCurve.BuildLinkCubic` 与 frame 几何同源，命中半径默认取 `SlotHitTestEx.DefaultHitRadius`/`LinkHitTestEx.DefaultHitRadius`；`WebSlotDto.Channel` 把 TS 插槽通道带进代理，`workflow.connectionCheck` 的能力/同节点/连线规则由 Core 判定；`surface.minimap` 的视口左上角按 `scroll - rulerReserve - layout.ActualOffset` 计算，`x/y` 导航返回 `local + scroll` 并加回 `rulerReserve`，调用方仍自行按滚动范围钳制；`workflow.forkPlan` 只返回选中的节点 id、两端均在选中集内的连线 id、源界限与偏移，不复制组件类型/状态。
9. **选择 / Escape / 溢出共享 Core**：代理节点按 id 复用且节点集合不整表 `Clear`，`WorkflowSelection.For(Tree)` 的成员跨 `surface.sync` 保留；`selection.*` 命令按 TS 传回的 id 调用通道（未知/离树 id 忽略）；`input.escape` 调 `WorkflowInput.ApplyEscapePreset()` 并返回 action + 选择状态；`input.overflow.reset` 调 `WorkflowInput.ResetOverflowDrive()`（只清平滑驱动、不清活动请求），`input.overflow.clear` 调 `WorkflowInput.ClearOverflowRequest()`（清活动请求并停 ticker），`surface.dispose` 也先清该会话的 overflow 请求；`surface.overflow` 用请求里的 `scrollX/scrollY` 同步会话滚动、`ExpectedViewport` 与 `ReserveAwareScrollHost`（实现 `ISurfaceScrollHostRange`，最小偏移 `-rulerReserve`；并实现 `ISurfaceScrollHostOffsetGrid` 步长 1 对齐整数像素滚动）调 `RequestOverflow`（默认区域检测器按视口外溢出驱动，处理器平滑后由 Core FixedUpdate ticker 持续滚动），返回 layout/frame；ticker 经 `OverflowStepped` 让服务派发 `surface.overflow` 事件，JSExport 宿主没有 Blazor module 时 `DispatchEvent` 入队、`PollEvents()` 随 `OnBrowserFrame` 返回给 `host.ts` 再 `dispatchToTs`（`SurfaceViewBase` 订阅该事件应用帧），`input.overflow.expect` 调 `UpdateOverflowExpectedViewport` 并返回 `updated`；`SurfaceViewBase.onOverflowApplied` 在事件帧应用后回调，供宿主（组/节点拖动）按视口位移同步移动节点。

## 二点五、TS 模板 + demo

`Examples/Workflow/TypeScript/` 与 `Examples/Workflow/TypeScript Trimmed/` 是独立 npm/Vite 工程（`package.json`、`index.html`、`vite.config.js`、`src/`、无 csproj/Razor），视图一个角色一组三件套（`WorkflowTreeView` / `WorkflowNodeView` / `WorkflowSlotView` / `WorkflowLinkView` / `WorkflowMinimapOverlay` / `WorkflowGridDecorator` 各带 `.html` + `.css` + `.ts`，`WorkflowTemplateSelector` 只有 `.ts`）从 `@veloxdev/core-webassembly` 导入基类；DOM/CSS 标识统一用 `veloxdev-ts-*` 前缀、视图片段数据属性用 `data-veloxdev-*`（`data-veloxdev-node-id`/`slot-id`/`port-role`/`drag-handle`），SDK 导出类型避开 lib 全局名（`VeloxDisposable`、`VeloxEventHandler`）；`.ts` 模块顶层用 `loadViewTemplate` 取同级 HTML/CSS，`createElement()` 克隆片段；全局壳与主题样式仍在 `src/styles.css`，且 `styles.css` 先于视图模块导入以保证角色 CSS 后加载。SDK 作为本地 npm 包使用（`package.json` 标 `private`，入口指向 `dotnet build` 生成的 `wwwroot/veloxdev.webassembly.js`，`wasm/` 随包；`npm pack` 的 `prepack` 先跑构建，不发布到 npm registry）；非 Blazor 运行时由 Core.WebAssembly 自身构建：`Host/Program.cs`（`[JSExport]`，`WebAssemblyCore.AttachHeadless`）由 csproj 的 `BuildBrowserWasmRuntime` 目标在 `obj/…/wasm-host` 生成临时 WebAssembly 工程编译，输出到包内 `wasm/` 并复制到两个 demo 的 `public/wasm/`；`host.ts` 以 `attachExternalHost` 接上 transport 并驱动 rAF 帧循环。`Scripts/` 是包自己的 TS SDK 源码（入口 `Scripts/veloxdev.webassembly.ts`，包 tsconfig 为 target/module ES2020）；两个 demo 的 tsconfig 通过 `paths` 把 `@veloxdev/core-webassembly` 指到 `Scripts/veloxdev.webassembly.ts`，`package.json` 以 `file:../../../Src/Core/VeloxDev.Core.WebAssembly` 声明依赖。

## 三、性能/GC 约束

- `BrowserFrameDriver.OnFrame` 在无等待项时零分配（`WebAssemblyCore.Test` 的 `FrameDispatch_WithNoWaitingPacers_AllocatesNothing`）。
- TS `ObservableObject` 相等 setter / 无监听事件发射零分配；copy-on-write handler 数组不产生每帧分配；`ObjectPool` 复用；rAF tick 内部无闭包分配（`model.test.mjs` GC 用例在 `--expose-gc` 下断言）。
- `WebNode`/`WebSlot`/`WebLink` 代理在 `surface.sync` 中按 id 复用、节点集合增量移动/移除，不每帧重建也不整表 `Clear`。

## 四、入口

| 改什么 | 打开 |
|---|---|
| TS 模型/hook 语义 | `Scripts/core/workflow.ts`、`events.ts` |
| 命令语义 | `Scripts/core/commands.ts` |
| 帧/消息协议/类型 | `Scripts/core/bridge.ts` |
| 视图基类/表面宿主 | `Scripts/core/views.ts` |
| 后端命令/几何 | `WebAssemblyRuntime.cs`、`Surface/WebAssemblySurfaceService.cs`、`Surface/WebSurfaceSession.cs`、`Model/`（代理模型）、`Protocol/`（请求/响应 DTO） |
| 浏览器帧时钟 | `WebAssemblyCore.cs`、`WebAssemblyOptions.cs`、`Frames/`（`BrowserFrames`、`BrowserFrameDriver`、`BrowserFramePacer`、`BrowserFrameTimeSource`、`BrowserFrameClock`、`BrowserTimerWait`、`IBrowserFrameWait`） |


## TS demo 对齐与回归

- `Examples/Workflow/TypeScript/` 完整 demo 已对齐 Blazor 完整工作台：框架壳复用 Blazor full 的 `wf-*` 结构/类，画布/面板内部标识用 `veloxdev-ts-*`（顶栏 4 菜单 + 命令搜索、48px 活动栏 4 入口 + 底部属性/助手、272px 侧栏资源管理器/运行/MCP、348px 属性/AI 助手检查器、输出页、24px 状态栏）、40px 暗色网格 + 28px 标尺、右上 180×120 小地图、六行信息 HUD、动画流光连线与 18/14 模板插槽圆点、编译结构列表；交互包括顶栏文件/编辑/视图/运行/帮助菜单、活动栏+资源管理器/运行任务/执行输出、元素列表、属性/日志检查器、节点/多选拖拽、框选、空格/中键平移、滚轮/缩放、插槽拖线连接、节点/连线右键菜单、撤销重做、localStorage 保存加载、Fork、运行全部/选中、小地图切换、适配/缩放重置；节点选择经后端 `selection.*` 通道，单击空白保留、双击空白任意键取消、选中节点单击保留组选、Link 点击不改节点组选；帧 blocker（z-index 40）在非选中内容之上、选中节点/插槽（45/46）之下、帧边框（50）之下，`hitTestSlot` 仍按插槽矩形几何回退命中使选中节点 Slot 能落到帧下未选中 Slot；帧体双击清组选；Delete 对已选 Link 优先只删 Link，显式删除组走独立入口；Escape 先取消本地步骤再调 `input.escape` 清空组选；组/节点拖动经 `surface.overflow` 发越界信号。
- `Examples/Workflow/TypeScript Trimmed/` 对齐其它平台 Trimmed Demo：48px 顶栏、四象限样例树（负偏移 320/260、四个 260×180 白色模板卡片，含输入槽、输出槽与枚举标签）、40px 网格 + 28px 标尺、白色 2px 三次连线、右上 180×120 迷你地图（按 Core MinimapFit/节点并集映射，点击/拖动导航）、六行信息浮层；交互为拖动空白平移、滚轮平移、Ctrl+滚轮缩放、节点标题区（`[data-veloxdev-drag-handle]`）拖动节点、输出槽拖到输入槽建立连线、右键节点/连线删除、单击节点选中、双击空白与 Escape 清选；实际连线与虚拟连线预览位于 `.veloxdev-ts-content`（z-index:1）内、节点卡片之下，网格与标尺在内容层之下/之上对齐；槽位圆点随卡片按 `1/layout.scale` 缩放，画布 `user-select:none`。
- 真实浏览器回归测试在 `tests/e2e.mjs`（Chrome CDP，无第三方依赖；完整版覆盖选择/双击空白/Escape 两段/组拖动越界滚动，Trimmed 段覆盖四象限节点与槽位、节点拖动、输出槽→输入槽连线、右键删除与 Ctrl+滚轮缩放）；新后端命令与 overflow 事件时序由 `tests/runtime-e2e.mjs` + `tests/runtime-test.html` 在真实 WASM 运行时验证（hitTestSlot/hitTestLink、connectionCheck、groupBounds/forkPlan、minimapMap、sync→hit 顺序、overflow 命令响应先于排队事件且后续帧号/滚动单调递增）；不适用项（AI/MCP/Python/服务端执行）在 `Examples/Workflow/TypeScript/README.md` 差距表中标注。
