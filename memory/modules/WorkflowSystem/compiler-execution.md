# WorkflowSystem — 编译执行引擎（CompilerEx）的并发模型与契约

> 代码：`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/`（`Compile/` 与 `Runtime/`）。
> 提交标签用 `[Compiler]`（提交规范把它列为独立模块名），但记忆按模块粒度落在 `WorkflowSystem/` 下。
> 编译/运行的**流程与段类型**见 [architecture.md](architecture.md) §3.3。

---

## 一、扇出是并发的，但不是线程并行

- `RunParallelAsync`（`Runtime/RuntimeEngine.cs` 的 `RunParallelAsync`）用 `Task.WhenAll` 让分支**交错执行**，**不用 `Task.Run`**：分支在调用方上下文上启动、靠 `await` 让位，I/O 型分支重叠，整组**不离开宿主的 `SynchronizationContext`**（「组件是 UI 绑定的」这条契约不破）。
- 推论：**CPU 型分支仍轮流占线程**。把分支体丢到线程池能拿到真并行，但会破坏上面那条契约（`TrackedAIFunction` 的存在理由）。
- 上限：`RuntimeContext.MaxParallelBranches`（`Runtime/Model/RuntimeContext.cs` 的 `MaxParallelBranches`），默认 `null` = 不限、按组生效。**刻意不进 `IRuntimeContext`**：给那个契约加成员会破坏每个外部实现，而这是引擎策略不是会话状态（自定义会话拿到的就是不限并发）。
- 收益形状：一个扇出源 → N 个处理器 → 一个汇聚，每个处理器 `await` 一次进程调用（demo 的 python 节点就是），墙钟从 Σ 变 ≈ max。

## 二、每分支一个会话门面（`BranchRuntimeContext`）

**`AsyncLocal` 不能做流隔离**：它的写入**不跨帧回流给调用方**，而这个引擎的交接恰恰跨帧 ——

- `DriveAsync` 在**自己的延续**里写 `context.Data`，由**调用它的** `RunExecuteAsync` 读走（链式传递）；
- 节点里调 `Error()` 在**节点帧**里置旗标，由 `DriveAsync` 的延续读走（重定向判定）。

按 AsyncLocal 改会得到「扇出载荷为空」「重定向没发生」（`FanoutParallel_RestoresSourcePayload_BeforeEachBranch`、`RedirectToPredecessor_SkipsPrefixOnRerun_CountsNodesPerPass` 钉住）。旗标又**必须**跨帧（节点只拿得到 `context` 一个对象，没法把归属传给别的容器），成立的形态是「每分支一个对象」：

| 分支私有（否则兄弟之间会互相覆盖） | 转发给宿主那一个会话 |
|---|---|
| `Data`、`RedirectRequested`、`PendingRedirectTarget`、`CurrentEntry`/`NodeIndex`/`BranchKey`/`Status`/`CurrentOrder`、`TargetReached`、`EndedWithError` | `Uid`、`Sequence`、`Attempt`、`IsRunning`、`Target`、`ActiveRedirectTarget`、`Set`/`TryGet`、**`Logs`**、`RegisterOutput`/`ResetOutputs`/`CollectGroupedInputs` |

节点拿到的永远是**本分支**的门面（以 `IRuntimeContext` 出现），所以载荷、旗标与进度天然归属正确；而身份/产物表/黑板仍只有一个 → UI 仍只绑一个会话、汇合点仍聚合一个产物表。进度的组级汇总由 `RunParallelAsync` 在 `Task.WhenAll` 之后做：任一分支 `TargetReached`/`EndedWithError` 即置位会话；`Status` 不再由分支写回。

**链式图不受影响**：不在扇出里的节点仍拿到宿主那一个会话。`EntrySemanticsTests.OneRunSession_IsInjectedAsTheSameInstance_ToEveryNode` 用的是 a→b→c 链。

## 三、确定性政策一律「按分支序」

- **日志**：**严格按真实时序**，分支直写会话、不按分支归块。所以序号在 `Logs` 里单调递增，而文件 sink（`ILogWriter`）与 `Logs` 逐行一致 —— 这是拿日志文件对时序的前提。
- **重定向**：多个分支同时请求时**分支序最先者胜**，其余写一行日志忽略。「最先」实现为**按编译顺序**而非按墙钟先到，为的是让一轮运行可复现。
- **`Data`**：跑完留下**最后一支**的载荷，与串行时留下的残留值逐字一致（Agent 工具在 `RunAsync` 返回后读它，见 `WorkflowAgentToolkit` 的结果 JSON）。
- **异常语义**：`Task.WhenAll` 下一个分支抛异常时整组跑完再抛，不立即中止兄弟。节点异常在它自己的驱动里就被消化成「报告 + 记 null」（§六），到不了 `Task.WhenAll`。
- 产物表 `_outputs`、完成列表 `_completed` 与黑板 `_variables` 共用 `RuntimeContext._stateGate`：`RegisterOutput` / `ResetOutputs` / `Snapshot` / `CollectGroupedInputs` / `Set` / `TryGet` 都在它下面读写。这把锁不是可选的 —— 宿主没有 `SynchronizationContext` 时（`WorkflowAgentToolkit` 的 `new RuntimeEngine().RunAsync`、CLI），或节点内任一处 `ConfigureAwait(false)` 之后，两条分支的续体会落在池线程；`DriveAsync` 每节点成功后调 `SaveCheckpointAsync` → `Snapshot()` 枚举产物表，是最短的一条并发路径。
- 日志用另一把 `_logsGate`：取号、`ILogWriter.Write`、`_logs.Add` 在同一临界区完成，所以 `Logs` 的次序与序号一致；`SnapshotLogs` 从同一把锁取副本。直接枚举 `Logs` 跨追加会抛（版本检查 / `Count`→`CopyTo`），工具侧一律用 `SnapshotLogs` —— `RuntimeContextLogConcurrencyTests.EnumeratingTheLiveCollectionAcrossAMutation_Throws` 用阻塞枚举器把这条钉住。两把锁不嵌套。

