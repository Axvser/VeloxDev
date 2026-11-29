# 性能不变量与热路径

> 池、布局、小地图、表面刷新、typed/pointer 的性能约束；改这些路径之前先读。

## 池

- `ViewPoolCore.Dispose()` 必须经 `IViewContainer.Destroy` 销毁 active 与 `pools` 里的视图；直接 `pools.Clear()` 会把隐藏视图留在宿主画布上（五家的 `Detach` 是空实现）。回归测试：`ViewPoolTests.DisposeDestroysActiveAndRecycledViews`。
- `ViewPoolOptions.MaxRecycledViewsPerType` 默认 256；0 表示不限。全量可见后回收池最多保留 256/类型，其余视图经 `Destroy` 释放。
- 2000 视图回原点再重进：上限 0 保留约 8 MB 堆、零重建；256 保留约 1.6 MB、重建 1744 个；512 保留约 2.6 MB、重建 1488 个。256 是保留堆与重建次数的折中。
- `IViewLinkLayerRenderMode.RendersOnCollectionChange=false` 让池跳过每次集合变更的 `RenderLinks` 全量扫描；MAUI 的 overlay 用它。

## 布局

- `SlotLayoutPipelineCore` 用缓存的 `Func<bool>` 把 `expected` 传进批次；不要改回每个节点每趟布局新建闭包。指纹抑制路径 256 B → 160 B。
- `WorkflowLayoutBatch.PendingEntry` 直接保存 `Action` 或 `Func<bool>`；不要再把 `Action` 包成 `Func<bool>` 闭包。
- `Node.Slots` 的生成 getter 每次读都经 `ObservableCollectionTracker.EnsureSubscribed` 新建一个方法组委托（160 B/次）；`RequestMeasure(Layout)` 的 160 B 主要来自它，不是批次包装。

## 小地图

- 只有节点几何、指标或树变化才 `Invalidate()`；滚动偏移与视口尺寸用 `InvalidateViewport()`，就地改写同一个 `MinimapDrawContext`（每帧零分配）。60 帧刷新 13 920 B → 0。
- 单个节点的 `Anchor`/`Size` 变化用 `InvalidateNode(node)`：只重算该节点的缓存项；内容包围盒变了才退化完整重建。回归测试：`MinimapPipelineTests.SingleNodeChangeUpdatesOneEntryWithoutRebuildingTheContext`。
- 适配器把 `ScrollOffsetX/Y`、`ContentOffsetX/Y`、`ViewportWidth/Height` 路由到 `InvalidateViewport()`；节点属性变化走 `InvalidateNode`，不要整张 `Invalidate()`。
- `InvalidateNode`/`InvalidateViewport` 就地改写映射数组；按 `MappedNodes` 列表引用缓存图层的适配器必须改用几何指纹（WPF/WinUI 这样做）。

## 表面刷新

- 五家的 `WorkflowSurfaceBehavior.Refresh` 跑在滚动 tick 上：缓存具名部件、复用 Transform/restore host/回调、偏移未变就早退。实测见 `results/after/*`。
- headed pipeline 只驱动 `ViewPool`，不挂 surface / minimap / overlay；这些路径用专门 probe 测，不能拿 pipeline 数字判断。

## 过渡 / 输入

- `ITypedTransitionProperty` 可选；值 sampler 用 `WriteTyped(ref working, target, value)`，缺失时回退装箱。`working` 已被 sampler 用作 scratch 的（Brush/Transform/BoxShadows/Shadow/Matrix/Projection）不能传给它。
- `PointerEventPool.Rent*` + `PointerEventArgs.Snapshot()` 是指针 args 的生命周期契约；handle flags 在 rent 时清；`Offset` 不池化（`MoveCommand` 异步捕获）。键盘 args 没有池，KeyDown/KeyUp 仍每次分配 handle。

## 适配器特有点

- WinForms：`WorkflowSlotLayoutBehavior` 的 `LayoutUpdated` 订阅必须随视图 dispose（`IVisualHostBehavior`）；相机复用 `Matrix`，world bounds 缓存后按 `Anchor`/`Size` O(1) 扩展；hover 用 realized-link registry + 编译属性访问；BrushSampler 用两只 owned brush 交替；`WorkflowEvents` 只挂有 sink 的视图且随 dispose 释放；HUD 行字符串按输入缓存。
- MAUI：连线 overlay 按 link 端点缓存 `LinkCurve`；`ViewLinkLayer` 实现 `IViewLinkLayerRenderMode`；`UIThreadInspector` 的 `IsAlive` memo 哨兵必须是 `-AliveCacheMilliseconds`（`long.MinValue` 会让首读溢出并永远返回 false，静默丢弃所有过渡帧）。
- Razor：`WorkflowSurfaceBehavior.ShouldRender` 只在结构变化时渲染；节点 `Anchor` 由 JS 处理；`Size` 走 `setNodeSize`，不请求 surface 渲染；`NodeZoomGeometry` 用可见节点并发投影，投影为空才回退全树。
- Jalium：link view 复用 `Point[]`/`PathGeometry`/brush/pen；`ContextMenu.Closed` 每个菜单只订一次；`s_owners` 在 detach 时移除；pointer 路由复用 handle/anchor 并使用池化 args；zoom 的 `SyncNow` 对跟踪 `Node.Size` 的模板走 stamp 检查。
- WPF：渐变 brush 的 `RenderTargetBitmap`/`ImageBrush` 按 sampler 复用；minimap 节点层用几何指纹而不是 `MappedNodes` 引用。
- Avalonia：`BoxShadowsSampler` 按属性复用 List；祖先遍历用 `GetVisualParent()` 循环；指针路由用池化 args。
- WinUI：`ViewChanged` 中间 tick 走轻路径；`ViewLayoutTracker` 复用 `DispatcherQueueHandler`；`WorkflowSlotLayoutBehavior` 的 `LayoutUpdated` 用 `ActualWidth/Height + Canvas.Left/Top` 廉价键门控；minimap 节点层用几何指纹。

## 计时

- `TickManager` 有弱注册路径 `RegisterBehaviourWeak` / `[Tickable(Weak = true)]`：渠道只留弱引用，死条目在下一次缓存重建时清掉。`TreeHelper` 用它；静态渠道不阻止丢弃的树被回收。回归测试：`WeakTickableTests`。
- WinUI 2 000/3 000 全量可见：门控后 16–19 s / ~190 MB；未门控的同一场景 219 s / 2.7 GB。MAUI 2 000/3 000 在本机于 CoreMessagingXP 崩溃；500/750 可用。

## 未解

- `Anchor`/`Offset` 仍是类；`Offset` 不池化。
- `StructAssembler`/`CaptureProperty` 仍按 `object?[]` 存储，每个成员一次装箱。
- `dotnet test` 的 vstest testhost 在本机因父进程句柄 `Win32Exception (5)` 中止；用直接/STA runner。
