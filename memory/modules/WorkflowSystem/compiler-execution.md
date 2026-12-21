# WorkflowSystem — 编译执行引擎（CompilerEx）的并发模型与契约

> 代码：`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/`（`Compile/` 与 `Runtime/`）。
> 提交标签用 `[Compiler]`（提交规范把它列为独立模块名），但记忆按模块粒度落在 `WorkflowSystem/` 下。
> 编译/运行的**流程与计划**见 [architecture.md](architecture.md) §3.3。
>
> **一条计划管道**：`Pnfj` / `SeriesParallel` / `Dag` / `Cyclic` 都编译成 `GraphPlan`，由 `GeneralGraphExecutor` 驱动。没有段树，也没有第二条结构化运行时。

---

## 一、扇出是并发的，但不是线程并行

- `GeneralGraphExecutor` 一轮算出就绪节点，按 `(Order, Epoch, Sequence)` 排序后分成若干批，批内分支**交错执行**，**不用 `Task.Run`**：分支在调用方上下文上启动、靠 `await` 让位，I/O 型分支重叠，整批**不离开宿主的 `SynchronizationContext`**（「组件是 UI 绑定的」这条契约不破）。
- 推论：**CPU 型分支仍轮流占线程**。把分支体丢到线程池能拿到真并行，但会破坏上面那条契约（`TrackedAIFunction` 的存在理由）。
- 上限：`IRuntimeServices.MaxParallelBranches`（`RuntimeContext` 实现），默认 `null` = 不限、按批次生效；单次运行可用 `WorkflowRunOptions.MaxParallelBranches` 覆盖，两者都设时取较小者。不在 `IRuntimeContext` 上（加成员会破坏每个外部实现），自定义会话实现 `IRuntimeServices` 即可拿到。
- 收益形状：一个扇出源 → N 个处理器 → 一个汇聚，每个处理器 `await` 一次进程调用（demo 的 python 节点就是），墙钟从 Σ 变 ≈ max。

## 二、每分支一个会话门面（`BranchRuntimeContext`）

**`AsyncLocal` 不能做流隔离**：它的写入**不跨帧回流给调用方**，而这个引擎的交接恰恰跨帧 ——

- `DefaultNodeDriver.DriveAsync` 在**自己的延续**里写 `context.Result`（`RuntimeEngine.SetResult`），由**调用它的**执行器读走（链式传递）；
- 节点里调 `Error()` 在**节点帧**里置旗标，由 `DefaultNodeDriver` 的延续读走（重定向判定）。

按 AsyncLocal 改会得到「扇出载荷为空」「重定向没发生」（`FanoutParallel_RestoresSourcePayload_BeforeEachBranch`、`RedirectToPredecessor_SkipsPrefixOnRerun_CountsNodesPerPass` 钉住）。旗标又**必须**跨帧（节点只拿得到 `context` 一个对象，没法把归属传给别的容器），成立的形态是「每分支一个对象」：

| 分支私有（否则兄弟之间会互相覆盖） | 转发给宿主那一个会话 |
|---|---|
| `Input`/`Result`、`RedirectRequested`、`NodeIndex`/`BranchKey`/`Status`/`CurrentOrder`、`TargetReached`、`EndedWithError` | `Uid`、`Sequence`、`Attempt`、`IsRunning`、`Target`、`ActiveRedirectTarget`、`Set`/`TryGet`、**`Logs`**、`RegisterOutput`/`ResetOutputs`/`CollectGroupedInputs` |

节点拿到的永远是**本分支**的门面（以 `IRuntimeContext` 出现），载荷、旗标与进度因此归属本分支；身份/产物表/黑板仍只有一个 → UI 仍只绑一个会话、汇合点仍聚合一个产物表。批内任一分支持有 `TargetReached`/`EndedWithError` 即置位会话；`Status` 由执行器收尾写回。

**链式图不受影响**：不在扇出里的节点仍拿到宿主那一个会话。`EntrySemanticsTests.OneRunSession_IsInjectedAsTheSameInstance_ToEveryNode` 用的是 a→b→c 链。

## 三、确定性政策一律「按分支序」

- **日志**：**严格按真实时序**，分支直写会话、不按分支归块。所以序号在 `Logs` 里单调递增，而文件 sink（`ILogWriter`）与 `Logs` 逐行一致 —— 这是拿日志文件对时序的前提。
- **重定向**：多个分支同时请求时**分支序最先者胜**，其余写一行日志忽略。「最先」实现为**按编译顺序**而非按墙钟先到，为的是让一轮运行可复现。
- **`Result`**：跑完留下**最后一支**的载荷，与串行时留下的残留值逐字一致（Agent 工具在 `RunAsync` 返回后读它，见 `WorkflowAgentToolkit` 的结果 JSON）。
- **异常语义**：批内一个分支抛异常时整批跑完再抛，不立即中止兄弟。节点异常在它自己的驱动里就被消化成「报告 + 记 null」（§六），到不了批的汇总。
- 产物表 `_outputs`、完成列表 `_completed` 与黑板 `_variables` 共用 `RuntimeContext._stateGate`：`RegisterOutput` / `ResetOutputs` / `Snapshot` / `CollectGroupedInputs` / `Set` / `TryGet` 都在它下面读写。这把锁不是可选的 —— 宿主没有 `SynchronizationContext` 时（`WorkflowAgentToolkit` 的 `new RuntimeEngine().RunAsync`、CLI），或节点内任一处 `ConfigureAwait(false)` 之后，两条分支的续体会落在池线程；`DefaultNodeDriver.DriveAsync` 每节点成功后调 `SaveCheckpointAsync` → `Snapshot()` 枚举产物表，是最短的一条并发路径。
- 日志用另一把 `_logsGate`：取号、`ILogWriter.Write`、`_logs.Add` 在同一临界区完成，所以 `Logs` 的次序与序号一致；`SnapshotLogs` 从同一把锁取副本。直接枚举 `Logs` 跨追加会抛（版本检查 / `Count`→`CopyTo`），工具侧一律用 `SnapshotLogs` —— `RuntimeContextLogConcurrencyTests.EnumeratingTheLiveCollectionAcrossAMutation_Throws` 用阻塞枚举器把这条钉住。两把锁不嵌套。

## 四、编译身份归编译产物；Node 侧接口分两类

**身份存在图上，不在节点上。** 计划编译器把 `NodeCompileInfo { Order, InputNodes }` 写进 `CompiledGraph.CompileBindings`（每个节点一条，`WorkflowReferenceEqualityComparer`）；`graph.TryGetCompileInfo(node)` 是唯一读取口。引擎不靠节点提供任何状态：

- `DefaultNodeDriver.DriveAsync`（`CurrentOrder`）、`RuntimeEngine.NotifyErrorAsync` / `CompensateAsync` 都从绑定表取；`RuntimeEngine.RunAsync` 把表随调用链下传，并写进 `RuntimeContext.CompileBindings`。
- 计划执行器自己的驱动顺序来自 `NodePlan.Order`（`EngineComponentTable.DriverPlans`），不依赖绑定表。
- 绑定表**不进序列化**：`SerializeCompiledGraph` 往返后的图对所有节点返回 false；计划本身仍随图归档。

Node 侧接口按方向分：