## 四、编译身份归编译产物；Node 侧接口分两类

**身份存在图上，不在节点上。** `CompilerViewModel.AssignCompileIdentity` 把 `NodeCompileInfo` 写进 `CompiledGraph.CompileBindings`（每个节点一条，`WorkflowReferenceEqualityComparer`），所有子图共享同一份；`graph.TryGetCompileInfo(node)` 是唯一读取口。引擎不靠节点提供任何状态：

- `RuntimeEngine.NodeOrder` / `DriveAsync`（`CurrentOrder` 与汇合注入）/ `NotifyErrorAsync` / `CompensateAsync` 都从绑定表取；`RuntimeEngine.RunAsync` 把表随调用链下传，并写进 `RuntimeContext.CompileBindings` 供 `ReportNodeAsync` 与 `IsCurrentPassOrPreserved` 使用。
- 绑定表**不进序列化**：`SerializeCompiledGraph` 往返后的图对所有节点返回 false，Order = -1。

Node 侧接口按方向分：

| 方向 | 接口 | 不实现的后果 |
|---|---|---|
| Node → 编译器（提供上下文/决策） | `ICompileTimeRouter`、`IRedirectable` | 该节点不是路由器 / 没有回退策略，功能由别的机制补 |
| 编译器 → Node（通知） | `ICompileTimeAware`（`AssignCompileIdentity` 调 `AttachCompileTimeContext`，发一份 `CompileContext` 快照）、`IRuntimeAware`（`DriveAsync` 推会话） | **没有后果**：引擎从不回读通知副本；`IRuntimeContext` 本来就是 `ReceiveAsync` 的参数。通知自己抛异常也只跳过通知 —— 编译期直接忽略，运行时写一行 `[RuntimeAware]` 日志后照常驱动 |

`ICompileTimeAware` 的副本可被节点随意改，不影响运行（判别测试 `CompileIdentityOwnershipTests.EngineReadsTheGraphBinding_NotTheNodesNotificationCopy`）；`PlainNode`（什么都不实现）仍有汇合 `GroupData`、可被重定向重跑、错误记录带正确 Order（同文件其余用例）。

## 五、两条与「广播路径」的不对称

| | 广播路径 | 编译执行 |
|---|---|---|
| `context.Sender` / `Receiver` | 由 `StandardEx/WorkflowNodeEx.cs` 的 `StandardBroadcastAsync` / `StandardReverseBroadcastAsync` 构造 `TaskContext(parameter, sender, receiver)` 填上真实上下游 slot | **恒为 `null`** —— `DriveAsync` 从不给 `RuntimeContext` 的 `_sender`/`_receiver` 赋值（代码级核对；未做运行时验证） |
| 多输入节点的输入 | 按 slot 广播 | 只有 `InputNodes.Count > 1` 才聚合成 `GroupData`，否则是单值 `Data` |

## 六、两档报告：`Warn` 只是提醒，`Error`（与未捕获的异常）主动停止

| 节点做了什么 | 有 `IRedirectable` | 没有 |
|---|---|---|
| 干净返回 | — | 值传下去 |
| `Warn()`（正常返回） | **不改变走向**（连问都不问） | 值照常传下去，运行继续 |
| `Error()`，或抛异常（重试耗尽后） | 问它的决定 → 重定向或继续 | 有宿主 `HostRedirect` 时问它；否则 **整轮结束**：`CurrentOrder = -1`、`EndedWithError = true`、Status `"Stopped"`、Outcome `Failed` |

