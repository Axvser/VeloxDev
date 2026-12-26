# 组选、Escape 与越界管道标准

> 用户口述、agent 落笔。约束**节点组选的唯一通道、退出时机、Escape 预设管道与越界信号管道**。
> 触发：新增或修改节点/连线选择、组选交互层、Agent 注意力聚焦、Escape 预设、菜单/手势取消、组选越界、自动扩展画布/自动滚动之前；向 TS 暴露选择/输入/溢出通道之前。

---

## 一、组选唯一通道

- 每棵树唯一一条组选通道：`WorkflowSelection.For(tree)`（`Src/Core/VeloxDev.Core/WorkflowSystem/Selection/WorkflowSelection.cs`，每树 CWT 运行时状态，不序列化）。一个 tree 只有这一条，不另建 Agent 通道或并行选中集合。
- 成员是**仍挂在树上的节点引用**。`Set` / `Add` 过滤未挂树节点与重复项；`Link` 不是成员。通道只回答「是不是组选态」：`IsActive = Count > 0`，**一个节点也是组选态**；「单选」由开发者自行定制。
- 组选框的**显示门槛是 ≥2**；选择态与命中/高亮不看数量。
- 通道自己维护成员资格，无需宿主逐处清选择：
  - `tree.Nodes.CollectionChanged` 的 `Remove`/`Replace` 剔除旧项；`Reset` 对账仍挂树节点；
  - `tree.Nodes` 属性替换 → 清空；`tree.Layout.Scale` 或选中节点 `Anchor`/`Size` 变化 → `BoundsChanged`；
  - 选中节点 `Parent` 离开本树、或 `INodeEvents.Deleted` → 剔除并触发 `MemberRemoved` / `Changed`；
  - 树替换/加载/重置：宿主对新树取通道即为空；旧树通道随树回收。
- 新增节点不自动加入组选。
- GUI 组选与 **Agent 注意力聚焦共用同一通道**：`WorkflowAgentSelection` 只保留 Agent 的 id/类型渲染，读写全部委托 `WorkflowSelection.For(tree)`；Agent 的 `SelectForAgent` 走通道 `Add`（并集），`DeselectForAgent` 走 `WorkflowSelection.RemoveFromAny`；通道的 `Set`/`Clear` 同时影响 GUI 与 Agent 视图（组选被取消/清空时 Agent 聚焦同时为空，Demo 的 Agent 高亮随通道事件重绘）。
- 组选退出时机：
  - 指针只在**画布空白区域双击**取消组选，不区分左右键；单击空白不清空；
  - 单击**未选中的节点/连线**不进入组选链路，走节点/连线自身行为；左键按已选中节点保持组选；右键选中节点/框内空白保持并开菜单；
  - Minimap / HUD / 滚动条 / 侧栏 / 切 tab 保持；
  - `Delete` 删除后清空；`Fork` 转移到副本集合；树替换/加载/重置清空；
  - **Link 操作不改选择集合**（连线的选中外观是宿主局部状态，不写入组选，也不清节点组选）。Link/节点在指针目标上离树（`LinkRemoved`/`NodeRemoved`）时输入路由清除 `PointerTarget` 并补发 `Exited`，悬停/选中外观立即熄灭；Undo/Redo 恢复同一实例不带回悬停或选中外观。
- 组选拖动移动所有选中节点（单节点仍由节点自身拖动）；拖动结束时由底层按最终世界锚点净变化提交一步原子撤销（见 [可撤销性标准](undo-specifications.md)）。

---

## 二、组选交互层

- **活动手势独占指针**：框选、组拖动、节点拖动、平移、插槽连线开始后，直到释放/取消/捕获丢失，指针事件只归该手势；经过小地图、HUD、信息卡、侧栏或滚动条不得中断、改目标或触发浮层自身悬停/导航。浮层只响应无活动手势时落在自身上的新按下；释放落在浮层上结束原手势且不触发浮层动作。
  - 小地图导航只在无活动手势且按下起点位于小地图内时启动；无物理捕获的宿主用 `WorkflowInput.BeginPointerGesture()` / `EndPointerGesture()`（`IsPointerGestureActive`）标记活动手势，移动/释放路径在活动手势期间不得按 `IsMinimapSource` 丢弃事件。
  - 已开始的连线拖拽按几何命中接收 Slot：目标 Slot 可位于分组框或非选中节点上。