| 方向 | 接口 | 不实现的后果 |
|---|---|---|
| Node → 编译器（提供上下文/决策） | `ProvideRouterContext` / `CompileResolveRouteKey` / `ResolveRedirect` 信号 | 该节点不是路由器 / 没有回退策略，功能由别的机制补 |
| 编译器 → Node（通知） | `NodeCompiled` 观察（计划编译发一份 `CompileContext` 快照） | **没有后果**：引擎从不回读通知副本；`IRuntimeContext` 是 `ReceiveAsync` 的参数。观察自己抛异常也只跳过观察。运行期没有额外 attach：节点直接使用 `ReceiveAsync` 收到的组合上下文 |

`NodeCompiled` 的副本可被节点随意改，不影响运行（判别测试 `CompileIdentityOwnershipTests.EngineReadsTheGraphBinding_NotTheNodesNotificationCopy`）；`PlainNode` 不记录自己的编译标识，汇合点仍收到 `NodeInput.Many`、可被重定向重跑、错误记录带正确 Order（同文件其余用例）。

## 五、两条与「广播路径」的不对称

| | 广播路径 | 编译执行 |
|---|---|---|
| `context.Sender` / `Receiver` | 由 `StandardEx/WorkflowNodeEx.cs` 的 `StandardBroadcastAsync` / `StandardReverseBroadcastAsync` 构造 `TaskContext(parameter, sender, receiver)` 填上真实上下游 slot | **恒为 `null`** —— `DefaultNodeDriver.DriveAsync` 从不给 `RuntimeContext` 的 `_sender`/`_receiver` 赋值（代码级核对；未做运行时验证） |
| 多输入节点的输入 | 按 slot 广播 | 声明 `InputNodes.Count > 1` 时是 `NodeInput.Many`（`declaredCount` = 输入数，即使 0/1 个到达也不折叠）；其余是 `NodeInput.Single` |

## 六、两档报告：`Warn` 只是提醒，`Error`（与未捕获的异常）主动停止

| 节点做了什么 | 回答 `ResolveRedirect` | 没有 |
|---|---|---|
| 干净返回 | — | 值传下去 |
| `Warn()`（正常返回） | **不改变走向**（连问都不问） | 值照常传下去，运行继续 |
| `Error()`，或抛异常（重试耗尽后） | 问它的决定 → 重定向或继续 | 有宿主 `HostRedirect` 时问它；否则 **整轮结束**：`CurrentOrder = -1`、`EndedWithError = true`、Status `"Stopped"`、Outcome `Failed` |

- **宿主兜底**：`RuntimeContext.HostRedirect`（不在 `IRuntimeContext` 上，与 pause / observer / retry / error sink / compensator 同一批，靠转型到具体类取）只在节点**没有**回答 `ResolveRedirect` 时被问。返回上游节点 ⇒ 与节点契约走同一条重跑路径；返回 `null` ⇒ 照旧结束；返回非上游 ⇒ **结束**而不是像节点契约那样忽略；策略抛异常 ⇒ `Redirect` 档失败并结束。回答了 `ResolveRedirect` 的节点自己拥有决定权，包括返回 `null` 继续 —— 宿主不覆盖它。测试见 `RuntimeRedirectTests` 的 `HostRedirect` 用例。
- 判据是 `RuntimeContext.ReportedLevel`（`ExecutionReportLevel?`：null / Warning / Error），由 `Error()`/`Warn()` 写；**抛异常那支由 `DefaultNodeDriver.DriveAsync` 的 catch 调 `context.Error(...)` 写同一档** —— 所以异常没有单独的通道，它就是 Error 档。`IRuntimeContext.RedirectRequested` 是从 `ReportedLevel` **派生**的（契约上的 bool 没动，赋 `true` 按 Error 算）。
- **警告不吃掉结果**：`DefaultNodeDriver.DriveAsync` 只在 Error 档把这次驱动记成「返回 null」+ `RegisterOutput(node, null)`；Warn 档节点返回什么，下游就收到什么（汇合点里读到的是那个值，不是 null）。
- **级别是分支私有的**：门面自带一份（与 `Input`/`Result`/`CurrentNode` 同理）—— 写在会话上，交错的两个分支会互相覆盖。驱动读它走 `IRuntimeState.ReportedLevel`（门面自带一份）。
- **请求回退的这一趟在请求点结束**：`ApplyAsync` 接受合法目标后把后缀复位，`_redirectPending` 让执行器在下一轮按重置后的状态重建就绪；不会继续驱动即将重跑的下游。
- **`ResolveRedirect` 返回的是节点，不是 Order**：执行器用 `EngineComponentTable.NodeIdByComponent` 映射成引擎 id，再按目标区域与失败区域的关系决定重开范围（§十四）；合法目标可以是计划里的任意节点，只有在计划外或没有计划条目时以 `RedirectUnsupported` 拒绝。实现者不需要知道编译序号。
- demo 的 [`PythonHelper.cs`](../../../Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/PythonHelper.cs) 的 `ReceiveAsync` 里，`WarnAsync("Python script is empty; nothing to run.")` 对应「这一支没东西可跑」，末尾 `catch (Exception ex)` 里的 `throw` 对应「没有任何下游能绕过它」。默认解释器 `python` 走 `VELOXDEV_PYTHON` → `python3.11` / `python3` / `python` / `py` → Store 包与 `Programs\Python` 目录探测；非零退出抛带 exit code 与 stderr 的消息，子进程 `PYTHONIOENCODING=utf-8` 且按 UTF-8 读取输出。生产实现者是 demo 的 `PythonScriptNodeViewModel` 与 `TimerNodeViewModel`；没有 `ResolveRedirect` 答案的节点，Error 档的默认后果就是终止。
- **同步那对只写日志，异步那对才记录到宿主**：`ErrorAsync`/`WarnAsync` = 同步那对 + 把 `ExecutionError` 交给 `IExecutionErrorSink`（带 `ExecutionReportLevel`，见 §十），**档位语义完全继承**（`ErrorAsync` 一样停）。同步的 `Error`/`Warn` 必须保持 `void`（`ILogWriter.Write` 是同步的，节点帧里不能阻塞），所以它不碰 sink。
- 节点自己报的记录里带 `CurrentNode`：**扇出里存在分支门面上**，与级别同一个理由。

测试：`NodeReportTests`（Warn 让值流过、Error 无处理者时结束整轮、Error 有 `ResolveRedirect` 答案时由契约安排、警告后的值与汇合点）；`RuntimeRedirectTests` 另有 `HostRedirect` 用例（非契约节点被兜底、契约节点不被覆盖、非法宿主目标结束、策略抛异常结束）；抛异常的用例是 `RuntimeEngineRunTests.ANodeThatThrows_WithoutARedirectAnswer_EndsTheFlowWithStatusMinusOne` 与 `EngineHostContractFailureTests.AnAttachThatThrows_EndsTheRun_InsteadOfSilentlySkippingTheNode`。

## 七、测试在哪、什么没测