- **宿主兜底**：`RuntimeContext.HostRedirect`（不在 `IRuntimeContext` 上，与 pause / observer / retry / error sink / compensator 同一批，靠转型到具体类取）只在节点**没有** `IRedirectable` 时被问。返回上游节点 ⇒ 与节点契约走同一条重跑路径；返回 `null` ⇒ 照旧结束；返回非上游 ⇒ **结束**而不是像节点契约那样忽略；策略抛异常 ⇒ `Redirect` 档失败并结束。实现了 `IRedirectable` 的节点自己拥有决定权，包括返回 `null` 继续 —— 宿主不覆盖它。测试见 `RuntimeRedirectTests` 的 `HostRedirect` 用例。
- 判据是 `RuntimeContext.ReportedLevel`（`ExecutionReportLevel?`：null / Warning / Error），由 `Error()`/`Warn()` 写；**抛异常那支由 `DriveAsync` 的 catch 调 `context.Error(...)` 写同一档** —— 所以异常没有单独的通道，它就是 Error 档。`IRuntimeContext.RedirectRequested` 是从 `ReportedLevel` **派生**的（契约上的 bool 没动，赋 `true` 按 Error 算）。
- **警告不吃掉结果**：`DriveAsync` 只在 Error 档把这次驱动记成「返回 null」+ `RegisterOutput(node, null)`；Warn 档节点返回什么，下游就收到什么（汇合点里读到的是那个值，不是 null）。
- **级别是分支私有的**：门面自带一份（与 `Data`/`CurrentNode` 同理）—— 写在会话上，交错的两个分支会互相覆盖。引擎读它走 `RuntimeEngine.ReportedLevel(context, session)`。
- **请求回退的这一趟在请求点结束**：`RunExecuteAsync` 接受合法目标后跳出当前链，`RunGraphAsync` 看到 `PendingRedirectTarget` 非空就不再驱动后续 entry；下一趟从 target 起重算（`DemoGraphTests.ANewRun_ClearsThePreviousRunsNodeStatuses` 钉住）。
- **`ResolveRedirectAsync` 返回的是节点，不是 Order**：引擎用 `NodeOrder` 把它映射成执行位置，并用 `SearchReverseNodes` 校验它确实是请求节点的上游、且 `Order >= 0`（在本次编译图里）；否则写一行日志忽略。实现者因此不需要知道编译序号，也不会把兄弟分支或无关链误当成「更早」。`PendingRedirectTarget` 仍是 `int`，检查点与产物收集形状不变。
- demo 的 [`PythonHelper.cs`](../../../Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/PythonHelper.cs) 的 `ReceiveAsync` 里，`WarnAsync("Python script is empty; nothing to run.")` 对应「这一支没东西可跑」，末尾 `catch (Exception ex)` 里的 `throw` 对应「没有任何下游能绕过它」。生产实现者是 demo 的 `PythonScriptNodeViewModel` 与 `TimerNodeViewModel`；不实现 `IRedirectable` 的节点，Error 档的默认后果就是终止。
- **同步那对只写日志，异步那对才记录到宿主**：`ErrorAsync`/`WarnAsync` = 同步那对 + 把 `ExecutionError` 交给 `IExecutionErrorSink`（带 `ExecutionReportLevel`，见 §十），**档位语义完全继承**（`ErrorAsync` 一样停）。同步的 `Error`/`Warn` 必须保持 `void`（`ILogWriter.Write` 是同步的，节点帧里不能阻塞），所以它不碰 sink。
- 节点自己报的记录里带 `CurrentNode`：**扇出里存在分支门面上**，与级别同一个理由。

测试：`NodeReportTests`（Warn 让值流过、Error 无处理者时结束整轮、Error 有 `IRedirectable` 时由契约安排、警告后的值与汇合点）；`RuntimeRedirectTests` 另有 `HostRedirect` 用例（非契约节点被兜底、契约节点不被覆盖、非法宿主目标结束、策略抛异常结束）；抛异常的用例是 `RuntimeEngineRunTests.ANodeThatThrows_WithoutIRedirectable_EndsTheFlowWithStatusMinusOne` 与 `EngineHostContractFailureTests.AnAttachThatThrows_EndsTheRun_InsteadOfSilentlySkippingTheNode`。

## 七、测试在哪、什么没测

- 引擎子集在 `Src/Test/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/CompilerEx/`：**全部用手写探针**（`ProbeNodeBase` 只有拓扑与调用记录；`ProbeNode` 加 `ICompileTimeAware` / `IRuntimeAware`；`PlainNode` 两者都不实现；`RedirectableNode : ProbeNode` 实现 `IRedirectable`），**从不针对真实的 `NodeDefaultViewModel`/`TreeDefaultViewModel`**。`CompileIdentityOwnershipTests` 用 `PlainNode` 钉住「不实现通知接口时汇合/重定向/状态码仍正确」。
- 并发契约由 `ParallelExecutionTests` 钉住（其中 `FanOut_CompilesToAParallelSegment` 是前置确认）：时间窗相交、上限为 1 时串行、分支只看得到扇出源载荷、**日志按真实时序**（因果交错：A 先记一行、等 B 记完再记第二行 → 断言 `A1 < B1 < A2`，成块合并必然读成 `A1, A2, B1`）、重定向取分支序最先。其中有的在串行引擎下必然失败（时间窗不相交 / `s0.Calls == 2`）。
- 日志 sink 与上限另由 `CompilerLogWriterTests`（`Core.Test`）钉住：writer 与 `Logs` 逐行同序、上限只裁内存（`0` = 只落 writer）、**writer 抛异常不改变运行**（吞掉并报 `LogWriteFailed`）、分支的 `Warn` 不置会话的 `RedirectRequested`；Agent 路径那条在 `Core.Extension.Test` 的 `WorkflowLifecycleFidelityTests.WithLogWriter_RoutesACompiledRunsLinesToTheHostsSink`。
- **没测**：`ControllerViewModel` 整个（`Examples/` 没有测试工程）；Agent 侧 `CompileWorkflow`/`GetCompileStatus`/`GetExecutionLog` 这几个工具；`ChainIndex`/`Offset`/`Segment.Id`/`Depth` 的值。（重定向上限 50 次那条路由 `RuntimeRedirectTests.RedirectLoopsExceedingLimit_AbortWithException` 钉住。）

