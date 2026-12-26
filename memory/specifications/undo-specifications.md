# 可撤销性标准

> 用户口述、agent 落笔。约束**哪些操作进入撤销历史、一次操作占几步、历史失败如何表现**。
> 触发：新增或修改任何会改工作流模型的操作（Core / 适配器 / 模板 / demo / Agent 工具）之前；修改 `StandardSubmit` / `StandardUndo` / `StandardRedo` 或任何 `ActionPair` 之前；实现指针手势、布局求解或通道修改之前。

---

## 一、撤销单位

- **一次用户意图 = 一步撤销。**
- 连续指针手势从按下到松手（或取消 / 捕获丢失）合并为一步：单节点拖动、节点组拖动、拖线连接、拖出创建。
- 拖动过程中**不逐帧入栈**；单节点拖动由各适配器的 `WorkflowNodeDragBehavior` 在按下时用 `NodeMoveGesture.Begin` 记起点、结束/捕获丢失/卸载时 `Commit`；组拖动由共享 `NodeSelectionViewModel` 同样处理。
- 手势结束时**最终位置相对起点有净变化**才提交；没有移动、移走又回到原位、被 `Moving` 否决、连接被拒、布局零移动、`DryRun`、单纯改 `SlotChannel` 都不入栈。
- 意外退出（取消、指针捕获丢失、视图卸载）只要位置已经发生变化，也按一次可撤销操作记录。

---

## 二、入历史（每项一步）

| 操作 | 说明 |
|---|---|
| 创建节点 / 删除节点（含其连线） | 各自一步 |
| 创建插槽 / 删除插槽（含其连线） | 各自一步 |
| 删除连线 | 一步 |
| 一次拖线连接 | 同向清理 + 发送端 / 接收端 channel 清理 + 新建连线合并为**一个** `ActionPair`；取消或失败不留清理副作用 |
| 组删除 / Fork（含内部连线） | 各自一步 |
| 布局求解应用 | 有节点被移动时一步；零移动 / DryRun 不入栈 |
| 单节点拖动 / 节点组拖动 | 手势结束时一步（见 §一） |
| `SlotEnumerator.SetSelector`（含 Agent `SetEnumSlotCollection`） | 端口集合重建 + 重接布线一步 |
| `SetChannel`（`StandardSetChannel`） | 仅当新通道方向不允许现有连线、需要断线时：**通道变更 + 全部被断连线**合并为一个原子 `ActionPair`；Undo 同时恢复旧通道与连线 |

---

## 三、不入历史

- 视图状态：缩放、平移、滚动、选择、小地图开关、面板宽度。
- 运行时状态：执行状态、编译顺序、运行任务、日志、节点运行结果。
- 文本/节点属性编辑（Timer interval、EnumSelector SelectedValue / CompileModeName、Python Script、Controller SeedPayload）。
- 程序化几何写入：`SetAnchor`、`SetSize`、`Move`、`MoveBy`、`MoveCommand`、`NodeGroup.Move`、`SetPointer`、`ResetVirtualLink`（只有手势包装层提交一步；程序化调用本身不入栈）。
- 单纯 `SlotChannel` 赋值（未触发断线）。
- Agent 的 `MoveNode` / `SetNodePosition` / `ResizeNode` / `PatchNodeProperties` / `PatchComponentById` / 单纯 `SetSlotChannel` 属于运行时状态。

历史是**每棵树的内存运行时状态**：不序列化；恢复 / 加载得到的新树撤销与重做栈为空（TS demo 只保留一条基线，无法再撤销）。

---

## 四、redo 分支与失败

- `StandardSubmit(pair)`：先执行 `pair.Redo`；成功后才清空 redo 栈并压入 undo 栈。失败时两个栈保持原样，异常上抛。
- `StandardUndo()`：先取栈顶执行 `pair.Undo`；成功后才移入 redo 栈。失败时 pair 留在 undo 栈顶，异常上抛。
- `StandardRedo()`：对称；失败时 pair 留在 redo 栈顶，异常上抛。
- 空 undo / redo 栈是正常 no-op，不抛异常。
- **失败对调用方可感知**：直接调用方收到异常；`VeloxCommand`（`SubmitCommand` / `UndoCommand` / `RedoCommand`）把异常转成 `Failed` 事件与 `ExecuteAndWaitAsync` 的 `CommandOutcome.Failed`；TS 侧（`WebAssemblyBridgeError`、历史恢复）必须在成功后推进历史指针，失败时状态 / 日志可见且历史指针不动。
- 不承诺 `ActionPair` 闭包半路抛异常时自动回滚模型；内置组合 pair 必须先收集/校验再写入，避免可预见的半写。
- **`ActionPair` 的 Undo / Redo 闭包不得嵌套调用会 `Submit` 的公共操作**：直接使用内部非提交辅助路径。
- `WebTreeHelper`（Core.WebAssembly 后端代理）与 Core 保持同一语义。
- 历史不跨线程并发修改；宿主的撤销 / 重做只在 UI 线程执行。

---

## 五、TS 布局求解

- 求解算法只有 Core 一份：`Core.WebAssembly` 后端以 `surface.arrange` 暴露 **solve-only** 结果（节点 id、世界锚点、层、是否移动、消耗与诊断）；调用 `WorkflowLayoutApplier` 的是 TS 写回路径，C# 代理树不持有第二套历史。
- TS `SurfaceViewBase.arrange(options)` 先同步模型、请求求解，非 `DryRun` 且有移动时把新锚点写回 TS 节点模型并再次同步；demo 仅在成功且有移动时调用一次 `pushHistory()`。
- 选项与 Core `WorkflowLayoutOptions` 对齐：`NodeId`→`StartNode`、`PinnedIds`→`Pinned`、`PinStartNode`（独立选项，默认 true）、`Traversal`（Downstream / Upstream / Both）、`MaxDepth`、`ColumnGap`、`RowGap`、`PositionTolerance`、`MaxSweeps`、`TileSize`、`ParallelThreshold`、`MeasureCost`、`DryRun`。
- 失败（未知节点 id、桥错误）不写锚点、不推进历史，并由 demo 状态 / 日志显示。