- 引擎子集在 `Src/Test/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/CompilerEx/`：**全部用手写探针**（`ProbeNodeBase` 实现 `IEngineSignalHandler` 并提供拓扑/调用记录；`ProbeNode` 只记录 `NodeCompiled` 副本；`PlainNode` 不记录；`RedirectableNode : ProbeNode` 重写 `ResolveRedirect`），**从不针对真实的 `NodeDefaultViewModel`/`TreeDefaultViewModel`**。`CompileIdentityOwnershipTests` 用 `PlainNode` 钉住「不记录编译通知时汇合/重定向/状态码仍正确」。
- 并发契约由 `ParallelExecutionTests` 钉住（其中 `FanOut_CompilesToAPlanWithTwoBranchesAndAJoin` 是前置确认）：时间窗相交、上限为 1 时串行、分支只看得到扇出源载荷、**日志按真实时序**（因果交错：A 先记一行、等 B 记完再记第二行 → 断言 `A1 < B1 < A2`，成块合并必然读成 `A1, A2, B1`）、重定向取分支序最先。其中有的在串行引擎下必然失败（时间窗不相交 / `s0.Calls == 2`）。
- 日志 sink 与上限另由 `CompilerLogWriterTests`（`Core.Test`）钉住：writer 与 `Logs` 逐行同序、上限只裁内存（`0` = 只落 writer）、**writer 抛异常不改变运行**（吞掉并报 `LogWriteFailed`）、分支的 `Warn` 不置会话的 `RedirectRequested`；Agent 路径那条在 `Core.Extension.Test` 的 `WorkflowLifecycleFidelityTests.SetLogWriter_RoutesACompiledRunsLinesToTheHostsSink`。
- **没测**：`ControllerViewModel` 整个（`Examples/` 没有测试工程）；Agent 侧 `CompileWorkflow` / `InspectPlan` / `InspectEngineGraph` / `GetExecutionLog` 的输出形状。（重定向上限 50 次那条路由 `RuntimeRedirectTests.RedirectLoopsExceedingLimit_AbortWithException` 钉住。）

## 八、编译图作为可序列化文档

`CompiledGraph` 本身就是标准 VM（`[VeloxProperty] GraphPlan` + `Mode` / `Capabilities`，自身不含 slot/link），**列表视图因此可以直接绑计划的节点**。序列化走 Core.Extension 的专用扩展 `CompiledGraphEx`：`SerializeCompiledGraph(graph, includeTree = false, options)` / `DeserializeCompiledGraph(json)`。

**两处实测约束：**

1. **一个节点就能把整棵树拖进 payload**：节点的 `Parent` 是可写的 `ITreeComponent`，以图为根加载还会得到**第二棵孤儿树**作为节点的 Parent；slot 的 `Targets`/`Sources` 同理会把**整个连通分量**拖进来。⇒ 快照模式按**声明类型**排除这两类（`typeof(ITreeComponent)`、`typeof(ObservableCollection<ISlotComponent>)`），经 `SerializationOptions.WithExcludedPropertyTypes` 落到既有的 `WritablePropertiesOnlyResolver` 上（默认空 ⇒ 树的往返逐字不变）。**按名排除会误伤**：`Parent` 在 slot 上指的是它的**节点**，那是前向需要的。
2. **枚举键会退化成 `long`**：实测钉在 `ComponentModelExTests.AnEnumInAnObjectMember_ComesBackAsItsNumber`，且 `TypeNameHandling.All` **也救不回来**。静态分支靠两边都退化相等；**动态分支在运行期重新解析出真枚举、与还原出的 `long` 永不相等** ⇒ 那条边不会被激活。⇒ `PlanEdge` 带一个 `RouteKeyTypeName` 侧信道（**只在键是枚举时**记录），在 `[OnDeserialized]` 里用 `CompileKeyNormalizer` 归一化。用 `[OnDeserialized]` 而不是生成的 setter：后者在编译器赋值时就会触发，加载时也可能早于类型名成员被读到。越界数字保持为未定义枚举值、类型名解析不到就原样保留，都不抛。

**两种模式的代价**：默认**快照** = 计划 + 每个节点自身的状态，**不可回灌**（还原节点无 `Parent` ⇒ 几何不按缩放坍缩、移动不标脏）；`includeTree: true` = 保留外向引用、可回灌，但 payload ≈ 整棵树 + 连通分量。两种模式下**还原节点的 `RuntimeId` 都是新的，还原图也没有绑定表**（绑定表是运行期状态，不进归档）⇒ `TryGetCompileInfo` 对所有还原节点返回 false；计划本身随图往返。

**列表视图有两条路**：嵌套模板直接绑计划里的节点/边/区域；想一次看到整张结构就用 `CompiledOutline.Of(graph)`（Core 的纯函数 → 一行 `Kind = "Plan"`，`Label` 是模式与节点/边/区域计数）。图在编译后冻结，拍平只需算一次。demo 的 Avalonia 侧栏已按后者做了一个面板：控制器编译后**推**给树（`TreeViewModel.RefreshCompiledStructure`，与 `Run` 推 `BeginWorkflowRun` 同一约定 —— 树不订阅控制器的属性变化），**其余六家只差同一段 XAML**。

**验证强度**：数据通路有单测（编译经控制器命令 → 填充树上的列表、重编译替换而非追加）；XAML 绑定由 Avalonia 的编译绑定在**构建期**校验；**像素层未验** —— demo 的交互无法用合成输入驱动（实测两次点击仍到不了 Avalonia 的输入管线，`Run` 始终置灰），面板显示仍需人眼。

**端到端「还原后的图能跑」已验**：`CompiledGraphSerializationTests.ARestoredGraph_DynamicallyRoutesOnItsEnumKey` —— 一张**动态 + 枚举键**的分支图，序列化→反序列化→`RuntimeEngine.RunAsync` 仍路由到正确那一支。判别性：去掉 `PlanEdge` 的 `[OnDeserialized]` 时它失败（还原的 `RouteKey` 还是 `long`，一个条件边都匹配不上）。

## 九、日志 sink 与上限（`ILogWriter`）

- `ILogWriter.Write(string)`（**同步** —— `Log/Error/Warn` 是 `void`，改签名是破坏性）+ `DelegateLogWriter` + `TextWriterLogWriter`（`For(path)`：append、UTF8 无 BOM、每行 flush；**谁开的文件谁 Dispose**，借来的 `TextWriter` 不动）。
- 配置点：`RuntimeContext.LogWriter` / `MaxRetainedLogs`（**具体类成员，不进 `IRuntimeContext`** —— 加成员会破坏外部实现）；Agent 侧由 `WorkflowAgentScope.SetLogWriter` 承载（那个会话是工具内的局部变量，不经 scope 根本配不到）。
- **writer 抛异常不改变运行**：`AppendLog` 吞掉并报 `LogWriteFailed`。不吞的话异常会逃出节点帧、被引擎当成重定向请求 —— 诊断不得改变控制流（同 `AgentPipeline` 隔离 stage 的立场）。
- 上限默认 `null` = 不限：唯一读者是 Agent 工具（整份进结果 JSON），默认裁剪会静默改变模型看到的内容；`0` + writer 即「只落文件」。

## 十、可选能力契约：暂停 / 观察 / 重试 / 结构化错误 / 补偿

暂停 / 观察 / 重试 / 结构化错误 / 补偿是**彼此独立**的契约，一家一个接口。契约全在 `Runtime/Contracts/`，默认实现在 `Runtime/Model/`（一族的委托适配器一个文件，照 `LogWriters.cs` 的先例）；配置点一律不进 `IRuntimeContext`（加成员会破坏每个外部实现）。运行能力放在 `IRuntimeServices`（gate / observer / retry / error sink / compensation / checkpoint / `MaxParallelBranches` / `JoinPolicy` / `LoopPolicy` / `CompensationTimeout` / `HostRedirect` / 日志 / 超时），只有驱动与令牌策略留在 `RuntimeContext` 具体类（`NodeDriver` / `PlanExecutor` / `TokenOptions` / `LogWriter`）。**不配置 = 默认行为逐字不变**：没有日志行、没有多一次 `await`、每个节点派发次数照旧。

