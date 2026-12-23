# WorkflowSystem 运行期线程池

运行可以显式把节点体交给线程池；框架自己的接缝仍回到宿主上下文。入口是 `WorkflowEngine.RunAsync`（内部转发 `RuntimeEngine.RunAsync`）与 `WorkflowRunOptions`（`Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Execution/WorkflowRunOptions.cs`）。`Threading` 缺省为 `ExecutionThreading.Inline`；四参数重载转调 `options: null`，行为与 Inline 相同。

## 契约

- `ExecutionThreading.ThreadPool` 的含义是「框架可以把节点体并发跑在线程池上，节点作者负责线程安全与 UI marshal」。没有逐节点标记、没有能力探测、没有 `Task.Run` 默认。
- 并发上限：`WorkflowRunOptions.MaxParallelBranches` 与会话 `IRuntimeServices.MaxParallelBranches` 同时存在时取较小者，都缺省时线程池用 `Environment.ProcessorCount`；同一有效值也限制执行器的批次大小（Inline 下同样生效，`1` 即串行化扇出）。
- 只有 `DefaultNodeDriver` 的节点体（`ReceiveAsyncViaEngineAsync`）经过 `ThreadPoolScheduler.RunAsync`；`ReceiveWithTimeoutAsync` 的 `Task.Delay` 与 `Task.WhenAny` 留在调用者上下文。

## 宿主上下文

- `RuntimeEngine.RunAsync` 在第一个 await 之前取 `SynchronizationContext.Current`，交给 `ThreadPoolScheduler._captured`。节点体进入 `Task.Run` 时清空同步上下文，返回前恢复。
- 回到宿主的接缝：驱动后续（`SetResult` / `RegisterOutput` / 重试 / 观察 / 检查点保存）、`RuntimeEngine.ObserveAsync` / `ObserveComponentAsync`（`DispatchIfNotOnCaptured`）、`RuntimeEngine.SaveCheckpointAsync`、`NotifyErrorAsync`。
- 节点自己调 `ErrorAsync` / `WarnAsync` 时，`RuntimeContext.ReportNodeAsync` 经 `ThreadPoolScheduler.DispatchIfOffloaded` 把 sink 记录送回宿主；`BranchRuntimeContext` 的同类调用由会话方法收口。`Log` / `Set` / `TryGet` 自带锁，仍在池上执行。
- 捕获上下文为 null 的宿主（无 UI）直接在当前线程执行回调；线程池行为照常。
- **Inline 整趟留在宿主上下文**：`RuntimeEngine`、`GeneralGraphExecutor`、`DefaultNodeDriver`、`TransactionCoordinator` 与信号分派不带 `ConfigureAwait(false)`，节点体、后续节点、观察、检查点保存与输出登记都在调用方捕获的上下文上执行；宿主上下文为 null 时按普通异步续体运行。Agent 的 `StartCompiledWorkflow` 从编组到 UI 的工具调用里启动后台运行，后续节点同样回到 UI 上下文。
- 节点 helper 自己用 `ConfigureAwait(false)` 或脱离宿主线程执行时，其自有代码由节点作者负责；框架接缝只在 ThreadPool 模式经 `ThreadPoolScheduler` 回捕获上下文。写绑定属性的节点 helper 在 `Install` 时记下宿主上下文，整段节点体投回去（`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/UiDispatch.cs`；`PythonHelper` / `TimerHelper` / `EnumSelectorHelper` 都走它）。

## 边界

- 取消与超时只放弃已交给线程池的节点体，不重驱；`GeneralGraphExecutor._executions` 仍按 `(NodeKey, RegionPath, Iteration, PassEpoch)` 防重驱。
- `Task.Run` 的异常沿原有 await / 重试 / 失败路径回到驱动。
- 调度器挂在运行入口的异步流上（`ThreadPoolScheduler.Current`，`AsyncLocal`），对任意 `IRuntimeContext` 生效，不扩 `IRuntimeContext`；自定义 context 的节点自报记录能否回宿主取决于它的 `IRuntimeState.ReportNodeAsync` 实现。
