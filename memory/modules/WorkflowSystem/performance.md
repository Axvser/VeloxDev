# 性能不变量与热路径

> 池、布局、小地图、表面刷新、typed/pointer 的性能约束。

## 池

- `ViewPoolCore.Dispose()` 必须经 `IViewContainer.Destroy` 销毁 active 与 `pools` 里的视图；直接 `pools.Clear()` 会把隐藏视图留在宿主画布上（各家的 `Detach` 是空实现）。回归测试：`ViewPoolTests.DisposeDestroysActiveAndRecycledViews`。
- `ViewPoolOptions.MaxRecycledViewsPerType` 默认 256；0 表示不限。全量可见后回收池最多保留 256/类型，其余视图经 `Destroy` 释放。
- 2000 视图回原点再重进：上限 0 保留约 8 MB 堆、零重建；256 保留约 1.6 MB、重建 1744 个；512 保留约 2.6 MB、重建 1488 个。
- `IViewLinkLayerRenderMode.RendersOnCollectionChange=false` 让池跳过每次集合变更的 `RenderLinks` 全量扫描；MAUI 的 overlay 用它。
- `IViewPoolPolicy.MaxActiveViews` 默认 0（不限）；cap 只推迟物化，`VisibleItems` 永不截断；移除会重新排批，pending 受可见集约束。

## 布局

- `SlotLayoutPipelineCore` 用缓存的 `Func<bool>` 把 `expected` 传进批次，每节点每趟布局零闭包分配；指纹抑制路径零分配。
- `WorkflowLayoutBatch.PendingEntry` 直接保存 `Action` 或 `Func<bool>`，不把 `Action` 包成 `Func<bool>` 闭包。
- 生成器为每个 tracked collection 属性缓存 `NotifyCollectionChangedEventHandler`；`Node.Slots` 读取不分配（`GeneratedCollectionSubscriptionTests`）。
- `ISlotPartGenerationLocator` 让 `RequestMeasure(Layout)` 先用 `(children-generation, slot-signature)` 复用 control identity；`WorkflowCanvasArrangeHook` 让 WinUI coordinate host 每 pass 只订阅一次。

## 小地图

- 只有节点几何、指标或树变化才 `Invalidate()`；滚动偏移与视口尺寸用 `InvalidateViewport()`，选区成员或选中节点几何变化用 `selectionDirty` 原地改写同一个 `MinimapDrawContext`（`ApplySelection`），不重建节点缓存；三路径共享上下文，热路径每帧零分配。
- 单个节点的 `Anchor`/`Size` 变化用 `InvalidateNode(node)`：只重算该节点的缓存项；内容包围盒变了才退化完整重建。回归测试：`MinimapPipelineTests.SingleNodeChangeUpdatesOneEntryWithoutRebuildingTheContext`。
- 适配器把 `ScrollOffsetX/Y`、`ContentOffsetX/Y`、`ViewportWidth/Height` 路由到 `InvalidateViewport()`；节点属性变化走 `InvalidateNode`，不整张 `Invalidate()`。
- `InvalidateNode`/`InvalidateViewport` 就地改写映射数组；按 `MappedNodes` 列表引用缓存图层的适配器改用几何指纹（WPF/WinUI 这样做）。
- Razor 的 `MinimapNodeLayer` 按 node id 在挂载/层重建或 `Fill`/`RadiusCss` 变化时渲染，位置走 `setMinimapNodeRect`/`applyMinimapNodeRects`；不在 16 ms throttle 里 foreach `MappedNodes`。
- 小地图拖拽的预取并集在按下时建立，松手/捕获丢失/换树/释放时清除；`PointerPressed` 捕获失败立即 `EndPrefetch` 且不进入 `dragging`，`EndPrefetch` 以最后一次落点视口为清除基准（不依赖可能延迟提交的滚动偏移），落点等于当前视口不建立并集预取。回归：`MinimapPipelineTests.PointerPressCaptureFailureClearsPrefetchTargetAndDoesNotStartDrag`、`PointerReleaseClearsPrefetchAgainstTheAppliedTargetWhenScrollOffsetLags`。

## 表面刷新

- 除 Razor 外的六家 `WorkflowSurfaceBehavior.Refresh` 跑在滚动 tick 上：缓存具名部件、复用 Transform/restore host/回调、偏移未变就早退（Razor 见下）。
- headed pipeline 只驱动 `ViewPool`，不挂 surface / minimap / overlay；这些路径用专门 probe 测，不能拿 pipeline 数字判断。

## 过渡 / 输入