| 契约 | 轴 | 挂点 | 配了会多出什么 |
|---|---|---|---|
| `IExecutionGate` | 暂停 | `DefaultNodeDriver.DriveAsync` 顶部 | `Status` 出现第四个值 `"Paused"` |
| `IExecutionObserver` | 可观测 | run 起止 / 每节点 / 每分支 | 一行不写日志的观察流（`ExecutionObservation`） |
| `INodeRetryPolicy` | 异常→重试 | `DefaultNodeDriver.DriveAsync` 的 catch 内 | `[Retry n]` 日志行 |
| `IExecutionErrorSink` | 结构化错误 | 引擎每次记错误处 + 节点自己调 `ErrorAsync`/`WarnAsync` 时 | `ExecutionError` 记录（取消也送一条，带 `ExecutionReportLevel`，见 §六） |
| `IExecutionCompensation` | 补偿 | `RunAsync` 的 finally，逆序 | 失败/取消收尾时的逐节点回调 |

**解析点只有一层**：`RuntimeEngine` 与 `DefaultNodeDriver` 都从 context 读取 `IRuntimeServices` 与 `IRuntimeState`；扇出里节点拿到的是 `BranchRuntimeContext` 门面，它把这两个接口递归转发到宿主会话。嵌套扇出的内层门面继续转发，门/观察者/重试/检查点因此不会在最宽的地方静默失效（`ExecutionGateTests.AClosedGate_AlsoHoldsANestedFanOut` 钉住）。

其余几条容易记错的：

- **重试不是新一轮**。`Attempt` 数的是过图的趟数，同时是产物表的戳（`RuntimeContext.cs` 的 `_outputs` 与 `CollectGroupedInputs`），重试绝不碰它；重试只对**抛出的异常**生效，节点自己 `Error()`/`Warn()` 是刻意的重定向请求、不重试（`DefaultNodeDriver.NextRetryAsync` 先看 `RedirectRequested`）。
- **`ExponentialBackoffRetry` 的 `maxAttempts` 是总尝试次数（含首次）**：实现用 `RetryNumber >= maxAttempts`（`RetryNumber + 1 >= maxAttempts` 会少给一次，与文档矛盾）。重试测试钉住这条。
- **补偿看的是整轮、不是单趟**。列表是 `RuntimeContext.CompletedThisRun`（按驱动序、每节点一条、重跑移到末尾），只有 `ResetOutputs` 清它 —— 重定向跳过的前缀只被驱动过一趟，若按趟清就永远补偿不到它。`ExecutionCompensationTests.AfterARedirect_...` 钉住这条（顺序 `r, s1, x, s0`）。
- **取消只进 sink，不进日志**：宿主自己停的运行不是失败，写一行 `[Error]` 会让以后读 `Logs` 的人以为出过错。`RunOutcome` 才是把 `"Stopped"` 拆成 Failed / Cancelled 的那个成员（`RunOutcome.Unknown` = 取消之外没跑完，例如异常穿出 `RunAsync`）。
- **观察者与 sink 抛异常都不改运行**（各留一行日志）；补偿器抛异常不掩盖原始失败、也不中断其余节点；重试策略抛异常当作「不再试」。

**决定走向的宿主契约，失败都与节点体同一套纪律（记 Error → 重定向或结束）**：`ResolveRouteKey` 与 `ResolveRedirectAsync`。少了它，宿主实现一抛异常就穿出 `RunAsync`、`Status` 停在 `"Running"`（会话谎称还在跑），或被空 catch 吞掉、节点被**无声跳过**。`EngineHostContractFailureTests` 的前两个用例分别钉住；重定向上限那条路补 `Status = "Stopped"`，由 `RuntimeRedirectTests.RedirectLoopsExceedingLimit_AbortWithException` 覆盖。

**注释风格**：`CompilerEx` 的 `internal`/`private` 成员上仍是英语 `///`（`RuntimeEngine` 里那几个老私有方法、`BranchRuntimeContext` 整份），新写的行按手册 §二 用中文 `//`，文件里两种并存。

## 十一、检查点与恢复

一个契约 + 一个 DTO + 一个默认实现，全在 `CompilerEx/Runtime/`；落盘实现（JSON 与文件）在 `Core.Extension` 的 `CheckpointEx.cs`（与 `CompiledGraphEx` 同一种处境：命名空间属 `VeloxDev.MVVM.Serialization`，物理在 Extension 项目）。

| 件 | 位置 | 说明 |
|---|---|---|
| `IExecutionCheckpointStore` | `Runtime/Contracts/` | `SaveAsync` / `LoadAsync`。一个 store 一个运行，只存「最后一次」；`LoadAsync` 是宿主自己调的，引擎不会去读 |
| `ExecutionCheckpoint` | `Runtime/Model/ExecutionCheckpoint.cs` | `RunId` / `Attempt` / `ActiveRedirectTarget` / `Data` / `Outputs` / `Shape`（指纹）；v3 另有 `Mode` / `EdgeShape` / `ActivationStates` / `EdgeBuffers` / `RegionIterations` / `EntryIterations` / `LoopStack` / `NodeExecutions` / `PassEpoch` / `RedirectRegionPath` 等字段 |
| `InMemoryCheckpointStore` | 同上 | 默认实现，保留对象图本身 |
| `CheckpointEx` + `FileCheckpointStore` | `Src/Extensions/VeloxDev.Extensions.Execution/CheckpointEx.cs` | JSON 往返 + 文件 store（临时文件 + 刷盘 + 原子替换；损坏文件抛 `InvalidDataException`） |

