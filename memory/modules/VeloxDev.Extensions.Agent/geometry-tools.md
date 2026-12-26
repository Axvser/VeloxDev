# 几何工具：移动/定位/缩放与绘图不一致

> 锚点/缩放/槽位测量机制见 [`WorkflowSystem/architecture.md`](../WorkflowSystem/architecture.md) 与 [`WorkflowSystem/extension.md`](../WorkflowSystem/extension.md)。

---

## 一、移动路径与「不要读回来再写回去」

| | 人类拖拽 | Agent 工具 |
|---|---|---|
| 派发命令 | `MoveCommand` + `Offset` 增量（七家适配器的 `WorkflowNodeDragBehavior`，如 WPF `Src/Adapters/VeloxDev.WPF/WorkflowSystem/AttachedBehaviors/WorkflowNodeDragBehavior.cs` 的 `OnMouseMove`） | `WorkflowAgentToolkit.MoveNode` 同样派发 `MoveCommand`（视图空间增量），不用 `SetAnchorCommand` + 自算绝对锚点 |
| 增量语义 | 视图空间增量，由 `StandardMove` 按 `Scale` 换算 | 同左 |

**`node.Anchor` getter 返回被画布 `Scale` 坍缩过的值**（`NodeDefaultViewModel.Anchor` getter → `Anchor.Collapse`），setter 把入参当世界坐标直接存。`new Anchor(node.Anchor.H + dx, …)` 再交给 `SetAnchorCommand` 是读-改-写陷阱：画布非 1:1 时落点偏移，缩放越小偏差越大。`Anchor.Collapse` 只缩 H/V、保留 `Layer`，读 `Layer` 安全。

⇒ 相对移动用 `MoveCommand(new Offset(dx,dy))`：与拖拽同一代码路径，缩放换算、`Layer` 保留、`MarkDirty()` 自动继承。回归测试 `NodeGeometryToolTests.MoveNode_LandsWhereADragWould_AtANonUnitScale`（两个节点、`Scale = 0.5`、一个用工具移、一个直接 `MoveCommand`，断言世界位移相等）。

**其余写入口收的都是世界帧**：`SetNodePosition` 的 `left/top` 交给 `SetAnchorCommand`；`ResizeNode` 的 `width/height` 交给 `SetSizeCommand`（新 `Size(width, height)`，先与 `GetWorldSize()` 判等，相同则直接返回）；`CreateNode` 的 `left/top/width/height` 也按世界坐标用，避让重叠时先把候选矩形 `Collapse(scale)` 成折叠帧去 `QueryNodes`，再与命中节点的 `GetWorldAnchor()`/`GetWorldSize()` 在世界帧比较（`WorkflowAgentToolkit.StateAndCommands.cs` 的 `CreateNode`）。

## 二、`SetNodePosition` 的层：省略 ≠ 置零

`layer` 参数是 `int? layer = null`（不是 `int layer = 0`），省略保留当前层（`n.Anchor.Layer`）。回归 `NodeGeometryToolTests.SetNodePosition_WithoutALayerKeepsTheExistingOne`。

## 三、连线画在槽位锚点之间，槽位锚点由视图层测量

- 连线模板直接绑 `Sender.Anchor.Horizontal` / `Vertical` 与 `Receiver.Anchor.Horizontal` / `Vertical`（`Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-tree-view/TemplateClass.xaml` 的 `LinkTemplate`）；link 不存坐标、不缓存，端点是两个 slot 的锚点。
- slot 锚点不是 Core 算的：标记类适配器由 `WorkflowSlotLayoutBehavior` 量出（用 `WorkflowSurfaceMath` 的函数）；WinForms 的 `WorkflowSlotLayoutBehavior` 把命名部件中心换算到坐标宿主（默认最近的视觉 `Canvas`）后写 `Anchor`。任何程序化几何改动都要让平台重算；漏调表现为节点卡片动了、线停在旧端点。
- 重算触发是反应式：节点 `Anchor` / `Size` 的 `PropertyChanged` 与框架布局事件（WPF `WorkflowSlotLayoutBehavior` 的 `OnLayoutUpdated` / `OnSizeChanged` / `OnNodePropertyChanged`，监听属性集由 Core `SlotLayoutPipelineCore.BuildWatchedPropertyNames` 构建并通过 `pipeline.WatchedPropertyNames` 暴露（含 `"Anchor"` / `"Size"`））。
- `RefreshSlotAnchors(node)` 重新触发 `Anchor` / `Size` 的 `PropertyChanged`（非变更、不产生 undo，`WorkflowAgentToolkit.Composite.cs`）。调用点：`MoveNode` / `SetNodePosition` / `ResizeNode` 直接调；槽位形状类工具（`PatchNodeProperties` / `PatchComponentById` / `ExecuteCommandOnNode` / `ExecuteCommandById` / `SetEnumSlotChannel`）走 `RefreshSlotAnchorsIfEnumSlotNode`（仅 `HasSlotEnumerator(node)` 时触发）。

### 仍存在的限制（未证实）

- **MAUI 的重测由指针事件驱动**（`WorkflowNodeDragBehavior` 的 `OnPlatformPointerMoved` / `OnPanUpdated` 调 `WorkflowSlotLayoutBehavior.Refresh`）；Razor 的测量走帧路：帧确认后 JS 对移动节点 `scheduleFrameNodeMeasure`，外部几何写入经 `scheduleMeasureForNodeWrapper`，结果作为带 `epoch/frameId/requestId` 的 `SlotMeasurementBatch` 回传，另有 `MutationObserver` / `ResizeObserver` / resize 兜底。
- 「被虚拟化掉的节点重新实体化时是否重测」没有证据；WPF 侧由 `Loaded` / `DataContextChanged` 触发，未实测。
- 复现时先确认使用者用的是哪一家适配器。

## 四、布局工具与布局引擎

`WorkflowAgentToolkit` 在 `WorkflowToolCategory.Layout` 下只注册 `ArrangeLayout()`（`Modify`）：调用 `Tree.Arrange(new WorkflowLayoutOptions())`，一次 undoable action 写回全部锚点，返回 `applied/appliedCount/skipped/changedCount/totalPlacements/cost/bounds/diagnostics`。布局算法、默认选项与结果模型归 Core，AI 面不提供求解器探针或调参入口。

布局引擎在 `Src/Core/VeloxDev.Core/WorkflowSystem/Layout/`：`HierarchyAlignmentStage` + `TileSeparationStage`，经 `IWorkflowLayoutSolver` 注入；数据流与扩展点见 `memory/modules/WorkflowSystem/layout.md`。模型通过 `ArrangeLayout` 使用宿主注册的 solver。