- **分层命中顺序**（从上到下）：
  1. 画布外 Chrome（小地图、HUD 可交互按钮、滚动条、侧栏）：新按下先归 Chrome；不改变组选。
  2. 选中节点及其子元素与插槽：始终可交互；左键按选中节点保持组选，拖动柄移动该节点，插槽可发起/接受连接，节点内控件可用；右键选中节点/插槽开组菜单。
  3. 分组帧体（帧矩形内的空白/透明承载层）：左键拖动整组，右键开组菜单，滚轮归画布，双击等同空白画布双击取消组选；帧体是背景板，不做点击选中。
  4. 帧矩形下方的非选中内容（未选中节点及其 slot/控件、落在帧矩形内的连线与命中区）：命中与悬停全部屏蔽 —— 不 hover、不 click、不双击、不拖动、不右键、不发起连线、不操作节点控件；指针点落在帧矩形内即按帧体/tree 处理，不看整个对象是否完全被覆盖。帧下连线仍可从元素列表或帧外线段选择；Link 操作不改组选，`Delete` 对已选 Link 优先只删 Link。
  5. 帧矩形外的内容：按既有节点/连线规则正常命中，不因组选态全局禁用。
- 帧体/帧框视觉层本身不命中；各平台用仅覆盖帧矩形（`WorkflowSelection.GetBounds(FramePadding)`）的透明 blocker 置于非选中内容之上、选中节点/插槽之下，帧边框在最上层。小地图等 Chrome 始终在帧层之上。

---

## 三、Escape 预设管道

- Escape 是宿主预设，走 `WorkflowInput` 抽象管道：适配器（七家）与 `Core.WebAssembly` 在接入树时调用 `EnableEscapePreset()` 注册；宿主无需再绑一份 Escape。
- 键沿 `WorkflowInput.Route(KeyEventArgs)` 冒泡；订阅者 `PreventDefault` 或 `IsRepeat` 自动重复时不触发预设。
- 一次 Escape：
  1. 从栈顶向下检查 `PushCancelScope(Func<bool>)` 注册的当前活动步骤（菜单、marquee、组拖动、Core 连接拖线、宿主工具拖拽等），调用取消闭包；闭包返回 `true` 表示取消了一个活动步骤，返回 `false` 视为步骤已结束并摘除，继续向下；
  2. 没有活动步骤被取消时，才清空 `WorkflowSelection.For(tree)`。
- **取消由步骤底层自检**：被取消 ≠ 自动回滚。已产生的模型变化保留；若有净变化，由底层作为一步原子推进撤销栈；无变化不入栈。组拖动取消仍提交 `NodeMoveGesture`；marquee/菜单/工具拖拽取消不改模型；连线拖取消只清虚拟连线。
- 返回 `EscapePresetAction`：`CancelledStep` / `ClearedSelection` / `None`。清空组选不入撤销历史。
- 宿主自己消费掉 Escape（例如 Razor 表面关闭已打开连线菜单）时不得在同一次按键继续走预设清空组选。

---

## 四、越界信号管道

- 越界信号统一入口是 `WorkflowInput.RequestOverflow(SurfaceOverflowContext)` / `RequestOverflow(context, ISurfaceOverflowHandler)`，Core 提供完整默认处理，适配器/TS 只在适当时机发起信号。
- 信号对象 `SurfaceOverflowContext`：
  - `object? Context`：调用方装箱上下文（例如组选上下文），管道只透传；
  - `Viewport CurrentViewport`：当前实际可见视口；
  - `Viewport ExpectedViewport`：预期可见视口，取**实际组件几何**（组选取包含 padding 的选择框，不看交互指针）；
  - `SurfaceOverflowActions Actions`（`[Flags]`）：`None` / `ExpandCanvas` / `Scroll` 可组合。