- **落盘是原子替换**：`FileCheckpointStore.SaveAsync` 写同目录临时文件、`Flush(true)`、再 `File.Replace`/`Move`；崩溃或并发读只看到上一次完整保存的文档或本次完整保存的文档。`LoadAsync` 在文件缺失/空时返回 `null`，非空但解析失败抛 `InvalidDataException`（损坏不是「没保存过」）。目标缺失但 `<path>.lock` 存在时先等锁再复查：`File.Replace`/`Move` 的瞬间目录项会短暂不可见，锁前的 `File.Exists` 不能据此报告「从未保存」。
- **一条路径只服务一个 run**：`ExecutionCheckpoint.RunId` / `RuntimeContext.RunId` 由引擎赋值（新 run 生成，恢复沿用检查点，显式不一致在动会话前抛）。`FileCheckpointStore` 可带 expected run id，保存/加载时拒绝别的 run；首次保存把 id 原子写进 `<path>.run` sidecar。跨进程用 `<path>.lock`（`FileShare.None`，默认 5 s 可配置超时）串行化同路径的读写；同路径不同 run 的保存/加载被拒绝，同一 run 的并发由锁串行。expected-id store 接受无 `RunId` 的旧检查点并归一化。
- **节点的效果键**：`IIdempotentTaskContext.CurrentIdempotencyKey`（可选接口，`IRuntimeContext` 未扩）在每次驱动前设置。计划驱动取第一个到达的 `InputArrival`，拼成 `RunId:Order:Iteration:PassEpoch`。重试与恢复/重 Key 稳定；重定向换 `PassEpoch`，同一逻辑节点在新一趟因此是新键。分支门面各自持有。节点按这个 key 去重副作用才能得到「效果恰好一次」。
- **运行/节点超时**：`IRuntimeServices` 的 `RunTimeout` / `NodeTimeout` / `NodeTimeoutPolicy` 由 `RuntimeContext`/`BranchRuntimeContext` 实现并转发。运行超时以 `RunOutcome.TimedOut` 收尾（不是 `Cancelled`），仍走错误汇、补偿与 checkpoint；节点超时抛 `TimeoutException` 进入既有重试/失败路径。不配合取消的任务不会被强杀：引擎到点停止等待并观察放弃的任务，它可能继续到自然结束。
- **可观测聚合**：`ExecutionMetrics` 实现 `IExecutionObserver`，聚合 run/node/branch、成功/失败/重试、活跃节点、耗时与最后 outcome；`Snapshot()` 并发安全。observer 事件只覆盖节点失败，router/redirect 失败明细需要接 `IExecutionErrorSink`。
- **效果账本**：`IdempotencyLedger` 提供线程安全 `IsCompleted` / `TryBegin` / `MarkCompleted` / `Abandon`，可选文件持久化（原子写、损坏抛 `InvalidDataException`）。只对使用它的节点成立效果级 exactly-once；引擎仍是至少一次，文件账本假设单写者、无跨进程锁。
- **保存失败不停止运行；恢复按执行记录跳过已完成的驱动**：`SaveCheckpointAsync` 失败只写一行日志，运行继续；最后成功保存之后的节点仍会重驱（保存失败的节点也在内）。通用路径的 `NodeExecutions` 以 `(NodeKey, RegionPath, Iteration, PassEpoch)` 记下每次驱动，`Completed` / `Skipped` 在恢复时不再重驱，未投递的产物补投一次；`Pending` / `Failed` 仍重驱。这是状态级恰一次，外部副作用仍是至少一次，节点须按幂等键去重。
- **检查点节流**：`RuntimeContext.CheckpointInterval`（默认 1）每 N 个完成节点保存一次。扇出批次、区域迭代边界与 `Completed` 结束强制保存；链式快路径逐节点保存走周期判定（不强制）；取消/失败不强制——它们可能停在半组，强制会把半组产物写成恢复点。恢复从最后一次周期保存开始，重驱窗口 ≤ N + 停止点后的尾部。
- **快照的节点键是索引的**：`Snapshot` 用 `CheckpointKeys`（引用比较）O(1) 取键，`Shape`/`Types` 一次运行算一次并共享；没有索引时每份快照按节点线性扫描，大图会退化成 O(n²)。
- 配置点是 `IRuntimeServices.CheckpointStore`（`RuntimeContext` 实现）；恢复入口是 `WorkflowEngine.RunAsync(graph, context, ct, resumeFrom)` 的**第四个参数**（可选，老调用点不受影响）。
- **保存**在 `DefaultNodeDriver.DriveAsync` 里每次「成功驱动」之后（`Snapshot()`），**但扇出分支内部不保存**：`context is IBranchExecutionScope`（`BranchRuntimeContext`）时跳过，整批结束由执行器在批次边界保存一次（`_redirectPending` 非空时不写）。`GeneralGraphExecutor` 在批次/区域迭代边界强制保存；链式快路径逐节点保存走周期判定（不强制）。**半途被取消的扇出没有恢复点**，恢复会重驱整批；失败的那次同样不写 —— 恢复会重新驱动那个节点。
- **恢复按执行记录跳过已完成的驱动，不按 Order**：`NodeExecutions` 以 `(NodeKey, RegionPath, Iteration, PassEpoch)` 为键；用 Order 阈值在扇出里会连带跳过没跑过的兄弟。该集合只作用于恢复的那一轮，一旦发生重定向就按新的 epoch 重置。
- **恢复的那一轮原样沿用检查点里的 `Attempt`，不是加一**：产物表按 `Attempt` 盖戳，加一等于把铺回去的产物降级成陈旧产物，汇合点立刻读不到它们（`Resuming_SkipsWhatTheCheckpointRecords_...` 钉住）。此后的重定向照旧一轮加一。
- **形状不符直接拒**，而且在动会话之前抛 `InvalidOperationException`（`Status` 仍停在 `Idle`，不是谎称在跑）—— `RequireSameShape`。
- **节点键**是 `RuntimeId`（节点实现 `IRuntimeIdentifiable` 时）；没有时用 `类型名#序号`，测试探针也能用。**序列化往返过的图**（还原节点的 `RuntimeId` 全是新的）默认被拒 —— 那些确实是不同的节点对象，把旧产物喂给它们就是猜；**要接上就显式迁移**：`ExecutionCheckpoint.Rekey(place, graph)` 按**位置**重新归档（先核结构：节点数与**节点类型**的驱动序都要一致，`Types` 是为此新加的成员），返回一份新的检查点（保留 `RunId`），引擎的形状核对随之通过。这就是崩溃恢复的形状（存盘 → 重载图 → 接着跑），`Src/Test/Unit/Extensions/VeloxDev.Extensions.Test/Serialization/ExecutionCheckpointMigrationTests.cs` 钉住：原样传被拒、re-key 后通过且已完成节点被跳过。
- **`NodeInput` 归一化**：`Snapshot()` 把 `Result` 与产物里的 `NodeInput` 换成**以节点键为键的普通字典**（`isJoin` / `declaredCount` / `arrivals`，每个到达含来源键、`edgeId`、`edgeKey`、值、token 字段、`iteration`、`isBackEdge`）。节点引用写不进文件，而且序列化会顺着它把整棵树拖进去（与 `CompiledGraphEx` 排除 `Parent` 同一个坑）。运行中的对象不动，只换快照里那一份。
- **数字不保类型（实测）**：载荷是 `object`，归档格式按设计把 primitive 写成裸 JSON 值、把 enum 写成底层整数 ⇒ `int` 回来是 `long`、`float` 是 `double`，没有设置能救（`CheckpointEx` 的 remarks 写明这是格式的形状，不是缺陷）。引擎自己的字段精确；`InMemoryCheckpointStore` 没有这个缺口。三个 TFM 里 `KeyValuePair` 也没有 `Deconstruct`，遍历产物表要显式取 `Key`/`Value`。
- DTO 是**纯数据**，所以不走 `ViewModelSerializer` 的公开序列化面（那一面约束在 `INotifyPropertyChanged`，是为 VM 写的）：它用 `[Archivable]` 加入归档格式，再由 `VeloxJsonSerializer` 直接读写（`CheckpointEx.cs` 的 `SerializeCheckpoint` / `DeserializeCheckpoint`）。

测试：`Src/Test/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/CompilerEx/ExecutionCheckpointTests.cs` + `Src/Test/Unit/Extensions/VeloxDev.Extensions.Test/Serialization/ExecutionCheckpointSerializationTests.cs` + `Src/Test/Industrial/VeloxDev.Industrial.Tests/Persistence/CheckpointDurabilityTests.cs`（原子替换、损坏/截断、并发读写、大文档）、`CheckpointVersionTests.cs`（版本拒绝/归一化）、`CheckpointRecoveryTests.cs`（保存失败后的至少一次重驱）、`CheckpointIntervalTests.cs`（节流/最终保存/重驱窗口）、`CheckpointRunIdentityTests.cs`（RunId/锁）、`CheckpointCrashRecoveryTests.cs`（真实 kill 后恢复）、`CheckpointSchemaMatrixTests.cs`（旧/当前/更高版本文档矩阵）。判别用例是「半途停 → 恢复」：断言既要求没跑过的分支被驱动，也要求**被跳过的那个节点在汇合点里仍读得到它当初的产物**。