## 八、编译图作为可序列化文档

`CompiledGraph` 本就是标准 VM（段 + `ObservableCollection`，自身不含 slot/link），所以**列表视图可以直接绑**（`Entries` → `BranchSegment.Options` → `ParallelSegment.Branches` 的嵌套模板）。序列化走 Core.Extension 的专用扩展 `CompiledGraphEx`：`SerializeCompiledGraph(graph, includeTree = false, options)` / `DeserializeCompiledGraph(json)`。

**两处实测约束：**

1. **一个节点就能把整棵树拖进 payload**：节点的 `Parent` 是可写的 `ITreeComponent`，以图为根加载还会得到**第二棵孤儿树**作为节点的 Parent；slot 的 `Targets`/`Sources` 同理会把**整个连通分量**拖进来。⇒ 快照模式按**声明类型**排除这两类（`typeof(ITreeComponent)`、`typeof(ObservableCollection<ISlotComponent>)`），经 `SerializationOptions.WithExcludedPropertyTypes` 落到既有的 `WritablePropertiesOnlyResolver` 上（默认空 ⇒ 树的往返逐字不变）。**按名排除会误伤**：`Parent` 在 slot 上指的是它的**节点**，那是前向需要的。
2. **枚举键会退化成 `long`**：实测钉在 `ComponentModelExTests.AnEnumInAnObjectMember_ComesBackAsItsNumber`，且 `TypeNameHandling.All` **也救不回来**。静态分支靠两边都退化相等；**动态分支在运行期重新解析出真枚举、与还原出的 `long` 永不相等** ⇒ 那条分支会像「没有下游」一样结束。⇒ `BranchSegment`/`BranchOption` 各带一个「键的类型名」侧信道（**只在键是枚举时**记录），在 `[OnDeserialized]` 里用 `CompileKeyNormalizer` 归一化。用 `[OnDeserialized]` 而不是生成的 setter：后者在编译器赋值时就会触发，加载时也可能早于类型名成员被读到。越界数字保持为未定义枚举值、类型名解析不到就原样保留，都不抛。

**两种模式的代价**：默认**快照** = 段结构 + 每个节点自身的状态，**不可回灌**（还原节点无 `Parent` ⇒ 几何不再按缩放坍缩、移动不再标脏）；`includeTree: true` = 保留外向引用、可回灌，但 payload ≈ 整棵树 + 连通分量。两种模式下**还原节点的 `RuntimeId` 都是新的，还原图也没有绑定表**（绑定表是运行期状态，不进归档）⇒ `TryGetCompileInfo` 对所有还原节点返回 false、Order = -1。

**列表视图有两条路**：嵌套模板直接绑 `Entries` / `Options` / `Branches`；想一次看到整张结构就用 `CompiledOutline.Of(graph)`（Core 的纯函数 → `Depth`/`Kind`/`Label`/`Nodes`，段类型词 `Execute`/`Branch`/`Parallel` 与 Agent 侧那份投影一致）。图在编译后冻结，所以拍平只需算一次。demo 的 Avalonia 侧栏已按后者做了一个面板：控制器编译后**推**给树（`TreeViewModel.RefreshCompiledStructure`，与 `Run` 推 `BeginWorkflowRun` 同一约定 —— 树不订阅控制器的属性变化），**其余六家只差同一段 XAML**。

**验证强度**：数据通路有单测（编译经控制器命令 → 填充树上的列表、重编译替换而非追加）；XAML 绑定由 Avalonia 的编译绑定在**构建期**校验；**像素层未验** —— demo 的交互无法用合成输入驱动（实测两次点击仍到不了 Avalonia 的输入管线，`Run` 始终置灰），面板显示仍需人眼。

**端到端「还原后的图能跑」已验**：`CompiledGraphSerializationTests.ARestoredGraph_DynamicallyRoutesOnItsEnumKey` —— 一张**动态 + 枚举键**的分支图，序列化→反序列化→`RuntimeEngine.RunAsync` 仍路由到正确那一支。判别性：去掉 `BranchOption` 的 `[OnDeserialized]` 时它失败，日志为 `Branch 'Low' has no downstream node; the run ends.`（还原的选项键还是 `long`，一个都不匹配）。

## 九、日志 sink 与上限（`ILogWriter`）

- `ILogWriter.Write(string)`（**同步** —— `Log/Error/Warn` 是 `void`，改签名是破坏性）+ `DelegateLogWriter` + `TextWriterLogWriter`（`For(path)`：append、UTF8 无 BOM、每行 flush；**谁开的文件谁 Dispose**，借来的 `TextWriter` 不动）。
- 配置点：`RuntimeContext.LogWriter` / `MaxRetainedLogs`（**具体类成员，不进 `IRuntimeContext`** —— 加成员会破坏外部实现）；Agent 侧由 `WorkflowAgentScope.WithLogWriter` 承载（那个会话是工具内的局部变量，不经 scope 根本配不到）。
- **writer 抛异常不改变运行**：`AppendLog` 吞掉并报 `LogWriteFailed`。不吞的话异常会逃出节点帧、被引擎当成重定向请求 —— 诊断不得改变控制流（同 `AgentPipeline` 隔离 stage 的立场）。
- 上限默认 `null` = 不限：唯一读者是 Agent 工具（整份进结果 JSON），默认裁剪会静默改变模型看到的内容；`0` + writer 即「只落文件」。