- `ITypedTransitionProperty` 可选；值 sampler 用 `WriteTyped(ref working, target, value)`，缺失时回退装箱。`working` 已被 sampler 用作 scratch 的（Brush/Transform/BoxShadows/Shadow/Matrix/Projection）不能传给它。
- `PointerEventPool.Rent*` + `PointerEventArgs.Snapshot()` 是指针 args 的生命周期契约；handle flags 在 rent 时清；`Offset` 不池化（`MoveCommand` 异步捕获）。
- `KeyEventPool` + `KeyEventArgs.Snapshot()` 是键盘侧同类契约；`StandardMove(dx,dy)` 用一份共享 `NodeMoveEventArgs`；隐藏的 `VirtualLink` 下 `StandardSetPointer` 不写状态。
- `IDoubleSampleable` 让全 double 结构走 typed lane；其它结构仍走 `object?[]` 装箱。
- `LinkHitIndex` 对可见 link 建 AABB 网格；命中仍按原曲线、遮挡与最上层规则。
- 共享 Demo 的 `NodeToolboxViewModel`（拖入预览）与 `NodeSelectionViewModel`（Alt 框选、选择组拖动）按约 60Hz 合并指针更新，松手刷新最后位置；逐 `PointerMoved` 改模型会每帧触发整体布局与整面重绘（WinForms Full Demo 单次约 35ms），高频指针下积压卡顿。
- WinForms Demo 的 `NodeSelectionOverlay` 把选框/分组框画在 `PART_Canvas` 局部坐标里，缩放小于 100% 时坐标可落到 overlay `Bounds` 之外；必须用 `_drawnBounds` 记录已画矩形并 `InvalidateVisual(old ∪ new)`，否则旧选框笔画不会被清掉，显示成叠在一起的「异形」。

## Core 管线基准与分配边界

- 基准入口：`Src/Test/Performance/Benchmarks/VeloxDev.Core.Pipeline.Benchmarks`（Debug + `-p:Optimize=true` 直接跑 exe，输出时间/`B/op`/Gen0-2 的 `pipeline-<tag>.md|json`）；场景覆盖虚拟化、面帧与路径格式化、LinkCurve、链接命中、WASM 同步与建帧。
- `WorkflowLinkPathFormatter` 用每线程字符缓冲 + `TryFormat`（旧 TFM 走 `ToString`），每条路径只分配最终字符串；`WorkflowSurfaceFrameBuilder.BuildLink` 不经 `LinkCurvePoints` 数组、不为 polyline 建临时 `LinkCurve`；`BuildNodes/BuildLinks` 预分配结果容量。
- `VirtualizationPrefetchState` 的快照是值类型 + 锁，不分配对象；`Virtualize.Steady`、`LinkHitTest.Visible`、`Surface.ScrollerWheel` 稳态 `0 B/op`。平移/小地图请求的剩余分配来自 BCL `ObservableCollection` 变更事件参数（可见集每个进出项一份），不在 Core 查询路径上。
- `WebSurfaceSession.Apply` 复用列表/集合、跳过未变布局与槽位/链接/可见集重建，节点/槽位几何原地写回；`WebLinkHelper.Curve` 在命中时按端点/节点几何/缩放惰性计算并缓存；`BuildFrame` 的节点与连线几何按同一键缓存，未变项复用对象与字符串。32 节点 / 31 连线同步（含单节点拖动）`0 B/op`，未变整帧 `800 B/op`（列表 + `WorkflowSurfaceFrame`），单节点拖动建帧 `9,908 B/op`（两条受影响连线的新几何与 SVG 字符串）。
- 实测（16 逻辑核，Debug+Optimize）：`Frame.BuildLinks`（64 线）1,575,704 → 246,520 B/op、2.67 ms/call；`Frame.BuildLink` 23,216 → 3,272 B/op；`Formatter.PolylinePath`（128 点）25,736 → 4,144 B/op；`Frame.BuildNodes`（65 节点）6,904 → 5,288 B/op。余下的大头是输出对象与每条线的两条最终 SVG 路径字符串（128 点 polyline 本身约 4 KB），属于 API 返回值的理论底线；`Curve.BuildCubic` 仍为 3,224 B/op（三个采样数组 + `LinkCurve`）。

## Full Demo soak 观测

- 桌面 Full Demo 45s 真实输入 + `dotnet-counters`：GC 堆峰值 4.7–25.9 MB，GC 暂停 0.04–1.25 s/45s；WPF/Avalonia/WinForms/Jalium 私有字节在预热后持平或回落，MAUI 约 +20 MB 后趋平，无持续泄漏。空闲分配约 WPF 6.7 / Avalonia 3.0 / Jalium 5.0 / WinForms 0.2 MB/s；操作期约 WPF 20 / Avalonia 10 / Jalium 12 / WinForms 2.9 / WinUI 0.2 / MAUI 6.5 MB/s。WPF/Avalonia/Jalium 的主要空闲分配来自平台保留绘制 30fps 连线流光（关闭流光绘制后 WPF 约减半），不是 Core/虚拟化路径。
- TS Full / Blazor Full CDP 60s 约 650 次真实输入：真实 DOM 节点分别稳定在 ~557 / ~1750；TS JS heap 2.6–4.9 MB、私有字节 326–405 MB；Blazor JS heap 3–16 MB 锯齿、堆总量 ~33 MB、私有字节 300–386 MB；无持续泄漏。

## 适配器特有点