**demo 侧已接**：门与检查点需要人手动触发（其余能力在运行里自己生效），所以它们在 demo 里有可点的东西 —— `WorkflowDemoSession.Gate` 交给每一轮运行、`HasCheckpoint` 给按钮判可用；`ControllerViewModel` 因此有了 `ResumeCommand`（`Run`/`Resume` 共用 `DriveAsync`，`CheckpointSource` 由会话注册且是 `internal`，所以不进序列化）。**七家 demo 都有**一块「运行控制」（Pause / Resume / 从检查点继续）：Avalonia / WPF / WinUI / MAUI / Blazor / Jalium 放在各自宿主外壳的侧栏，WinForms 放在 `Form1` 的工具栏（与「停止工作流 / 重置示例」同一排）。**放在外壳而不是节点卡上**：门与检查点是**会话级**的，而节点卡（如 WinForms 的 `Controls/WorkflowNodeCard.cs` 的 `BuildController`）上下文只有节点 VM，要够到会话得顺着 `Parent` 往上爬。`ConfigureRun` 每次都 `Gate.Resume()`（一轮运行不带着上一轮的暂停开始）⇒ **「运行前先暂停」不成立**，暂停只能在运行中途按（也正是 UI 的用法）；会话的暂存目录可指定（`Create(scratchDirectory)`）—— 并行测试各自一个目录，否则日志与检查点这两条**固定路径**会互相踩。

## 十二、重定向与复位的四处边界

1. **循环内目标映射到区域 header，不是精确节点。** 目标区域必须是失败节点最内层区域或其祖先；执行器从该 header 重开整段，不试图从目标节点本身接上。目标在下游或兄弟区域时以 `RedirectUnsupported` 拒绝。
2. **静态裁掉的分支不在计划里。** 编译期被 `CompileValidateEdge`/静态路由裁掉的节点没有计划条目，不会出现在 `NodePlans` 里；重定向不能把目标指过去。
3. **报错的驱动记 null；接受回退的这一趟在请求点结束。** 报错本身仍把这次驱动记成 `null`（§六），但回退目标一旦被接受，`ApplyAsync` 置 `_redirectPending`，执行器不驱动即将重跑的下游。
4. **复位作用域之外的产物要重新投递。** 重置前保留上游发送方在产物表里的输出，入口边按它重新 `Deliver`；没有保留值的入口边标死，避免下游空等。扁平/多入口簇整体重开时发一次 `RedirectCoarseScope` 警告，并按补偿台账撤销作用域内的节点效果。

## 十三、未做

| 未做 | 说明 |
|---|---|
| 只编译的两个工具纳入闸门 | Agent 侧的 `CompileWorkflow`/`CompileNodeResult` 会写节点编译身份却不受 `Config.AllowNodeExecution` 约束 —— 属 `VeloxDev.Extensions.Agent` 模块 |
| 编译执行时补 `Sender`/`Receiver` | 第五节的不对称仍未消 |
| `ExecuteCommandOnNode` 的完成语义 | Agent 侧它同步返回、不等完成，而同族的 `ExecuteNode` 会等 `Exited` —— 属 Extension 模块 |
| 七家 demo 的运行控制**在像素层仍未验** | 七家的控件与处理器都已接上，但**点下去的样子**没人看过：除 Avalonia 外合成输入进不了输入管线（已实测），而且这七处是七种 UI 栈（两家还是命令式搭界面）⇒ 只能人眼验。**依据**：WinForms 的控制器按钮在节点卡 `Controls/WorkflowNodeCard.cs` 的 `BuildController`（Compile/Run/Stop/Close），**不在** `Form1.cs` 的 `ReloadExecutionLog`（日志刷新） |

## 十四、四模式与通用计划执行

| 模式 | 入口 | 编译器 | 执行器 |
|---|---|---|---|
| 任意模式（`Pnfj` / `SeriesParallel` / `Dag` / `Cyclic`） | `WorkflowEngine.CompileAsync(WorkflowCompileRequest)` / `IPlanCompiler` | `IPlanCompiler` + `IGraphAnalyzer` + `GraphPlanEmitter`，恒发一个 `GraphPlan` | `IPlanExecutor` / `GeneralGraphExecutor` |