## 十、可选能力契约：暂停 / 观察 / 重试 / 结构化错误 / 补偿

暂停 / 观察 / 重试 / 结构化错误 / 补偿是**彼此独立**的契约，一家一个接口。契约全在 `Runtime/Contracts/`，默认实现在 `Runtime/Model/`（一族的委托适配器一个文件，照 `LogWriters.cs` 的先例）；配置点一律是 `RuntimeContext` 的**具体类成员**，不进 `IRuntimeContext`（加成员会破坏每个外部实现，`MaxParallelBranches`/`LogWriter` 已是先例）。**不配置 = 默认行为逐字不变**：没有日志行、没有多一次 `await`、每个节点派发次数照旧。

| 契约 | 轴 | 挂点 | 配了会多出什么 |
|---|---|---|---|
| `IExecutionGate` | 暂停 | `DriveAsync` 顶部 | `Status` 出现第四个值 `"Paused"` |
| `IExecutionObserver` | 可观测 | run 起止 / 每节点 / 每分支 | 一行不写日志的观察流（`ExecutionObservation`） |
| `INodeRetryPolicy` | 异常→重试 | `DriveAsync` 的 catch 内 | `[Retry n]` 日志行 |
| `IExecutionErrorSink` | 结构化错误 | 引擎每次记错误处 + 节点自己调 `ErrorAsync`/`WarnAsync` 时 | `ExecutionError` 记录（取消也送一条，带 `ExecutionReportLevel`，见 §六） |
| `IExecutionCompensation` | 补偿 | `RunAsync` 的 finally，逆序 | 失败/取消收尾时的逐节点回调 |

**解析点只有一个**：`RuntimeEngine.Session(IRuntimeContext)`。扇出里节点拿到的是 `BranchRuntimeContext` 门面，能力必须透过它的 `Session` 去取 —— 直接 `context as RuntimeContext` 会在扇出里静默失效。它**递归**拆门面：嵌套扇出的内层拿到的是套着外层门面的门面，只拆一层会让内层的门/观察者/重试/检查点在最宽的地方静默失效（`ExecutionGateTests.AClosedGate_AlsoHoldsANestedFanOut` 钉住）。判别测试：把解析改回裸转型，`AClosedGate_AlsoHoldsTheBranchesOfAFanOut` 失败（「门关着，两条分支都跑了」）。

其余几条容易记错的：

- **重试不是新一轮**。`Attempt` 数的是过图的趟数，同时是产物表的戳（`RuntimeContext.cs` 的 `_outputs` 与 `CollectGroupedInputs`），重试绝不碰它；重试只对**抛出的异常**生效，节点自己 `Error()`/`Warn()` 是刻意的重定向请求、不重试（`RuntimeEngine.NextRetryAsync` 先看 `RedirectRequested`）。
- **`ExponentialBackoffRetry` 的 `maxAttempts` 是总尝试次数（含首次）**：实现用 `RetryNumber >= maxAttempts`（`RetryNumber + 1 >= maxAttempts` 会少给一次，与文档矛盾）。重试测试钉住这条。
- **补偿看的是整轮、不是单趟**。列表是 `RuntimeContext.CompletedThisRun`（按驱动序、每节点一条、重跑移到末尾），只有 `ResetOutputs` 清它 —— 重定向跳过的前缀只被驱动过一趟，若按趟清就永远补偿不到它。`ExecutionCompensationTests.AfterARedirect_...` 钉住这条（顺序 `r, s1, x, s0`）。
- **取消只进 sink，不进日志**：宿主自己停的运行不是失败，写一行 `[Error]` 会让以后读 `Logs` 的人以为出过错。`RunOutcome` 才是把 `"Stopped"` 拆成 Failed / Cancelled 的那个成员（`RunOutcome.Unknown` = 取消之外没跑完，例如异常穿出 `RunAsync`）。
- **观察者与 sink 抛异常都不改运行**（各留一行日志）；补偿器抛异常不掩盖原始失败、也不中断其余节点；重试策略抛异常当作「不再试」。

**决定走向的宿主契约，失败都与节点体同一套纪律（记 Error → 重定向或结束）**：`ResolveRouteKey` 与 `ResolveRedirectAsync`。少了它，宿主实现一抛异常就穿出 `RunAsync`、`Status` 停在 `"Running"`（会话谎称还在跑），或被空 catch 吞掉、节点被**无声跳过**。`EngineHostContractFailureTests` 的前两个用例分别钉住；重定向上限那条路补 `Status = "Stopped"`，由 `RuntimeRedirectTests.RedirectLoopsExceedingLimit_AbortWithException` 覆盖。`IRuntimeAware.AttachRuntimeContext` **不在这条纪律里**：它只是通知，抛异常写一行日志后节点体照常执行（`EngineHostContractFailureTests.AnAttachThatThrows_OnlySkipsTheNotification_TheRunContinues`）。

