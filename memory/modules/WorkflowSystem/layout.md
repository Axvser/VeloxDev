# WorkflowSystem 自动布局（扇出规范化 + 分离投影）

> 负责「节点自动布局」的管道：契约在 `Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Layout/`，实现在 `Src/Core/VeloxDev.Core/WorkflowSystem/Layout/`，测试在 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/Layout/`。
> 实现两件事：**层级对齐**（`HierarchyAlignmentStage`：按最深父节点定层、扇出组、扇入合流点、单子边）与**坐标后的分离约束投影**（`TileSeparationStage`）。没有 Sugiyama 分层、没有层内排序、没有正交走线；管道与数据模型按可替换阶段立起来。

## 一、命名空间必须是 `VeloxDev.WorkflowSystem`，不能是 `.Layout`

实现目录叫 `Layout/`，但**命名空间不能带 `.Layout` 这一段**。带上的后果是适配器编译失败，而且错在别家代码里：

```
Src/Adapters/VeloxDev.MAUI/WorkflowSystem/ViewHosting/ViewContainer.cs
Src/Adapters/VeloxDev.MAUI/WorkflowSystem/ViewHosting/ViewLinkLayer.cs
  error CS0118: “Layout”是 命名空间，但此处被当做 类型 来使用
```

MAUI 这些文件的命名空间是 `VeloxDev.WorkflowSystem.AttachedBehaviors` / `VeloxDev.WorkflowSystem.ViewHosting`（Core 命名空间的子命名空间），里面裸用 `Layout`（`Microsoft.Maui.Controls.Layout`）。C# 先看外层命名空间里**声明**的成员/命名空间，找到 `VeloxDev.WorkflowSystem.Layout` 就不再去看 `using` 带来的类型。同类问题见 [输入别名规范](../../specifications/input-alias-specifications.md)（裸名会静默盖住平台同名类型）。

⇒ 契约与实现**都用** `namespace VeloxDev.WorkflowSystem`；`Interfaces/WorkflowSystem/Layout/` 只是目录分层，不影响命名空间（同 `Interfaces/architecture.md` §一）。在 `Src/Adapters/` 的祖命名空间下新建子命名空间时，先搜七家适配器里有没有同名裸类型。

## 二、数据流：谁读模型、谁只碰数组

```
WorkflowLayoutProblemBuilder.Build(tree, options)      ← 唯一在调用线程读模型的地方
    · node.Anchor / node.Size 是折叠值 ⇒ world = collapsed × Layout.Scale
    · ContentBounds 只并节点矩形；tree.Links 里端点不在树上的链接丢弃，自环丢弃
        ↓ 不可变快照 WorkflowLayoutProblem { Nodes, Edges, Sources }
WorkflowLayoutPipeline.Solve(problem, options, context)
    · new WorkflowLayoutState —— 可写数组 X/Y/Rank/Order/RouteX/RouteY
    · planner.CreateStages(problem, options) 依次执行
        · 默认规划器返回 [HierarchyAlignmentStage, TileSeparationStage]
    · 最后一律把 pinned 节点的 X/Y 抄回快照值（阶段动不了钉住的节点）
    · DefaultWorkflowLayoutCost.Measure
        ↓ WorkflowLayoutSolution { Placements, Cost, Diagnostics }
