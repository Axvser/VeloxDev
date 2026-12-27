# VeloxDev.Core.WebAssembly — 扩展

> 架构见同目录 `architecture.md`。本包只提供接口与组件基类，不提供模板/UI/具体交互；平台适配器（如 `VeloxDev.Razor`）和 TS 视图在它之上构建。

| 想扩展 | 官方做法 | 不要走的路 |
|---|---|---|
| 自定义 TS 节点/树/插槽/连线行为 | 继承 `TreeComponent`/`NodeComponent`/`SlotComponent`/`WorkflowLink`，覆写 `on<Prop>Changing/Changed`、`initializeWorkflowCore`、`createSlotComponent` 或自写 Helper 并 `setHelper` | 在构造器里直接改私有字段绕过 setter：不触发通知与钩子，Core/帧/视图都看不到 |
| 自定义节点数据流/边校验 | 继承 `NodeHelper` 覆写 `receiveAsync`/`broadcastAsync`/`reverseBroadcastAsync`，或 `TreeHelper` 覆写 `onCreateNode`/`onCreateLink`/`validateConnection`，监听 `tree.getHelper().connecting`/`connected`/`previewChanged`/`previewValidating`（`WorkflowEventHandle.preventDefault` 拒绝），通过 `setPreviewReceiver` 驱动候选预览 | 直接改 `tree.nodes/links` 集合绕过 helper：`linksMap`/targets/sources 不同步；直接改 `slot.channel` 而不走 `setChannelCommand`/helper：不会按 Core 规则清理已有连线与压入 undo |
| 自定义 tick 行为 | 继承 `WorkflowComponent` 覆写 `awake/start/update/lateUpdate/fixedUpdate/fixedBatch/exit`、`tickChannel`/`tickTargetFPS`/`tickWeak`/`tickOrder`/`tickThreadMode`/`tickFixedMode`，调用 `initializeTickable()`/`closeTickable()`；或 `TickManager.registerGeneratedBehaviour[Weak]`；宿主渲染帧用实现 `ITickFrameDriver` + `TickManager.setFrameDriver`，统计/帧预算走 `getStatistics`/`setFrameBudget`，固定步模式/跳过走 `setFixedUpdateMode`/`skipFixedSteps` | 在 update 里 `setTimeout` 自建循环：绕过 `handled`、`fixedInterpolationAlpha` 与频道帧参数语义；直接改 `FrameEventArgs` 字段试图调帧率；同一频道注册不同 `tickFixedMode` 的行为（第二个绑定冲突经 `console.error` 报告并保留原模式） |
| 自定义模板 | 继承 `NodeViewBase`/`SlotViewBase`/`LinkViewBase`/`OverlayViewBase` 或实现 `ViewTemplate`，注册到 `TemplateRegistry`；`SurfaceViewBase.applyFrame` 写 DOM | 在 `core` 里加具体 CSS/默认模板：包定位不允许 |
| 加后端命令/几何服务 | `WebAssemblyRuntime.RegisterCommand(name, handler)`，在 `WebAssemblySurfaceService` 复用 Core 数学（命中/连接/小地图/fork 规划参考现有 `surface.hitTest*`、`workflow.*`、`surface.minimap`），在 `Protocol/` 建请求/响应 DTO，TS 经 `WebAssemblyClient` 方法 + `SurfaceViewBase` 包装调用；需要代理同步的字段同时加进 `WebSlotDto/WebNodeDto/WebLinkDto` 与 `snapshotSurface` | 用 `JsonSerializer` 反射于浏览器热路径新增每帧大载荷：优先复用 `surface.sync` 缓存代理与增量帧；TS 模型跟后端各自实现一套连接规则：`workflow.connectionCheck` 只做 Core 判定查询，落边与清理走 TS `TreeHelper` 标准语义 |
| 自定义传输（非 Blazor/SignalR 宿主） | 实现 TS `WebAssemblyTransport`，用 `WebAssemblyClient.attach(transport)`；C# 侧把同一命令表挂到宿主桥 | 直接把页面全局 `DotNet` 写进模型层 |
| 新的计时/动画宿主 | 复用 `WebAssemblyCore.AttachAsync` / `AttachHeadless` 注册的 `BrowserFrameTimeSource`/`ITimerWaitScheduler`；`BrowserFrames.CreateFramePacer()` 交给 TransitionSystem | 自起 `requestAnimationFrame` 循环：与 C# 等待后端和可见性停喂分离 |

## 联动清单

- 改 TS 模型字段/钩子：同步 `Scripts/core/views.ts` 的 `snapshotSurface`、`Protocol/WebSurfaceSyncRequest.cs` DTO、`Model/` 代理字段与 C# 测试。
- 改协议帧字段：同步 `Scripts/core/bridge.ts` 类型、`WorkflowSurfaceFrame`（Core）与 `SurfaceViewBase.acceptFrame`。
- 改 `surface.*` / `workflow.*` / `selection.*` / `input.escape` / `input.overflow.reset` / `input.overflow.clear` / `input.overflow.expect` 命令：同步 `WebAssemblySurfaceService`、`WebAssemblyClient`、`SurfaceViewBase`、TS 测试（`model.test.mjs` 与浏览器 `runtime-e2e.mjs`）与 C# `SurfaceBackendTests`；`surface.sync` 必须保持节点引用并增量对齐集合，新增会被 Core 判定读取的插槽/节点字段要加入 `snapshotSurface` 与 DTO；`WebLinkHelper` 曲线与 `VisibleItems` 由 `WebSurfaceSession.Apply` 刷新。
- 版本号与 `VeloxDev.Core` 相同、同轮提升与发布（`version-management-specifications.md` §三），不是适配器独立三位数。