**注释风格**：`CompilerEx` 的 `internal`/`private` 成员上仍是英语 `///`（`RuntimeEngine` 里那几个老私有方法、`BranchRuntimeContext` 整份），新写的行按手册 §二 用中文 `//`，文件里两种并存。

## 十一、检查点与恢复

一个契约 + 一个 DTO + 一个默认实现，全在 `CompilerEx/Runtime/`；落盘实现（JSON 与文件）在 `Core.Extension` 的 `CheckpointEx.cs`（与 `CompiledGraphEx` 同一种处境：命名空间属 `VeloxDev.MVVM.Serialization`，物理在 Extension 项目）。

| 件 | 位置 | 说明 |
|---|---|---|
| `IExecutionCheckpointStore` | `Runtime/Contracts/` | `SaveAsync` / `LoadAsync`。一个 store 一个运行，只存「最后一次」；`LoadAsync` 是宿主自己调的，引擎不会去读 |
| `ExecutionCheckpoint` | `Runtime/Model/ExecutionCheckpoints.cs` | `RunId` / `Attempt` / `ActiveRedirectTarget` / `Data` / `Outputs`（节点键 → 产物）/ `Shape`（指纹） |
| `InMemoryCheckpointStore` | 同上 | 默认实现，保留对象图本身 |
| `CheckpointEx` + `FileCheckpointStore` | `Src/Extensions/VeloxDev.Extensions.Execution/CheckpointEx.cs` | JSON 往返 + 文件 store（临时文件 + 刷盘 + 原子替换；损坏文件抛 `InvalidDataException`） |

- **落盘是原子替换**：`FileCheckpointStore.SaveAsync` 写同目录临时文件、`Flush(true)`、再 `File.Replace`/`Move`；崩溃或并发读只看到上一次完整保存的文档或本次完整保存的文档。`LoadAsync` 在文件缺失/空时返回 `null`，非空但解析失败抛 `InvalidDataException`（损坏不是「没保存过」）。
- **一条路径只服务一个 run**：`ExecutionCheckpoint.RunId` / `RuntimeContext.RunId` 由引擎赋值（新 run 生成，恢复沿用检查点，显式不一致在动会话前抛）。`FileCheckpointStore` 可带 expected run id，保存/加载时拒绝别的 run；首次保存把 id 原子写进 `<path>.run` sidecar。跨进程用 `<path>.lock`（`FileShare.None`，默认 5 s 可配置超时）串行化同路径的读写；同路径不同 run 的保存/加载被拒绝，同一 run 的并发由锁串行。expected-id store 接受无 `RunId` 的旧检查点并归一化。
- **节点的效果键**：`IIdempotentTaskContext.CurrentIdempotencyKey`（可选接口，`IRuntimeContext` 未扩）在每次驱动前设为 `RunId:Order`；重试、重定向、恢复/重 Key 都稳定，分支门面各自持有。引擎仍是至少一次；节点按这个 key 去重副作用才能得到“效果恰好一次”。
- **运行/节点超时**：`IRuntimeTimeoutCapabilities`（`RunTimeout` / `NodeTimeoutPolicy`）由 `RuntimeContext`/`BranchRuntimeContext` 实现。运行超时以 `RunOutcome.TimedOut` 收尾（不是 `Cancelled`），仍走错误汇、补偿与 checkpoint；节点超时抛 `TimeoutException` 进入既有重试/失败路径。不配合取消的任务不会被强杀：引擎到点停止等待并观察放弃的任务，它可能继续到自然结束。
- **可观测聚合**：`ExecutionMetrics` 实现 `IExecutionObserver`，聚合 run/node/branch、成功/失败/重试、活跃节点、耗时与最后 outcome；`Snapshot()` 并发安全。observer 事件只覆盖节点失败，router/redirect 失败明细需要接 `IExecutionErrorSink`。
- **效果账本**：`IdempotencyLedger` 提供线程安全 `IsCompleted` / `TryBegin` / `MarkCompleted` / `Abandon`，可选文件持久化（原子写、损坏抛 `InvalidDataException`）。只对使用它的节点成立效果级 exactly-once；引擎仍是至少一次，文件账本假设单写者、无跨进程锁。
- **保存失败不停止运行；恢复是至少一次**：`SaveCheckpointAsync` 失败只写一行日志，运行继续；恢复会重驱最后成功保存之后的节点，包括那次保存失败的节点。节点副作用必须幂等，不能把「已执行」当成「已落盘」。
- **检查点节流**：`RuntimeContext.CheckpointInterval`（默认 1）每 N 个完成节点保存一次。扇出组边界与 `Completed` 结束强制保存；取消/失败不强制——它们可能停在半组，强制会把半组产物写成恢复点。恢复从最后一次周期保存开始，重驱窗口 ≤ N + 停止点后的尾部。
- **快照的节点键是索引的**：`Snapshot` 用 `CheckpointKeys`（引用比较）O(1) 取键，`Shape`/`Types` 一次运行算一次并共享；没有索引时每份快照按节点线性扫描，大图会退化成 O(n²)。
- 配置点是 `RuntimeContext.CheckpointStore`（具体类成员，同其它能力）；恢复入口是 `RuntimeEngine.RunAsync(graph, context, ct, resumeFrom)` 的**第四个参数**（可选，老调用点不受影响）。
- **保存**在 `DriveAsync` 里每次「成功驱动」之后（`Snapshot()`），**但扇出分支内部不保存**：`context is BranchRuntimeContext` 时跳过，整组结束由 `RunParallelAsync` 在组边界保存一次（`context.PendingRedirectTarget` 非空时不写）。所以**半途被取消的扇出没有恢复点**，恢复会重驱整组；失败的那次同样不写 —— 恢复会重新驱动那个节点。
- **跳过按节点、不按 Order**：`RunGraphAsync` 多带一个「已完成节点集合」。用 Order 阈值在扇出里是错的 —— 几个分支的 Order 交错，一个阈值会连带跳过没跑过的兄弟（这与重定向的按 Order 跳过不同：那是「契约保留前缀」，一刀切本来就是它的语义）。该集合只作用于恢复的那一轮，一旦发生重定向就交回按 Order 的旧规则。
- **恢复的那一轮原样沿用检查点里的 `Attempt`，不是加一**：产物表按 `Attempt` 盖戳，加一等于把铺回去的产物降级成陈旧产物，汇合点立刻读不到它们（`Resuming_SkipsWhatTheCheckpointRecords_...` 钉住）。此后的重定向照旧一轮加一。
- **形状不符直接拒**，而且在动会话之前抛 `InvalidOperationException`（`Status` 仍停在 `Idle`，不是谎称在跑）—— `RequireSameShape`。
- **节点键**是 `RuntimeId`（节点实现 `IRuntimeIdentifiable` 时）；没有时用 `类型名#序号`，测试探针也能用。**序列化往返过的图**（还原节点的 `RuntimeId` 全是新的）默认被拒 —— 那些确实是不同的节点对象，把旧产物喂给它们就是猜；**要接上就显式迁移**：`ExecutionCheckpoint.Rekey(place, graph)` 按**位置**重新归档（先核结构：节点数与**节点类型**的驱动序都要一致，`Types` 是为此新加的成员），返回一份新的检查点（保留 `RunId`），引擎的形状核对随之通过。这就是崩溃恢复的形状（存盘 → 重载图 → 接着跑），`Src/Test/Unit/Extensions/VeloxDev.Extensions.Test/Serialization/ExecutionCheckpointMigrationTests.cs` 钉住：原样传被拒、re-key 后通过且已完成节点被跳过。
- **`IGroupData` 归一化**：`Snapshot()` 把载荷与产物里的 `IGroupData` 换成**以节点键为键的普通字典**。节点引用写不进文件，而且序列化会顺着它把整棵树拖进去（与 `CompiledGraphEx` 排除 `Parent` 同一个坑）。运行中的对象不动，只换快照里那一份。
- **数字不保类型（实测）**：载荷是 `object`，归档格式按设计把 primitive 写成裸 JSON 值、把 enum 写成底层整数 ⇒ `int` 回来是 `long`、`float` 是 `double`，没有设置能救（`CheckpointEx` 的 remarks 写明这是格式的形状，不是缺陷）。引擎自己的字段精确；`InMemoryCheckpointStore` 没有这个缺口。三个 TFM 里 `KeyValuePair` 也没有 `Deconstruct`，遍历产物表要显式取 `Key`/`Value`。
- DTO 是**纯数据**，所以不走 `ViewModelSerializer` 的公开序列化面（那一面约束在 `INotifyPropertyChanged`，是为 VM 写的）：它用 `[Archivable]` 加入归档格式，再由 `VeloxJsonSerializer` 直接读写（`CheckpointEx.cs` 的 `SerializeCheckpoint` / `DeserializeCheckpoint`）。