- **统一入口**：`WorkflowCompileRequest` 用 `Tree` / `Nodes` / `Node` 三选一描述来源，带 `CompileRole` 与 `WorkflowCompileOptions`（模式走 `RequestedMode`，route/configure 也在选项上）；`WorkflowEngine.CompileAsync(request)` 从 compile scope 依次解析 `IPlanCompiler` → `IPlanCompilerFactory` → 内置 `CompilerViewModel`。便捷重载（tree / nodes / node+role）都收口到这条请求。`Role` 只对单 `Node` 请求有效；`Tree` / `Nodes` 设非 `Root` 以 `ArgumentException` 拒绝。编译器内部抛出的 `OperationCanceledException` 原样穿出，不包成 `WorkflowCompilationException`。
- **形状**：`GraphAnalyzer` 顺序 SCC → PNFJ → SP → DAG。`RequestedMode = null` 时用检测到的模式发计划；显式 PNFJ 遇非 PNFJ 图用 `GraphNotPnfj` / `UnsupportedGraphShape` 带出越界边；Cyclic 的每个 SCC 必须有条件边或有限 `MaxIterations`，无界时报 `UnboundedCycle`。计划里的节点序是规范拓扑序，循环体不重复展开。
- **Terminal**：`CompileRole.Terminal` 对所有无环形状先沿 `Sources` 算祖先锥，再把拓扑限制在锥内发计划；`RuntimeContext.Target` 命中的节点由 `DefaultNodeDriver` 置 `TargetReached`。锥里有环时以 `UnsupportedCompileRole` 精确拒绝。
- **循环上限**：`WorkflowCompileOptions.MaxLoopIterations` 默认 `8`，供未声明自己上限的循环区域使用；`LoopPolicyOptions.MaxIterations` 默认 `0` = 用该编译默认值，正数才覆盖它。测试需要更多迭代时显式传入。
- **计划模型**：`CompiledGraph.Plan` → `GraphPlan { Mode, Capabilities, Nodes, NodePlans, Edges, Loops }`；`NodePlan` 带 `InputNodes` / `Incoming` / `Outgoing` / `JoinPolicy` / `Activation` / `SccId` / `IsLoopHeader` / `LoopPath`（外→内区域 id）/ `InnermostLoopRegionId` / `LoopHeaderRegionId` / `LoopEntryIds`（多入口区域里包含该节点的 entry id，按 id 排序）；`LoopRegion` 带 `Header` / `Body`（含后代）/ `BackEdges`（只属于本区域）/ `ParentId` / `Depth` / `MaxIterations` / `Policy` / `Kind`（`Natural` / `MultiEntry` / `CyclicCluster`）/ `Entries`（非自然区域非空，`LoopEntry` 带自己的 `Header` / `Body` / `BackEdges` / `MaxIterations` / `Policy` / `ParentEntryIds`）；`PlanEdge.Key` 是检查点与边的稳定身份（`senderKey->receiverKey#ordinal`），`PlanEdge.LoopRegionId` 对回边是它的 header 区域，其余内部边是两端共同的最内层区域。
- **循环森林**：`LoopForestBuilder` 在每个环分量内取回边（`u→v` 且 `v` 支配 `u`，自环恒真），按 header 合并，做分量内前驱闭包得到自然环体，再按环体包含关系挂父子。闭合分量（无外部入边）没有全局入口，支配集在分量内以首节点为根重算。环体两两嵌套且覆盖整个分量 ⇒ 自然森林（`Kind = Natural`，一区域一 header）；有回边但环体相交或并集不覆盖分量 ⇒ 整个分量一个 `Kind = MultiEntry` 区域，`Entries` 是每个 header 的自然环（允许重叠），发 `LoopForestMultiEntry` 警告；完全没有支配回边 ⇒ `Kind = CyclicCluster`，按外部入口（无外部入口时用发现序最小成员）合成 entry，body 是分量内前向可达集，回边是返回该 header 的内部边，同样发 `LoopForestMultiEntry` 警告。空分量等真正无法表示的结构报 `LoopForestIrreducible` 错误，没有扁平回退。
- **执行**：`GeneralGraphExecutor` 从 `EngineGraph` 的引擎 id 调度：激活/边缓冲/区域/entry/redirect/补偿状态都是按 id 索引的数组或 int 键字典，`RegionRunState` 持 `EngineLoopRegion`、`EntryRunState` 持 `EngineLoopEntry`、`RedirectPlan` 只装 id。`EngineComponentTable` 建一次组件数组、检查点字符串键、区域体 id 集合/最小 Order，以及给 `INodeDriver` / `IJoinPolicy` / `ILoopPolicy` 的缓存适配视图（`DriverPlans` 只带 Order，`JoinPlans` 带 InputNodes）；handler / compensator / 自由模式的分辨不缓存（helper 可被 `SetHelper` 替换）。每轮按 `(Order, Attempt, Sequence)` 取就绪集，受 `RuntimeContext.MaxParallelBranches` 限制；每边一个 `EdgeBuffer`；`IJoinPolicy` 决定 `Single` / `WaitAll` / `WaitAllActive` / `WaitAny`；条件边未选中、被跳过的节点、被抑制的回边都把边标成 dead。边校验用 `EngineEdge.SenderSlotId` / `ReceiverSlotId` 经表取槽组件，`-1` 表示未绑定（无头）⇒ 边激活；槽组件缺失不短路校验。每个 `LoopRegion` 由 `RegionRunState` 记录自己的迭代/回边到达/外部产物，`RunRegionAsync` 递归驱动：节点只由最内层区域帧驱动，外层轮次准备时重置整个子树，子区域只在外层体里的入口边到达时进入。第一轮 header 忽略尚未到达的回边（入口边先让它跑起来；只有回边的闭合区域仍由运行种子启动）。回边只进 `edge.LoopRegionId` 那个区域的下一轮，离开所有活动区域的产物先存在最外层区域的 `ExternalOutputs`、区域正常退出时投递一次。多入口 / 环簇由 `RunMultiEntryRegionAsync` 驱动：一次一个节点的不动点，entry 迭代只在它自己的回边到达时前进，只复位该 entry 的 body；起始轮把区内边标成 dead（发送方 `Arrive` 会清掉），让外部入口先跑起来，entry 外进入的边在重开时无到达就标死。`MaxIterationsPerNode` / `MaxTotalSteps` / `MaxTokensPerEdge` 超限记 `GraphIterationLimitExceeded` / `TokenOverflow`。
- **数据**：入口无 seed 时 `NodeInput.Empty`，有 seed 时 `NodeInput.Single`；声明一个输入是 `NodeInput.Single`（零到达时 `Empty`）；声明多个输入是 `NodeInput.Many`（`declaredCount` = `Incoming.Count`，即使 0/1 个到达也不折叠）。每个 `InputArrival` 带 `Source` / `EdgeId` / `EdgeKey` / `Value` / `Token` / `Iteration` / `IsBackEdge`，`Input.Activation` 带编译期条件掩码。`NodeInput.IsJoin` / `DeclaredCount` 描述声明形状，不随 `Count` 变。
- **节点驱动**：`INodeDriver.DriveAsync` / `DefaultNodeDriver` 是 PNFJ 与通用路径共用的唯一节点面（gate、timeout、retry、信号 Receive、输出登记、观察、检查点跳过）。`GeneralGraphExecutor` 只用它，不复制节点行为。
- **重定向**：任意计划节点都是合法目标（只有不在计划里、未编译的目标以 `RedirectUnsupported` 精确拒绝）。`BuildRedirectPlan` 按目标区域与失败区域的关系分类：同层/祖先 `Upward`、后代 `Downward`、不可比取共同最内层 `Sideways`（互不相交的顶层区域 `Escape`）、目标在循环外 `Acyclic`（失败也在外）或 `Out`（失败在内）；重入点永远是区域 header（循环内）或目标本身（循环外）。重置集 `S = ForwardCone(target)（不含回边）∪ RegionSubtree(Rroot)`，Out/Escape 再加所有活动帧；清状态/执行记录/边缓冲/区域迭代（写 0），入口边按保留产物重投否则标死，`Attempt++`。`Upward`/`Sideways` 用 `_restartRegion` 回卷栈并重开，`Acyclic` 置 `_redirectPending`，`Downward` 给最近后代区域挂 `RestartRequested`+`ForceEntry` 并让当前外层轮次继续（`_continueRegionAfterRedirect`），`Out`/`Escape` 给活动帧挂 `Aborted` 并返回 `RegionOutcome.UnwindToTop`；`Escape` 还会清空并标死被放弃区域的入口边（`MarkDead` 不清队列，必须先 `Reset`）。失败节点若不在重置范围（目标在它下游）记成 `Skipped`，避免整轮空等。扁平回退或多入口簇被整体重开时发一次 `RedirectCoarseScope` 警告；外部副作用不补偿。`Downward` 深嵌套时强制进入的是当前帧能到达的最近后代区域（目标为直接子区域时即 `Rt`）。每次接受 `Attempt++`（新 epoch），50 次上限与 PNFJ 共用。
- **检查点 v3**：`ExecutionCheckpoint.CurrentFormatVersion = 3`。PNFJ 继续写 `Data` / `Outputs` / `Shape` / `Types`；通用路径额外写 `Mode`、`EdgeShape`（`PlanEdge.Key` 序）、`ActivationStates`、`EdgeBuffers`、`RegionIterations`（路径键 `outerHeaderKey/innerHeaderKey` → 迭代，多入口/环簇取 `max(entry.Iteration)`）、`EntryIterations`（`regionPath@entryHeaderKey` → 该 entry 的迭代，自然区域为空；多入口节点的 `NodeExecutions.RegionPath` 也带 `@`）、`LoopStack`（活动路径，外→内）、`NodeExecutions`（每次驱动的 `NodeKey` / `RegionPath` / `Iteration` / `PassEpoch` / `State` / `Output` / `Published`）、`PassEpoch`（重定向后的新 epoch）、`RedirectRegionPath`（重开根的区域路径键；Out 为最外层被重置区域）、`NextTokenId`、`TokensInFlight`。v3 留空扁平的 `LoopIterations`；读 v2 文档时把 header 键迁到同名顶层路径键，并按 `ActivationStates` + `Outputs` 合成执行记录（Completed 无产物降级为 Pending）。`Rekey` 按 `/` 与 `@` 拆开逐段换键，`RedirectRegionPath` / `EntryIterations` 键与 `NodeExecutions.RegionPath` 同样换键。`RequireSameShape` 先核版本、模式、节点指纹与边指纹，再动会话。无 `Mode` 的旧文档按 PNFJ 读。
- **恰一次（计划路径）**：`NodeExecutionRecord` 以 `(NodeKey, RegionPath, Iteration, PassEpoch)` 为键，`Completed` / `Skipped` 不重驱，未投递的产物补投一次；`Pending` / `Failed` 重驱。`PruneExecutionRecords` 每轮只留本区域当前轮、后代整片作废；`ResetRegionSubtreeAsync` 的 `DropExecutionRecords` 显式清掉目标子树；重定向 `Attempt++` 让旧键失配。外部副作用仍是至少一次，幂等键用同一组坐标。
- **序列化**：`CompiledGraph` → `GraphPlan` 全链可归档；`NodePlan` / `PlanEdge` / `LoopRegion` 有生成读写器，节点引用靠 `$id` / `$ref` 保持同一实例。`ActivationMask` 用 `SerializedWords`（`long[]`）归档，归档格式没有无符号标量。快照模式排除 `ITreeComponent` / `ObservableCollection<ISlotComponent>` / `ISlotComponent`；`PlanEdge` 的 slot 引用因此只保留在 `includeTree: true` 文档里。
- **DI 接缝**：`WorkflowRunContext.Create`（树侧扩展 `tree.CreateRunContext()`，StandardEx）从 run scope 填 `NodeDriver` / `PlanExecutor` / `JoinPolicy` / `LoopPolicy`；执行器通过 `IRuntimeExecutionHost` 读取 `NodeDriver` / `PlanExecutor` / `TokenOptions` / signal port / observation sinks，不再转型具体 `RuntimeContext`。`WorkflowEngine.CompileAsync` 从 compile scope 取 `IPlanCompiler`（优先）或 `IPlanCompilerFactory`，`CompilerViewModel` 从同一 scope 取 `IGraphAnalyzer` 与 `IGraphTopologyBuilder`。`WorkflowApp` / `AddVeloxDev` 先登记 `GraphTopologyBuilder`、`GraphAnalyzer`、`DefaultPlanCompilerFactory`（Compile）、`DefaultNodeDriver` 与 `DefaultPlanExecutorFactory`（Runtime），宿主在 configure 里注册同名契约即覆盖（直接注册胜过工厂）。分析器只依赖公开的 `IGraphTopology`，Core 外的实现不接触可变内部类型。
- **SP 归约**：`SeriesParallelReducer.Reduce(topology, options)` 加虚拟源/汇，用稳定列表折叠并联、用工作队列收缩入度=出度=1 的内部节点，返回 `SeriesParallelReduction`（`Root` 树、`UnreducedNodeIndices`、`LimitExceeded`）。`GraphAnalysis.SeriesParallelReduction` 在无环图上总是填充（PNFJ 图也带树），检测顺序仍是 Cyclic → PNFJ → SP → Dag。F3 `NestedBypass` 与 `Wheatstone` 是桥式非 SP，`SpNestedBypass` 是 SP；`WorkflowCompileOptions.MaxAnalyzedNodes` 超限时以 `SeriesParallelLimitExceeded` 判否。
- **公开拓扑构建器**：`IGraphTopologyBuilder` / `GraphTopologyRequest` / `GraphTopologyOptions` 是公开 seam，`GraphTopologyBuilder.Instance` 是内置单例；`GraphTopology` 仍 internal，`Nodes` / `Edges` / 邻接字典全部经 `ReadOnlyCollection` / `ReadOnlyDictionary` 包装。`CompilerViewModel.ResolveTopologyBuilder` 先查 compile scope 再回落单例；Root、Terminal（祖先锥作为 `RestrictTo`）与 PNFJ 校验都走同一条请求重载。`GraphTopologyOptions.ThrowOnUnreachableStart` 让被 `RestrictTo` 排除的起点显式失败，默认把孤立起点当作单节点拓扑。
- 测试：`Src/Test/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/CompilerEx/Plan/`（形状、编译、运行时、join/activation、token、checkpoint、redirect、cancellation、线性快路径）；`VeloxDev.Extensions.Test/Serialization/CompiledGraphModeSerializationTests.cs`、`ExecutionCheckpointSerializationTests.cs`；`VeloxDev.Extensions.DependencyInjection.Test/GeneralGraphCustomizationTests.cs`、`PlanServiceRegistrationTests.cs`；Agent 投影在 `VeloxDev.Extensions.Test/Agent/Workflow/PlanProjectionTests.cs`。

