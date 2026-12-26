# 适配器公共管线

Core 定义契约与泛型组合根，适配器只实现窄层 —— 与 [view-hosting.md](view-hosting.md) 的 ViewSource 同一形状。WinForms 的表面滚动是明确例外（见下）。

## 小地图

- Core：`Interfaces/WorkflowSystem/Surface/` 的 `IMinimapRenderer` / `IMinimapViewportHost` / `IMinimapInputHost` / `MinimapMetrics` / `SurfaceAvailableArea` / `MinimapDrawContext`；`WorkflowSystem/Minimap/MinimapPipelineCore` 负责订阅、缓存、去抖、映射、放置与拖拽状态。`MinimapDrawContext.SelectionBounds` / `MappedSelection` / `HasSelectionFrame` 由 `WorkflowSelection.For(tree)` 派生：选满 2 个节点时按 `SelectionFramePadding`（默认 12）取组选框 bounds 并映射/夹到小地图，选区变化走 `selectionDirty` 原地更新 context，不重建节点缓存。
- 适配器只给 renderer / viewport host / input host；组合根 `Src/Adapters/*/WorkflowSystem/ViewHosting/MinimapPipeline.cs` 六家同名，Razor 在 `WorkflowMinimapOverlay` 里直接组合。
- 适配器对外的 `WorkflowMinimapOverlay` / `IWorkflowMinimapOverlay` 与 `protected virtual DrawMinimap(context)` 保持同一套成员。
- 平台例外：Avalonia 捕获按 `IPointer` 逐实例；WinUI `ApplyScroll` 走 `TryRequestScroll`；MAUI 保留双 `GraphicsView` 与 Windows 指针仲裁；WinForms 用哨兵上限 + `1e9` 平移并走 `ViewportScrollRequested`；Razor 的 renderer 是 marker + 现有 fragment，指针包驱动 Core `PointerPressed/Moved/Released/CaptureLost`，`ApplyScroll` 调 `WorkflowSurfaceBehavior.ApplyMinimapScroll` 走表面帧路，视口块坐标由 C# 算好推 SVG 属性（JS 不反推映射）。
- 测试锚点：`MinimapPipelineTests`。

## 表面滚动 / 指标

- Core：`GUI/Surface/` 的 `SurfaceMetrics` / `ISurfaceMetricsSource` / `SurfaceWheelProfile` / `ISurfaceScrollHost` / `SurfaceScrollerCore` / `ISurfaceViewportRestoreHost` / `SurfaceViewportRestoreCore` / `SurfaceMetricsPush`。
- WPF / Avalonia / WinUI / Jalium / MAUI：metrics、滚动、导航与视口恢复全部经 Core；`ReadMetrics` 是平台的测量口。WinUI 用 `EffectiveScrollX/Y` 报告 committed offset；MAUI 用画布模型算逻辑上限、`ScrollToAsync` 落原生范围，pan/zoom 由适配器自己异步编排。
- **WinForms 例外**：`SurfaceMetrics`/`SurfaceMetricsPush` 已接入；`SurfaceScrollerCore` / `SurfaceViewportRestoreCore` **不用** —— 它是有符号 pan、无原生上限，Core 的 `[0,max]` 夹取与 `CanvasLayout` 扩展会改变越界手感；滚动/恢复在 `SurfaceScroller`。
- Razor：`SurfaceMetrics` / `PushViewport` / `SurfaceScrollerCore` / `SurfaceViewportRestoreCore` 都接；`RazorSurfaceScrollHost` 读模型 `ActualOffset` 与缓存视口，`RazorViewportRestoreHost` 把恢复目标折进帧路。DOM 事实（surface 尺寸、滚动条、标尺带）由 JS 报，可用区减法在 `SurfaceMetrics.Create`；`SurfaceMetricsPush.PushGrid` 供网格装饰器，`SurfaceViewportFeed` 同时广播 `SurfaceViewport` 与 `SurfaceMetrics` 给装饰器/小地图。
- 测试锚点：`SurfacePipelineTests`。

## 表面部件注册表

- Core：`GUI/Surface/WorkflowSurfacePart.cs` 的 `WorkflowSurfacePart`（ScrollViewer / Canvas / GridDecorator / MinimapOverlay / PointerPressSource）、`GUI/Surface/SurfacePartRegistry.cs` 的 `SurfacePartRegistry`、`GUI/Surface/SurfacePartBinding.Generic.cs` 的 `SurfacePartBinding<T>`。
- 注册表只存「当前是哪个部件」，按引用比较：同引用不通知，换件按 `(old,new)` 通知，`Clear` 对每个角色各发一次退订且幂等。`SurfacePartBinding<T>` 把一个角色绑到 attach/detach 上，换件**先退旧再进新**，Dispose 退当前值。
- 接入的六家是 Avalonia / WPF / Jalium / WinUI / MAUI / WinForms 的 `WorkflowSurfaceBehavior`（WinForms 是 `EnsureParts` 里的 `Set` + `BindParts`；其余是 `ResolveNamedControls`）。Canvas / GridDecorator 通常只取不订。`Detach` 一律走 `ReleaseParts`（先释放绑定、再 `Clear`）。换件回调里用到「旧那台」时，用绑定交回来的参数，不要读注册表（`Set` 已先写成新值）。
- Razor 不走注册表：它的部件是 `ElementReference` + `RenderFragment`，没有可订阅的宿主控件；滚动/帧/布局调度在表面与 Core，DOM 写入与测量在 JS。
- 线程：调用方负责在宿主 UI 线程上调用；实现内部不加锁。
- 测试锚点：`SurfacePartRegistryTests`。

## 槽位测量

- Core：`GUI/SlotLayout/` 的 `ISlotPartLocator` / `ISlotPart` / `ISlotMeasurementHost` / `SlotLayoutPipelineCore` / `SlotCenter` / `SlotCoordinateSpace` / `SlotLayoutConfiguration` / `SlotLayoutTrigger`。
- 七家都把测量编排交给 Core；坐标空间分 `CanvasLocal`（WinUI/MAUI/WinForms）与 `ScrollSpace`（WPF/Avalonia/Jalium），Razor 也用 `CanvasLocal`。
- 指纹只在完整的一趟记下（`found >= expected` 且无「可见但未测量」的部件）；容器未实例化的那一趟重试。认证规则见 [scheduling.md](scheduling.md) §二。
- 指纹插槽计数在各家的数法见 [scheduling.md](scheduling.md) §三/§四。
- Razor 的 locator 是缓存的同步壳；DOM 遍历由 `initSlotLayout` 驱动，批次带 `epoch/frameId/requestId` 回传 `OnSlotMeasurementBatch`，Core 负责 0.01 容差、NaN 首写、图层保留与 stamp 认证。
- `WorkflowSurfaceFrameBuilder.BuildLink` / `BuildLinks` 的 `slotScaleSelector` + `currentScale` 按端点各自的实测折叠缩放预测 `slot.Anchor`（锚点 × 实测缩放 ÷ 当前缩放）；无记录端点退回 `scaleFactor`。`SlotAnchorFromCanvasLocal` 写入的锚点始终是量取时尺度的画布局部坐标。
- 测试锚点：`SlotLayoutPipelineCoreTests`。

## 未决

- 手势状态机（平移/缩放/捕获/焦点）没有抽 Core，按适配器各自实现。
- WinForms 的表面滚动/恢复留在适配器；Razor 的平移/缩放/滚轮决策走 Core，输入捕获与 DOM 写入在 JS。