测试：`Src/Test/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/CompilerEx/ExecutionCheckpointTests.cs` + `Src/Test/Unit/Extensions/VeloxDev.Extensions.Test/Serialization/ExecutionCheckpointSerializationTests.cs` + `Src/Test/Industrial/VeloxDev.Industrial.Tests/Persistence/CheckpointDurabilityTests.cs`（原子替换、损坏/截断、并发读写、大文档）、`CheckpointVersionTests.cs`（版本拒绝/归一化）、`CheckpointRecoveryTests.cs`（保存失败后的至少一次重驱）、`CheckpointIntervalTests.cs`（节流/最终保存/重驱窗口）、`CheckpointRunIdentityTests.cs`（RunId/锁）、`CheckpointCrashRecoveryTests.cs`（真实 kill 后恢复）、`CheckpointSchemaMatrixTests.cs`（旧/当前/更高版本文档矩阵）。判别用例是「半途停 → 恢复」：断言既要求没跑过的分支被驱动，也要求**被跳过的那个节点在汇合点里仍读得到它当初的产物**。

**demo 侧已接**：门与检查点需要人手动触发（其余能力在运行里自己生效），所以它们在 demo 里有可点的东西 —— `WorkflowDemoSession.Gate` 交给每一轮运行、`HasCheckpoint` 给按钮判可用；`ControllerViewModel` 因此有了 `ResumeCommand`（`Run`/`Resume` 共用 `DriveAsync`，`CheckpointSource` 由会话注册且是 `internal`，所以不进序列化）。**七家 demo 都有**一块「运行控制」（Pause / Resume / 从检查点继续）：Avalonia / WPF / WinUI / MAUI / Blazor / Jalium 放在各自宿主外壳的侧栏，WinForms 放在 `Form1` 的工具栏（与「停止工作流 / 重置示例」同一排）。**放在外壳而不是节点卡上**：门与检查点是**会话级**的，而节点卡（如 WinForms 的 `Controls/WorkflowNodeCard.cs` 的 `BuildController`）上下文只有节点 VM，要够到会话得顺着 `Parent` 往上爬。`ConfigureRun` 每次都 `Gate.Resume()`（一轮运行不带着上一轮的暂停开始）⇒ **「运行前先暂停」不成立**，暂停只能在运行中途按（也正是 UI 的用法）；会话的暂存目录可指定（`Create(scratchDirectory)`）—— 并行测试各自一个目录，否则日志与检查点这两条**固定路径**会互相踩。

