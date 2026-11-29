# 性能不变量与热路径

> 池、布局、小地图、表面刷新的性能约束；改这些路径之前先读。

## 池

- `ViewPoolCore.Dispose()` 必须经 `IViewContainer.Destroy` 销毁 active 与 `pools` 里的视图；直接 `pools.Clear()` 会把隐藏视图留在宿主画布上（五家的 `Detach` 是空实现）。回归测试：`ViewPoolTests.DisposeDestroysActiveAndRecycledViews`。
- `ViewPoolOptions.MaxRecycledViewsPerType` 默认 256；0 表示不限。全量可见后回收池最多保留 256/类型，其余视图经 `Destroy` 释放。
- `IViewLinkLayerRenderMode.RendersOnCollectionChange=false` 让池跳过每次集合变更的 `RenderLinks` 全量扫描；MAUI 的 overlay 用它。

## 布局

- `SlotLayoutPipelineCore` 用缓存的 `Func<bool>` 把 `expected` 传进批次；不要改回每个节点每趟布局新建闭包。指纹抑制路径实测 256 B → 160 B。
- `WorkflowLayoutBatch.PendingEntry` 直接保存 `Action` 或 `Func<bool>`；不要再把 `Action` 包成 `Func<bool>` 闭包。

## 小地图

- 只有节点几何、指标或树变化才 `Invalidate()`；滚动偏移与视口尺寸用 `InvalidateViewport()`，复用节点映射。60 帧刷新实测 20 120 B → 232 B。
- 适配器必须把 `ScrollOffsetX/Y`、`ContentOffsetX/Y`、`ViewportWidth/Height` 路由到 `InvalidateViewport()`。

## 表面刷新

- 五家的 `WorkflowSurfaceBehavior.Refresh` 跑在滚动 tick 上：缓存具名部件、复用 Transform/restore host/回调、偏移未变就早退。实测见 `results/after/*`。
- headed pipeline 只驱动 `ViewPool`，不挂 surface / minimap / overlay；这些路径要用专门 probe 测，不能拿 pipeline 数字判断。

## 适配器特有点

- WinForms：`WorkflowSlotLayoutBehavior` 的 `LayoutUpdated` 订阅必须随视图 dispose（`IVisualHostBehavior`）；相机复用 `Matrix`，world bounds 缓存后按 `Anchor`/`Size` O(1) 扩展。
- MAUI：连线 overlay 按 link 端点缓存 `LinkCurve`；`ViewLinkLayer` 实现 `IViewLinkLayerRenderMode`。
- Razor：`WorkflowSurfaceBehavior.ShouldRender` 只在结构变化时渲染；节点 `Anchor` 由 JS 处理；link 视图订阅端点。
- Jalium：link view 复用 `Point[]`/`PathGeometry`/brush/pen；`ContextMenu.Closed` 每个菜单只订一次；`s_owners` 在 detach 时移除。
- WPF：渐变 brush 的 `RenderTargetBitmap`/`ImageBrush` 按 sampler 复用。
- Avalonia：`BoxShadowsSampler` 按属性复用 List；指针路由复用 `WorkflowEventHandle`。
- WinUI：`ViewChanged` 中间 tick 走轻路径；`ViewLayoutTracker` 复用 `DispatcherQueueHandler`。

## 未解

- `ITransitionProperty.SetValue(object, object?)` 的值类型装箱，以及 `Anchor`/`Offset` 是类：需要 Core 公共 API 变更。
- `TreeHelper` 被静态 `TickManager` 持有；丢弃整棵树时不注销（新建树每棵约 +6.8 MB）。模型生命周期问题，未在本轮改。
- WinUI 2 000/3 000 全量可见能跑完，但仍是 219 s / 2.7 GB；MAUI/Razor/WinUI 的 headed host 仍不挂 surface/minimap/overlay。