- 处理器接口 `ISurfaceOverflowHandler.Handle(context, SurfaceOverflowTarget)`；`SurfaceOverflowTarget` 给到底层核心对象：`Tree`、`Layout`、`Scroller`、`Surface`、`ScrollHost`、`Input`。开发者可提供自定义处理器替换默认实现。
- **溢出检测区域机制**：管线提供检测器接口 `ISurfaceOverflowRegionDetector`（`Detect(context, target) -> SurfaceOverflowRegion`），`WorkflowInput.OverflowRegionDetector` 默认使用 `DefaultSurfaceOverflowRegionDetector.Instance`，宿主/开发者可替换为自定义实现；若树绑定了 graph 作用域服务，未显式赋值时优先解析 scope 中的 `ISurfaceOverflowRegionDetector` / `ISurfaceOverflowHandler`。返回的 `SurfaceOverflowRegion` 是每轴有符号驱动力（`HorizontalDrive/VerticalDrive`，夹在 `[-1,1]`；正 = 向右/向下滚，0 = 该轴不触发）。
- 默认检测器的检测区域是**可见视口边缘之外**：元素 `ExpectedViewport` 越出视口某侧才进入该侧区域；驱动力按越出深度从边缘的 0 渐增到 `EdgeRatio = 0.1 × 视口跨度`（或更深）时的 1；两侧都越出时取越出更深的一侧，相同则 0。
- 默认处理器 `DefaultSurfaceOverflowHandler`：
  1. **每轴按检测器驱动**：调用当前 `OverflowRegionDetector` 得到目标驱动；管线按 `DriveSmoothing = 0.25` 对每轴做指数平滑（`WorkflowInput.StepOverflowDrive`，目标为 0 时该轴直接清零），形成渐加速滚动；每信号滚动增量 = 平滑后驱动 × 视口跨度 × `MaxScrollStepRatio = 0.02`，叠加到当前画布局部视口起点；驱动为 0 的轴不滚动、不扩容。`WorkflowInput.ResetOverflowDrive()` 只清空平滑状态；`Route` 在按压/释放时调用 `ClearOverflowRequest()`。
  2. **先完成画布延展再处理滚动**：`ExpandCanvas` 在写任何滚动前执行；对目标落到宿主可达范围 `[min, max]` 之外的轴，该侧增长 `max(越界差额, WorkflowSurfaceMath.ProportionalExtendStep)`（`DefaultPanExtendRatio = 0.15` × 轴基础范围 `OriginSize + PositiveOffset + NegativeOffset`），调用 `ScrollHost.ExpandCanvas()` 并重读范围，直到两个轴的目标都可达；正向增长把宿主 extent 超出布局 extent 的余量一并补进覆盖，负向增长后按新的 `ActualOffset` 重算同一画布局部目标；无驱动的轴不扩；
  3. `Scroll`：延展完成后把目标夹到宿主可达范围并一次性经 `ScrollHost.ApplyOffset` 写入；最低偏移默认 `0`，坐标可低于零的宿主实现可选 `ISurfaceScrollHostRange.HorizontalMinimum/VerticalMinimum`（例如扣除 `rulerReserve` 的 Web 溢出宿主）；溢出滚动目标默认按 1 个单位（整数像素）对齐——所有平台共享，避免滚动与节点渲染分别取整造成跟随方左右/上下亚像素抖动；宿主可用可选 `ISurfaceScrollHostOffsetGrid` 覆盖水平/垂直步长（步长 ≤0 退回连续偏移），管线在可达判断和写入前对齐目标，保证返回的视口增量与实际显示滚动一致；驱动为 0 的轴保持原偏移；
  4. 返回 `SurfaceOverflowResult`（是否变化、是否扩容、最终滚动偏移与最终可见视口）。