## 十二、重定向与分支的四处边界

1. **目标落进（嵌套）分支内部时，分支照进、只跳「目标之前」的节点。** `RunBranchAsync` 不整分支跳过：分支一律进，跳节点交给「**目标之前不驱动**」这条统一规则；路由器的驱动条件是 `target < routerOrder` —— 目标在路由器之后（含落在分支内部）时，路由器属于保留前缀、**不再驱动**。写成 `routerOrder < t` 会把「目标落在分支内部」误判成「整条跳过」，那一趟**一个节点都不会重跑**（实测：日志有 `Redirecting to compile state #3 …`，第二趟零驱动，运行照样 `Completed`）。`RuntimeRedirectTests.RedirectIntoABranch_EntersIt_AndDrivesFromTheTargetInside` 是判别测试：目标在分支内被驱动 2 次。demo 的回退目标 `Generate Dataset` 就落在分支内部，正是这条的实例。
2. **一条分支的所有选项都通向的节点，只会被编进其中一个选项。** demo 里 `Publish` 挂在三个报告节点之后 ⇒ 编译器把它编进遍历时先遇到的那个选项（实测它的 order 11 只属于 `Zero` 选项）⇒ 路由到 `Low` 的那一轮它根本不跑。想「分支之后再收拢」的步骤，得放到分支**之前**。
3. **报错的驱动记 null；接受回退的那一趟在请求点结束。** 报错本身仍把这次驱动记成 `null`（§六），但一旦回退目标被接受，`RunExecuteAsync` 立即跳出、`RunGraphAsync` 不再驱动后续 entry ⇒ 尾巴**不会**再收到这一趟的 null。回退被拒绝（返回 `null` / 目标不在上游）时链条照常继续，尾巴才拿到 null —— demo 脚本里「空载荷就记一行 warning」的分支仍然覆盖后者。
4. **跳过前缀时要把前缀的产物补回 `Data`。** 目标读的是链式 `Data`，不是产物表；只跳过不补，目标拿到的是上一趟结尾留下的 null（往往正是报错节点写下的）。真实节点会在第二趟直接失败，之后每趟都回退、直到 50 次上限 —— demo 的 `Generate Dataset` 就是实例（实测：真实 Python 下第二趟输入为 null，`d.get` 抛异常，audit 每趟只看到 0 个样本）。stub 测试曾把这条盖住，因为 `StubPythonHelper` 不看输入。实现：`RuntimeContext.TryGetRegisteredOutput` 读上一趟登记的产物；`RuntimeEngine.RunExecuteAsync` 在 `order < target` 的跳过分支里按驱动顺序写回 `context.Data`；`RunBranchAsync` 在路由器被跳过（目标在它之后，或目标就是它）时写回路由器的产物。目标若是图的首节点、没有前缀可恢复，`RunAsync` 在每趟重定向开始时先把 `Data` 重置为这一轮的 seed（`passSeed`）。守卫：`RuntimeRedirectTests.RedirectTarget_ReceivesTheSkippedPrefixsOutput_NotTheLastPassesNull`、`RedirectIntoABranch_RestoresTheRoutersOutputAsTheBranchesPayload`、`RedirectToTheFirstNode_ReplaysTheRunsSeedPayload`，以及 `DemoGraphTests.TheRedirectPass_HandsTheGeneratorTheTickersPayloadAgain`。

## 十三、未做

| 未做 | 说明 |
|---|---|
| 只编译的两个工具纳入闸门 | Agent 侧的 `CompileWorkflow`/`CompileNodeResult` 会写节点编译身份却不受 `WithAllowNodeExecution` 约束 —— 属 `VeloxDev.Extensions.Agent` 模块 |
| 编译执行时补 `Sender`/`Receiver` | 第五节的不对称仍未消 |
| `ExecuteCommandOnNode` 的完成语义 | Agent 侧它同步返回、不等完成，而同族的 `ExecuteNode` 会等 `Exited` —— 属 Extension 模块 |
| 七家 demo 的运行控制**在像素层仍未验** | 七家的控件与处理器都已接上，但**点下去的样子**没人看过：除 Avalonia 外合成输入进不了输入管线（已实测），而且这七处是七种 UI 栈（两家还是命令式搭界面）⇒ 只能人眼验。**依据**：WinForms 的控制器按钮在节点卡 `Controls/WorkflowNodeCard.cs` 的 `BuildController`（Compile/Run/Stop/Close），**不在** `Form1.cs` 的 `ReloadExecutionLog`（日志刷新） |