## 十五、运行期扩展：线程池、2PC、组件集快照

**线程池是 per-run 选择**：`WorkflowEngine.RunAsync(..., options: WorkflowRunOptions { Threading = ExecutionThreading.ThreadPool })`。只有 `DefaultNodeDriver` 的节点体经 `ThreadPoolScheduler` 离宿主上下文，其余接缝（观察、产物、检查点、错误、取消）仍回捕获的 `SynchronizationContext`；默认 Inline，四参数重载不改变行为。细节与边界见 [runtime-threading.md](runtime-threading.md)。

**2PC 是 opt-in 且只覆盖显式登记的资源**：节点用 `WorkflowTransaction.Enlist` 登记 `IEnlistableResource`，驱动在 `RegisterOutput` 之前提交；`Committing` 是持久决定点，之后的失败只重试 commit、不重试节点；崩溃恢复把已提交的尝试补成 `Completed` + `Published = false` 的执行记录并补投产物。完整状态机、store 与恢复矩阵见 [transactions.md](transactions.md)。

**组件集快照**：一个 `WorkflowSnapshot` 模式，两个 scope。

| | Engine | Full |
|---|---|---|
| 内容 | 计划引用的节点/槽、类型键、拓扑无关 `StateJson`、`SnapshotPlan`、检查点、绑定表 | 整棵树：节点/槽/链接/树、父集合、锚点、尺寸、布局、链接映射 |
| 计划 | 必须 | 有 `Graph` 就带 |
| 还原结果 | 无树的 `CompiledGraph`，可无头运行/恢复 | 可编辑的 `ITreeComponent`，撤销栈为空 |

- 描述符只用快照本地整数 id；组件状态由生成读写器写成片段，排除所有外向引用（`Parent` / `Slots` / `Targets` / `Sources` / `LinksMap` / 树集合 / helper），Engine 另排除 `Anchor` / `Size`。捕获与还原都不递归，环与共享拓扑只是两个数字。
- `EngineGraph` 不入档：还原的 `SnapshotPlan` 重建 `GraphPlan`，再由 `EngineGraphCompiler` 派生同一拓扑。
- 还原经 `IComponentFactory` 按归档类型键创建，默认 `DefaultComponentFactory` 的顺序是：归档登记表 → 容器实例 → 生成 reader 的无参构造。没有 `Type.GetType`、`Activator` 或 JSON 类型名激活；未知键抛 `WorkflowSnapshotException`，可选 `AllowedTypeKeys` 白名单。还原时先建齐再校验，全部通过才返回。
- helper 不写状态：按类型键重建并在 `Install` 里恢复行为；没有 helper 键时保留组件构造时安装的默认 helper。
- 检查点经 `ExecutionCheckpoint.Rekey` 按位置换键，`TransactionId` 与 `Published = false` 记录原样保留（快照因此可以承载 Part 3 的恢复记录）。
- 公开入口在 Core.Extension 的 `WorkflowSnapshotEx`（与 `CompiledGraphEx` / `CheckpointEx` 同处）：`CaptureEngine` / `CaptureFull` / `Serialize` / `Deserialize` / `Restore`。schema 与 builder/restorer 在 Core 的 `Interfaces/WorkflowSystem/Snapshots/` 与 `CompilerEx/Snapshots/`；`WorkflowApp.GraphServices` 注册默认工厂。
- 版本：`WorkflowSnapshot.CurrentVersion = 1`，更高版本在创建任何组件之前拒绝。Engine scope 是 `O(计划)`，Full 是 `O(树)`；`SnapshotCaptureOptions.IncludeState` / `IncludeCheckpoint` 可省内容。
- 测试在 `Src/Test/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/CompilerEx/Snapshots/SnapshotTests.cs`：两 scope 往返、排除项、无头恢复、边校验、未知/helper 类型、完整还原可编辑、DI 工厂与 helper 覆盖、环形拓扑、更高版本、非归档类型、原子性、无 `Type.GetType`、检查点换键、事务 id / `Published` 保留。