WorkflowLayoutApplier.Apply(problem, solution)          ← 调用线程一次性写模型
WorkflowLayoutEx.Arrange(tree, options)                 ← 组合以上三步；经 tree.GetHelper() 的 IWorkflowLayoutHost
WorkflowLayoutEx.Arrange(node, options)                 ← 从 Parent 找 tree → helper → 注册的 solver；起点路径
```

- `WorkflowLayoutProblem.Sources` 只给 applier；**阶段与 cost 都不许碰它**。快照里没有链接引用（`WorkflowLayoutEdge` 只有两个下标），求解过程没有回读模型的路径。
- `WorkflowLayoutProblemBuilder.Build` 会跳过世界几何非有限的节点（`NaN`/`Infinity` 的 anchor 或 size，典型是视图还没测量的节点）以及落在它们身上的边；原始下标记在 `WorkflowLayoutProblem.SkippedIndices`，`Sources` 与过滤后的 `Nodes` 仍逐位对齐，applier 的下标因此不变。
- `WorkflowLayoutState` 的 `Rank` 由 `HierarchyAlignmentStage` 写入（`最深父节点 + 1`，源为 `0`）；`Order` / `RouteX` / `RouteY` 仍是给后续阶段预留、当前不写的数组。`Rank`/`Order` 初值 `-1`，route 初值 `NaN`。
- 阶段只看 `Options` 与快照；并行时只读自己的 band、写自己的节点。

## 三、默认两段：先对齐层级，再解冲突

默认规划器 `DefaultWorkflowLayoutPlanner.CreateStages` 返回 `[HierarchyAlignmentStage, TileSeparationStage]`。

### 3.1 `HierarchyAlignmentStage`：写规范位置

**先定层，再按层推进**：节点的层号 = 最深父节点的层号 + 1（源为 `0`；环上剩余节点按「父节点都已定层则收下，整轮无进展按最小下标破环」处理）。第 `r` 层只在上一步已定稿的第 `r-1` 层之上摆放，因此同一层的父节点在扇出判定前都已落定。三条规则，优先级从高到低：

1. **扇出组**（父节点有 2 个以上**下一层**子节点）：子列左边缘 = 父右边缘 + `ColumnGap`；整组以父的垂直中心为中心，按子高 + `RowGap` 堆叠。父节点有跨层出边时整组抬到父中心线之上（组底 = 父中心 - `RowGap`）。子序取**快照出边顺序**，不取当前 Y。
2. **扇入合流点**（节点有 2 个以上父节点）：同一层父节点取**整体包围盒中心**（`min top` 与 `max bottom` 的中点），不是各父中心值的平均 —— 高度不一时前者才是视觉中心线；跨层父节点贴着最深父节点、朝更浅父节点所在的一侧让开一行（下侧：最深父底 + `RowGap`；上侧：最深父顶 - 自身高 - `RowGap`）。左边缘 = 最右父节点的右边缘 + `ColumnGap`。
3. **单子边**（节点恰好 1 个父节点）：垂直中心 = 父节点的垂直中心；父节点有跨层出边时子节点底边 = 父中心 - `RowGap`；左边缘 = 父右边缘 + `ColumnGap`。

规则细节：

- **长边走廊**：有跨层出边的节点（`hasLongOutgoing`）的下一层分支整体抬到它的中心线之上；跨层合流点贴在最深父节点旁一行。两条配合，长边从源节点中心线水平出去时，经过的整行没有主链卡片。
- **扇出只收下一层、且没有更靠右父节点的孩子**：跨层长边（典型是次要输入 `图片源 → 深层合流点`）由自己的最深父节点定位；另一个父节点的右边缘更靠右时也不进组。`CollectFanOutGroup` 执行这两条过滤。
- **扇出优先**：扇出组的孩子按组位置摆放，不按自己的父节点居中；`CollectFanOutGroup` 的 `claimed` 保证一个孩子只归一个组。
- **容差**：`PositionTolerance = 0` 时总是写目标；大于 `0` 时，扇出组全员在容差内且保持最小间距就整组不动，单子/扇入节点的中心偏差不超过容差就不动。
- **pinned**：扇出组里任一子节点 pinned，整组跳过（固定成员凑不出规范中心），交给分离段；单子/扇入节点自身 pinned 则不写。
- **X 也走规范列**：扇入与单子规则同时写左边缘，目标分别是「最右父右边缘 + `ColumnGap`」与「父右边缘 + `ColumnGap`」。X/Y 的容差**按轴独立**判断：一轴在容差内只保留那一轴，另一轴仍可对齐。
- 对齐在分离段之前跑；对齐产生的重叠由分离段兜底。

### 3.2 `TileSeparationStage`：只解冲突

1. **分带**：以快照 `ContentBounds` 左上角为原点、`Options.TileSize`（默认 `256`）为边长，按节点**中心**归唯一格；同一列格（垂向）或同一行格（水平）的节点组成 band。band 内用 `RangeMax` 线段树（range chmax + range max）维护已放置节点的底边（垂向）/右边缘（水平），每次查询 O(log n)；band 的构建与排序每轮 O(n log n)。
2. **band 是并行单位**：列带 = 中心格 `CellKey.X` 相同的一组节点；行带 = `CellKey.Y` 相同。`ParallelThreshold`（默认 `64`）按**带数**计；串行与并行写的是不相交节点，结果逐位相同。
3. **垂向**：每个列带按 Y 从上到下，**从节点自己的当前 Y 起步**（没有额外的垂向对齐目标）：
   - 只和**水平区间相交**的已放置邻居拉开 `RowGap`；
   - 下方的钉住节点当**天花板**：能塞就上移避开，塞不下就保留冲突（钉住的不许动）；
   - 当前是否硬违规由 band 内邻居判定，硬违规**无视策略**必须移动。
4. **水平**：每个行带按 X 从左到右，**从节点自己的当前 X 起步**（没有按父右边缘对齐的目标），只和**垂直区间相交**的已放置邻居拉开 `ColumnGap`；钉住/硬违规判断同垂向。
5. **重复**：`MaxSweeps`（默认 `8`，小于 1 当 1）轮「垂向 + 水平」；每轮结束比较数组最大位移，`≤ 1e-6` 就停。两轮之间重建 band 与带内线段树（位置变了）；全局修复的 tile 索引对象和桶表跨轮复用（`LayoutTileIndex.Clear`），不重新分配。
6. **无硬违规直接跳过**：线段树查询同时给出「X/Y 区间相交的最大底边/右边缘」，它决定 floor 与硬违规；没有硬违规时 floor 必然等于当前坐标、策略也不会移动，pinned ceiling 扫描也不做；硬违规才推开。
7. **不夹取**：两个方向都允许越出原内容包围盒；`DefaultWorkflowLayoutCost` 的 `Bounds` 是解后矩形的并集，可能比 `problem.ContentBounds` 更大或更负。
8. **全局硬重叠补救**：两次扫描都是 band 局部的 —— 中心既不在同一列带、也不在同一行带的两个重叠矩形会被两边一起漏掉。sweeps 结束后 `ResolveGlobalOverlaps` 用 tile 索引收集正面积重叠对，选确定性 mover（一方 pinned 就动另一方；两枚都 pinned 则保留并报诊断），沿右/左/下/上四个候选里**绝对位移最小**的轴推到满足 `Row/ColumnGap`。硬违规不看 `PositionTolerance`，pinned 永不为 mover；迭代上限 `max(4, MaxSweeps)`，修复对数与轮数写进 diagnostics（"Global overlap repair …"）。

数字都在 `WorkflowLayoutOptions` 的默认值里（`TileSize=256`、`ColumnGap=64`、`RowGap=32`、`MaxSweeps=8`、`ParallelThreshold=64`、`PositionTolerance=8`）。

**从指定节点开始**：`Options.StartNode` 非空时，快照只把从它沿 `Traversal`（Downstream/Upstream/Both）可达、`MaxDepth` 内（0 = 无限）的节点当作**可动集**；其余有限节点仍进 problem，但一律 `IsPinned = true`，只当障碍、绝不写。起点默认 `PinStartNode = true`：布局从这个点向外长，不整簇平移。只有两端都在可动集内的边才进 problem；指向集外的边不进，对齐段也看不到它们。`StartNode` 必须属于树且几何有限，否则 builder 抛 `ArgumentException`。Demo 的节点右键菜单「自动布局 → 从该节点整理（下游/上游/双向）」就是这个入口。

## 四、尊重原位置 = 策略对象，不是阶段里的 if

- `IWorkflowLayoutPositionPolicy` 由 `TileSeparationStage` 构造函数注入；默认 `TolerancePositionPolicy`。**`HierarchyAlignmentStage` 不经过策略**：它的容差判断在阶段内部，直接写节点的 X/Y。
- 默认策略：
  - `IsPinned` ⇒ 永不移动；
  - `HasHardViolation` ⇒ 一定移动（阶段也会无视策略强制移动，策略不能把硬违规留下来）；
  - `Tolerance <= 0` ⇒ 分离段只修硬违规，不因分离链的推动移动合规节点；
  - 否则 `AxisDistance > Tolerance` 才移动。
- 语义：`PositionTolerance = 0` 是**严格规范位置** —— 扇出组总写到计算位置（扇出段自己判定），分离段只修硬违规；值越大越尊重用户原位置（扇出组全员在容差内就不动，分离链的推动超过容差才执行）。**不要**把 `0` 理解成「哪都不动」：扇出段仍会写。
- 分离段里的软位移只来自**分离链的推动**，没有远距离软目标。硬违规永远不过策略。

## 五、应用与撤销

`WorkflowLayoutApplier`：
- 跳过 `IsPinned` 与 `Placement.Moved == false` 的节点；
- 用 `StandardSetAnchor` 写**世界坐标**（`new Anchor(placement.X, placement.Y, node.Layer)`，图层保留）；
- 全部移动包成**一个** `ActionPair` 走 `tree.GetHelper().Submit(...)`，Undo 一次恢复全部；`Redo` 同理重放全部；
- 结束后只 `MarkDirty()` **一次**；
- 没有任何移动时不 `Submit`（不制造空 undo 项）。
- **快照之后模型被改过就跳过**：`WorkflowLayoutApplier.Apply` 对每个要移动的节点核对「当前世界 anchor（getter × 当前 scale）、layer、父树」是否仍等于快照；不等就跳过，计入 `WorkflowLayoutResult.SkippedCount`，绝不拿旧 `From` 覆盖。Solve 与 Apply 之间因此可有并发编辑。
- `Options.DryRun` 只由 applier 认：返回 `Applied=false`，一个锚点都不写。

## 六、代价：只读 solved 几何，网格粗筛

- `DefaultWorkflowLayoutCost` **不读任何已发布曲线**。每条边用解后的节点矩形中心连成一条线段（`CentreLine`），交叉数就是这些 solved 线段之间的真交叉；节点被布局移动后计数随之变化。`CrossingsApproximate` 因此为 `true`（它描述「中心线近似」，不是「视图曲线」）。
- 重叠用临时 `LayoutTileIndex` 查节点矩形所在的格（正面积重叠必共享至少一格）。交叉用独立的线段索引：格子是 `TileSize × 4`，按 DDA 只登记线段穿过的格（不是整个 AABB）；查询同格 + 1 格邻格，只对候选对做精确判交。每个格记录全员共享的 sender/receiver，查询边命中该端点时整格跳过。
- `WorkflowLayoutOptions.MeasureCost`（默认 `false`）控制重叠/交叉计数；位移与内容包围盒仍线性计算并始终返回，`WorkflowLayoutCostBreakdown.CostMeasured` 区分「没有量」与「量了是 0」。计数只是诊断，没有阶段读它。实测星形 8k 的交叉计数约 0.3 s，分层 12k 约 1.9 s（本机；剩余成本主要随真交叉数增长）。
- 共享端点的边对不算交叉；只认**真交叉**（端点相接、共线重叠都不算）。
- 交叉数**不参与任何位置决策**；两个阶段都不读 cost。

## 七、扩展路径

| 要加的东西 | 官方做法 | 别走的路 |
|---|---|---|
| 新阶段（断环/分层/排序/走线） | 实现 `IWorkflowLayoutStage`，让 `IWorkflowLayoutPlanner.CreateStages` 按问题返回它（默认规划器返回 `[HierarchyAlignmentStage, TileSeparationStage]`）；阶段写自己的数组（`Rank`/`Order`/`RouteX`/`RouteY` 已备） | 把分层/排序塞进 `TileSeparationStage`；在阶段里读模型或 `Sources` |
| 改对齐规则（列距/换行/子序/合流中心） | 换 `HierarchyAlignmentStage`：在规划器里用自定义实现替换它，或给它加选项；子序固定取快照出边顺序，扇入取父组包围盒中心 | 在 `TileSeparationStage` 里重新引入「父右边缘」或「父中心」对齐；那会把规范位置与冲突修复混成一个阶段 |
| **给单个编辑器换整套方案** | 让 helper 实现/使用 `IWorkflowLayoutHost`，把定制实现赋给 `tree.GetHelper()` 的 `LayoutSolver`；默认是 `DefaultWorkflowLayoutSolver`，也可只换它的 planner/cost | 在 `node.Arrange` 或 `WorkflowLayoutEx` 里按平台/全局分支；那会把规则从树级变成全局 |
| 新位置策略 | 实现 `IWorkflowLayoutPositionPolicy`，传给 `TileSeparationStage` / `DefaultWorkflowLayoutPlanner` | 改 `TileSeparationStage` 里的判断；把 tolerance 写死在阶段里 |
| 新代价函数 | 实现 `IWorkflowLayoutCost`，传给 `WorkflowLayoutPipeline` | 让 cost 反向改 `state` 的位置 |
| 换整套规划 | 换 `IWorkflowLayoutPlanner` | 在 `WorkflowLayoutPipeline` 里加 `if` 分支 |
| Demo 入口 | 七家全量 Demo 的**节点右键菜单**：`自动布局 → 从该节点整理（下游/上游/双向）`，另有 `布局容差`（0/8/32）。标签/预设集中在 Lib 的 `WorkflowLayoutDemo`；WinUI 用 `RightTapped`，WPF 用右键抬起，Avalonia / MAUI / WinForms / Jalium 用各自 context menu，Blazor 用 `@oncontextmenu` | 把容差/触发时机写进 Core 阶段 |
| Agent 工具 | `VeloxDev.Extensions.Agent` 的 `WorkflowAgentToolkit` 在 `WorkflowToolCategory.Layout` 下只注册 `ArrangeLayout()`；直接走 `Tree.Arrange(new WorkflowLayoutOptions())`，使用树 helper 上注册的 `IWorkflowLayoutSolver`，一次 undoable 写入 | 在 toolkit 里另写布局算法或复刻参数面；那会让 Agent 与 GUI 看到不同的解 |

`WorkflowLayoutPipeline` 是唯一把阶段串起来的地方；它不做任何布局决策，只负责 `pinned` 收尾与 cost 汇总。

## 八、坑

- **`WorkflowBounds.IsEmpty` 是「宽或高 ≤ 0」**：`WorkflowLayoutProblem.ContentBounds` 用 min/max 计算，零面积内容也会得到 `IsEmpty=true`，`TileSeparationStage` 的 tile 原点因此回退到 `(0,0)`。判断「没有节点」用 `problem.IsEmpty`。
- **全局修复的 tile 索引每次 pass 重建**：位置在 pass 内会变，索引不能跨 pass 复用；`LayoutTileIndex.Clear` 复用桶表但不复用格子内容。
- **全局修复的平局顺序是右→左→下→上**，mover 固定「有 pin 动另一边，否则下标大的」；并行化会让同一次 `Solve` 随调度给出不同位置。mover 对硬违规不看 `PositionTolerance`。

## 九、测试锚点

测试在 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/Layout/`；建树用 `TreeDefaultViewModel` + 三个默认 ViewModel（`LayoutTestKit`），不依赖适配器。布局回归的判别用例集中在 `LayoutPipelineTests`、`SeparationProjectionTests`、`RankedFanOutTests`、`LongEdgeLaneTests`、`ScopedLayoutTests`。