- WinForms：`WorkflowSlotLayoutBehavior` 的 `LayoutUpdated` 订阅必须随视图 dispose（`IVisualHostBehavior`）；相机复用 `Matrix`，world bounds 缓存后按 `Anchor`/`Size` O(1) 扩展；hover 用 realized-link registry + 编译属性访问；BrushSampler 用两只 owned brush 交替；`WorkflowEvents` 只挂有 sink 的视图且随 dispose 释放；HUD 用六条固定缓冲，只重写输入变化的行。
- MAUI：连线 overlay 按 link 端点缓存 `LinkCurve`；`ViewLinkLayer` 实现 `IViewLinkLayerRenderMode`；`UIThreadInspector` 的 `IsAlive` memo 哨兵必须是 `-AliveCacheMilliseconds`（`long.MinValue` 会让首读溢出并永远返回 false，静默丢弃所有过渡帧）；Win2D 侧缓存 `PathF`/`CanvasGeometry` 并把 `StrokeLineCap`/dash 提出 per-link 循环。
- Razor：`WorkflowSurfaceBehavior.ShouldRender` 只在结构变化时渲染；节点 `Anchor` 由帧/JS 处理，`Size` 走 `setNodeSize`；缩放帧由 `WorkflowSurfaceFrameBuilder` 组全部节点与连线一次下发；minimap 节点层由 `MinimapNodeLayer` 渲染、JS 更新属性，滚动只刷新视口块。
- Jalium：link view 复用 `Point[]`/`PathGeometry`/brush/pen；`ContextMenu.Closed` 每个菜单只订一次；`s_owners` 在 detach 时移除；pointer 路由复用 handle/anchor 并使用池化 args；`Modifiers()` 用按位测试；zoom 的 `SyncNow` 对跟踪 `Node.Size` 的模板走 stamp 检查。池化回收的 `ItemsSource` 释放与批次宿主的弱引用见 `adapters/jalium.md` 坑 5。
- WPF：渐变 brush 的 `RenderTargetBitmap`/`ImageBrush` 按 sampler 复用；minimap 节点层用几何指纹而不是 `MappedNodes` 引用。
- Avalonia：`BoxShadowsSampler` 按属性复用 List；祖先遍历用 `GetVisualParent()` 循环；指针路由用池化 args；`Modifiers()` 用按位测试而不是 `Enum.HasFlag`。
- WinUI：`ViewChanged` 中间 tick 走轻路径；`ViewLayoutTracker` 复用 `DispatcherQueueHandler`；`WorkflowSlotLayoutBehavior` 的 `LayoutUpdated` 用 `ActualWidth/Height + Canvas.Left/Top` 廉价键门控；minimap 节点层用几何指纹。

## 运行时状态

- `RuntimeContext.RegisterOutput` 用 `_outputs` 的成员关系判首次登记：首次只追加 `_completed`，重定向/重试重登记才 `RemoveAll`；每节点扫描 `_completed` 会让 10 万节点链约 0.5 s 变成约 12 s（本机 16 逻辑核、Debug；`EngineCeilingTests` 钉住）。10 万次注册约 25 ms / 16.7 MB。
- `MaxRetainedLogs=0` 且无 `LogWriter` 时，`AppendLog` 只推进序号；观察者或检查点 store 为空时走非 async 快路径；没有检查点 store/恢复时不构建整图键表。10 万节点链约 0.5 s，2000 节点每节点约 756 B（探针图，含记录）。
- `RuntimeContext.CheckpointInterval` 默认 1（每节点保存）。`Snapshot` 用 `CheckpointKeys` 做 O(1) 键查找，并缓存 shape/types；没有索引时每份快照按节点线性扫描，1500 节点 N=1 约 98 ms（内存 store，本机），N=100 约 3 ms；文件 store 另有每写一次 fsync。
- `FileCheckpointStore` 的保存/读取都走流：10k 条目写约 37 B/entry、读约 415 B/entry。`offloadWrites: true` 用 store 自有的池化缓冲，稳态同样约 37 B/entry，但写盘与 fsync 在线程池。

## 计时

- `TickManager` 有弱注册路径（`[Tick(Weak = true)]` 生成入口 / 内部 `RegisterBehaviourWeak`）：渠道只留弱引用，死条目在下一次缓存重建时清掉。`TreeHelper` 用它；静态渠道不阻止丢弃的树被回收。回归测试：`WeakTickTests`。
- WinUI 2 000/3 000 全量可见：门控后 16–19 s / ~190 MB；未门控的同一场景 219 s / 2.7 GB。MAUI 2 000/3 000 在 4 GB free 下完成：full 7.24 s / 198.9 MB、Gen2 10、active 2 000 / visible 5 001。
- WinUI active cap 为 opt-in：cap 1 000 时 4.28–4.90 s / 71.9–72.3 MB；4000/6000 下 cap 2 000 时 11.12 s / 157 MB vs 不限 41.25 s / 415 MB。

## 未解

- `Anchor`/`Offset` 仍是类；`Offset` 不池化。