- **FixedUpdate 持续检测与驱动**：`RequestOverflow(context)` 保存活动上下文并立即算一步，同时向 `TickManager` 的 `SurfaceOverflow` 通道注册固定帧（16ms）ticker；每个 FixedUpdate 用同一上下文重新检测区域、平滑驱动并滚动，因此元素停在区域内、Pointer 不动时也会持续滚动；元素移出区域使驱动归零时停止滚动，ticker 直到调用 `ClearOverflowRequest()` 才停止。ticker 在树捕获了宿主 `SynchronizationContext` 时投递回宿主线程执行（合并排队，最多一个待处理），无上下文时在 tick 线程内联。`AdvanceOverflow()` 可手动执行一步并更新节流时间戳，避免同步调用与固定帧重复推进；结果有变化时抛 `OverflowStepped`。`ClearOverflowRequest()` 清空活动上下文、驱动与 ticker（`Route` 在按压/释放时自动调用），`ResetOverflowDrive()` 只清平滑驱动；通过 `OverflowHandler` 属性替换的处理器随单参数 `RequestOverflow` 在 ticker 上持续调用，双参数 `RequestOverflow(context, handler)` 重载保持同步单次调用。
- **组选跟随滚动被持续外拉**：组拖动期间监听 `OverflowStepped`（TS 侧订阅 `SurfaceViewBase.onOverflowApplied` / `surface.overflow` 事件），每当溢出滚动改变了视口局部起点，按 `新视口局部起点 − 旧视口局部起点` 对组执行 `NodeGroup.Move` 并刷新选择框，使组在屏幕上保持原位（仍在检测区域内）；随后调用 `WorkflowInput.UpdateOverflowExpectedViewport(新选择框)`（TS 后端 `input.overflow.expect`）只替换活动上下文预期视口而不触发新一步。因此只要用户不把组拖出区域，即使 Pointer 停止不动，FixedUpdate 也会持续滚动并把组持续往区域外方向带；把组拖回/拖出区域使驱动归零或松手清空后停止。
- .NET 侧当前由**组选拖动**发起越界信号（`Context` 为组选上下文，`ExpectedViewport` 为选择框几何，`Actions = ExpandCanvas | Scroll`）；TS Full demo 同时把**节点拖动**接入同一管道（`ExpectedViewport` 为节点几何框含 padding，拖动期间同样跟随滚动并更新预期视口）；其它手势不发起。
- TS 共享：`Core.WebAssembly` 暴露 `surface.overflow`（激活后端 FixedUpdate 驱动并立即算一步；带 `rulerReserve` 换算的 `ReserveAwareScrollHost` 实现 `ISurfaceScrollHostRange`）、`input.overflow.reset`（`ResetOverflowDrive` 只清平滑驱动）、`input.overflow.clear`（`ClearOverflowRequest` 清活动请求并停止 ticker）与 `input.overflow.expect`（`UpdateOverflowExpectedViewport` 更新活动预期视口并返回 `updated`）；JSExport 宿主无 Blazor module 桥时，`WebAssemblyRuntime.DispatchEvent` 将事件入队并由 `PollEvents()` 在每帧 `OnBrowserFrame` 返回给 `host.ts` 再 `dispatchToTs`；`SurfaceViewBase` 订阅 `surface.overflow` 事件应用后续帧并回调 `onOverflowApplied`，提供 `resetOverflowDrive()`、`clearOverflowRequest()`、`updateOverflowExpected()` 与 `overflow(expected, actions, context)`；TS 与 .NET 语义一致，reset 只清平滑驱动，clear 才清请求并停 ticker。TS Full demo 的组选拖动与节点拖动按下和结束时清请求（`clearOverflowRequest()`），移动时沿 `surface.overflow` 发信号，滚动事件到达时按视口位移同步移动组/节点并更新预期视口，松手后停止驱动；节点按下未选中节点不进入组选通道（保持原组选），左键按已选中节点保持组选。

---

## 五、TS 共享

- `Core.WebAssembly` 暴露后端命令：`selection.state` / `selection.set` / `selection.add` / `selection.remove` / `selection.clear`、`input.escape`、`surface.overflow`；`SurfaceViewBase` 提供对应 SDK 方法 `selectionState` / `setSelection` / `addSelection` / `removeSelection` / `clearSelection` / `escape` / `overflow`。
- 后端 `surface.sync` 增量对齐 `Tree.Nodes`（移除离树节点、移动/追加），不得 `Clear` 代理节点集合，否则会误触选择通道 `Reset` 对账。
- TS 侧可在 UI 上乐观维护选择外观，通过通道命令把最终集合写回后端，并按后端返回的 `nodeIds` 校正；Tree `escape()` 调用 `input.escape` 并在结果中同步选择状态。
- TS Escape 预设同样先由界面取消本地活动步骤（菜单、工具拖拽、连线拖拽、marquee、组/节点拖动），没有活动步骤才调用后端 `escape()` 清空组选。
