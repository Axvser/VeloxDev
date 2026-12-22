# MVVM — 架构

> 运行期：`Src/Core/VeloxDev.Core/MVVM/`，契约在 `Src/Core/VeloxDev.Core/Interfaces/MVVM/`（`IVeloxCommand.cs` + 一组可选扩展接口 `IVeloxCommandCompletion.cs` / `IVeloxCommandStatus.cs` / `IVeloxCommandResult.cs` / `IVeloxCommand{TParam,TResult}.cs`）。
> 生成器：`Src/Generators/VeloxDev.Core.Generator/`。**下文不带路径的文件名都指这个目录**：`Writers/MVVMWriter.cs`、`Writers/CommandWriter.cs`、`Base/Analizer.cs`（配置读取与代码模板在它的 `MVVM*` 部分）。它们**不在本模块目录下**，别在 `MVVM/` 里找。

---

## 一、这个模块是什么，不解决什么

**是什么。** 两件互不依赖的事被放在了同一个命名空间：

| 半边 | 归谁 | 本质 |
|---|---|---|
| 命令的**运行期语义** | `CommandPipeline{TParam,TResult}.cs`（管道本体：队列/锁/并发/事件）+ `CommandEventArgs.cs` / `CommandEventArgs{TParam,TResult}.cs` / `CommandEventType.cs`；`VeloxCommand.cs` 只剩兜底面形状的构造与工厂 | 一个比 `ICommand` 重得多的实现：**上限并发 + 排队 + 强制锁 + 一组生命周期事件 + 可取消的异步执行** |
| 命令的**可等待**与**忙碌读模型** | `CommandCompletion.cs` + `Interfaces/MVVM/IVeloxCommandCompletion.cs`、`IVeloxCommandStatus.cs` + `VeloxCommandExtensions.cs` | **故意不放进 `IVeloxCommand`** —— 往接口上加成员会打碎仓内几个手写实现方（`Src/Test/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/Support/WorkflowTestKit.cs` 的 `StubCommand`、`WorkflowSystem/SlotEnumeratorTests.cs` 的 `StubCommand` / `TrackingCreateSlotCommand`、`WorkflowSystem/CompilerEx/ProbeNodes.cs` 的 `TestCommand`）以及所有库外实现方，而 `net461`/`netstandard2.0` 上没法用默认接口成员兜底。见 §九 |
| 集合属性的**订阅兜底** | `ObservableCollectionTracker.cs` | 一个静态去重订阅器，用来补「字段初始化器绕过 setter」这个洞 |
| 两者的**声明方式** | 生成器（`MVVMWriter` / `CommandWriter`）+ 标注特性 | `[VeloxProperty]` / `[VeloxCommand]` —— 都只是**给生成器看的信号**，运行期不认识它们 |

**不解决什么（这些边界常常被误以为在模块内）：**

| 不在模块内 | 实际归谁 |
|---|---|
| 属性变更通知的实现本身 | 生成器**只在没人提供时才自举**：基类链上没有 `PropertyChanged` 事件、宿主框架也没给，它就自己补事件 + `INotifyPropertyChanged` / `INotifyPropertyChanging` 接口 + `OnPropertyChanged(string)` / `OnPropertyChanging(string)` 虚方法（`Writers/MVVMWriter.cs` 的 `ConfigurePropertyNotificationInfrastructure` 决策、`GenerateBaseInterfaces` 接口、`GenerateBody` 事件与虚方法落笔）。**所以不继承任何基类也能编译** —— 产物依据：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/MCP/McpStatusViewModel.cs`，该类 `Symbol.BaseType` 是 `object`，产物里自带了事件与对应的虚方法。基类已提供时生成器只发 `OnPropertyChanging(...)` / `OnPropertyChanged(...)` 的**调用**（`Examples/MVVM/WPF/Demo/ObservableViewModelBase.cs` 就是这种情形） |
| 视图模型之外的「命令参数校验」 | 只有 `canValidate: true` 时才生成 `private partial bool CanExecute{名}Command(<参数类型> <源形参名>);`。**参数类型跟随命令**：非 `object?` 的参数生成 `P`，`object?` 的仍生成 `object?` —— 所以校验钩子改强类型只影响「具体类型形参 + canValidate」这种组合，库外是实现者要改签名的破坏性变更。该声明带 `private` 修饰符且返回非 `void` ⇒ **必须写实现体，不写就是 CS8795**（最小复现验证过）。`canValidate: false` 时传的是按形参个数生成的恒真谓词（单参形如 `_ => true`、多参形如 `(_, _) => true`，`CommandWriter.BuildSpec` 的 `alwaysTruePredicate`），**不是 `null`** |
| 集合变更的**语义**（谁加了谁） | `ObservableCollectionTracker` 只负责「订上」；语义在生成器发的 `OnItemAddedTo{名}` 等 `partial void` 里（`Analizer.GenerateCollectionMembers` 的两份模板） |
| 平台适配 | **零适配器**。`VeloxCommand` 实现的是 `System.Windows.Input.ICommand`，XAML 绑定不需要任何平台代码 —— 这是它跟 `TransitionSystem` / `WorkflowSystem` 最大的结构差异（那两个有各家 `adapters/`） |
| 跨线程编组 | 默认不解决。管道全用 `ConfigureAwait(false)`（`CommandPipeline{TParam,TResult}.cs` 的 `AwaitResultBodyAsync`、`AwaitVoidBodyAsync`、`ExecuteAndWaitWithTokenAsync` 等），**不还原同步上下文**；普通完成事件在触发线程内联发，外部取消的 Canceled/Exited 在各自执行的串行 lane（ThreadPool）上发，设了 `EventContext` 才 Post 到目标上下文 |

---

## 二、VeloxCommand 相对 `ICommand` 多了什么，以及状态机

**多出来的四件事**（都不在 `ICommand` 里）：

1. **并发上限**：构造时给 `semaphore`（默认 1）。超过上限的调用**不丢弃**，而是进 `_pendingQueue` 排队。
2. **队列控制**：`Lock` / `Unlock` / `Interrupt` / `Clear` / `Continue` / `ChangeSemaphore`（各带一个 async 孪生，同步版经 `ObserveFault` 投递并观察异常；`Execute` 走 `ExecuteCore(item, throwOnDisposed: false)` 的丢弃路径，已 Dispose 时静默返回，不在竞争路径挂故障观察续体）。
3. **取消**：内部给每个 item 配 `CancellationTokenSource`，`Interrupt` / `Clear` 靠它打断正在跑的命令。
4. **一组生命周期事件**（`CommandEventType`），每个带 `CommandEventArgs`。

**一次 `Execute` 的完整状态机**（`ExecuteCore` → `ExecuteCoreAsync` → `FinishExecution` / `OnExecutionCompleted`；均指 `CommandPipeline{TParam,TResult}.cs`）：

```
Execute(p)
  └ Created                                   ← 无论后面发生什么, 这个先发
     └ TryEnterStateLock()（先 Wait(0)，竞争时阻塞 Wait(_disposeCts.Token)；不建 async 状态机）
        ├ 被 Lock 挡下                     → Refused
        ├ pending 为空且 active 有空位      → 进 _active, 记 StartNow
        └ 否则                             → 进 _pendingQueue, 记 Enqueued
        Release()
     ── 以下全在锁外 ──                            ← RaiseCommandEvent 调的是用户 handler,
        ├ Refused  → Cts.Cancel + Canceled + 释放 Cts → return   (不进 _active)
        ├ Enqueued → Enqueued
        └ StartNow → `_ = ExecuteCoreAsync(item)`
        Notify()
ExecuteCoreAsync(item)   (fire-and-forget, `_ = ...`)
  ├ Started
  ├ 同步完成的命令体直接走 GetAwaiter().GetResult()；未完成的走 AwaitResultBodyAsync / AwaitVoidBodyAsync
  ├ Completed / Canceled（OCE）/ Failed ← 用 item.TryClaimTerminal(...) 抢占唯一终态
  └ FinishExecution → OnExecutionCompleted（状态门同步进入，无 async 慢路径）
       ├ _active.Remove(item) + _busyCount--
       ├ Exited（Started 已到达才发；有外部取消 lane 时排在该 lane 队尾）
       ├ 有排队项且未锁 → TryStartPendingAsync：每次只出队一个（Dequeued/Started）→ 循环继续排空
       └ 无排队项 → RaiseCanExecuteChanged；最后 CompleteSinks + item.TakeCts()?.Dispose()
```

- **`CanExecute` 与节流无关**。它只读谓词与 `_isForceLocked`（`CanExecuteCore`），**不看 `_active.Count`**。所以「队列满了」不会让按钮变灰 —— 想把「忙」反映到 UI，只能自己调 `Lock()`（它才写 `_isForceLocked`），或者读 §十一 的忙碌读模型。
- **`Notify()` 在 `ExecuteCore` 的末尾**：`Execute` 返回前 `CanExecuteChanged` 一定发过一次，**哪怕这条命令只是进了队列**。
- **同一次执行最多只有一个终态事件**（`Completed` / `Failed` / `Canceled` 三选一）。`CommandEventArgs._terminalState` 低两位存终态，高位存 `EventBusy` / typed 参数 / `EventBusyWaiter` / `ExternalCancel` / `StartedReached` / `EnqueuedPending` 标志。`TryClaimTerminal` 与 `TryClaimExternalCancel` 用 CAS 抢占终态；`Interrupt`/`Clear` 在 `_stateLock` 内用 `TryClaimExternalCancel` 声明取消并登记 per-execution `ExecutionEventLane`，同时把 Canceled 事件副本入队（`Clear` 的排队项依次入队 Dequeued、Canceled），释放锁后才 `Cts.Cancel()`。外部取消的 Canceled/Exited 由 lane 在 ThreadPool 上 FIFO 串行投递；`OnExecutionCompleted` 把 Exited 排到该 lane 的 Canceled 之后，因此同一次执行事件严格有序，阻塞 handler 只推迟本次执行自己的后续事件。`RaisePreTerminalEvent`（Enqueued/Dequeued/Started）用 `EventBusy` 与外部取消竞争：要么在 lane 启动前完整跑完，要么看到终态已声明而被抑制。`StartedReached` 置位后才发 Exited。正常完成不建 lane、不查字典。
- **异步命令体的续跑总在线程池**：`AwaitResultBodyAsync`/`AwaitVoidBodyAsync` 通过 `AsyncContinuationTask`（`Task.ContinueWith` + `TaskScheduler.Default`）等待任务，任务已完成也不在调用线程同步重入事件。
- **`ExecuteCoreAsync` 是 fire-and-forget**（`ExecuteCore` 与 `TryStartPendingAsync` 里的 `_ = ExecuteCoreAsync(...)`）：`Execute`/`ExecuteAsync` 返回时命令**可能还没跑**（排队中）或**刚跑完**。要等结果不要用 `Completed` / `Exited` 自己配对（那两条「不进 `ExecuteCoreAsync`」的路径不发 `Exited`，会永久挂起）—— 用 `ExecuteAndWaitAsync`，见 §九。

---

## 三、谁拥有状态（唯一写者）

| 状态 | 门 | 唯一写者 |
|---|---|---|
| `_active`（正在跑的） | `_stateLock` | `ExecuteCore` 加、`OnExecutionCompleted` 减、`InterruptAsync` / `ClearAsync` 清空 |
| `_pendingQueue` | `_stateLock` | `ExecuteCore` 入队、`OnExecutionCompleted` 与 `RunDrainOwnedLocked` 出队、`ClearAsync` 全部出队 |
| `_isForceLocked` | `_stateLock` | `InterruptAsync`/`ClearAsync` 的借用计数 / `LockAsync` / `UnlockAsync` / `RestoreBorrowedLock` |
| `_eventLanes`（外部取消 lane 表） | `_stateLock` | `InterruptAsync`/`ClearAsync` 登记，`OnExecutionCompleted`/`CompleteDisposed`/`Dispose` 移除或清空 |
| `_maxConcurrency` | `_stateLock` | `ChangeSemaphoreAsync`；构造时校验 `semaphore >= 1`，否则抛 |
| `item.Cts` | `TakeCts()` 的 `Interlocked.Exchange` | `ExecuteCore` 构造时（**整个 `internal`**，`CommandEventArgs.Cts`）；取出即置 null |
| `_isCtsNeeded` | **不可变** | 只在管道构造里写一次（`CommandPipeline{TParam,TResult}` 的构造），各形状经 `isCtsNeeded:` 参数传入（`VeloxCommand.cs` 的各构造/工厂） |
| 代理/订阅表 | 各自锁 | 见 §五 |

**`_stateLock` 是 `SemaphoreSlim(1,1)`（`CommandPipeline` 的 `_stateLock` 字段）；所有状态修改经 `TryEnterStateLock`：单次 `Wait(0)` 后竞争时阻塞等待 `Wait(_disposeCts.Token)`，不自旋、不建异步状态机；异步入口只保留等待命令体的 await。** 锁内只做状态修改、收集与 lane 入队（入队只拷贝事件参数并排 ThreadPool 任务，不调用 handler）；用户 handler 与 `ExecuteCoreAsync` 的启动都在释放锁之后。`RaisePreTerminalEvent` 的 handler 调用绝不发生在锁内。

**为什么必须拆**：`RaiseCommandEvent` 调的是**用户 handler**。handler 里同步再取同一把锁（`LockAsync().GetAwaiter().GetResult()`）**必死锁** —— `SemaphoreSlim` 不可重入，而锁的持有者正是当前线程。`VeloxCommandLockInvariantTests` 钉住了这个场景。

---

## 四、`ObservableCollectionTracker` 服务谁

**只有一个调用者群体：生成器吐出来的代码。** 全仓库（`Src/`、`Src/Adapters/`）对它的引用**全在 `Analizer.cs` 里的模板字符串**：

| 位置 | 生成的语句 | 在哪个成员里 |
|---|---|---|
| `Analizer.GenerateGetter` | `EnsureSubscribed({字段}, {属性}CollectionChangedHandler)` | **getter**，每次读都调（`IsNotifyCollectionChanged` 时）；handler 委托缓存在 `_on{属性}CollectionChangedHandler` 字段 |
| `Analizer.GetCollectionBeforeAssignmentLines` | `Unsubscribe(old, {属性}CollectionChangedHandler)` | setter 替换旧值**之前** |
| `Analizer.GetCollectionAfterAssignmentLines` | `EnsureSubscribed(value, {属性}CollectionChangedHandler)` | setter 写入新值**之后** |

**它为什么存在**：`_items = []` 这种字段初始化器**直接写字段**，绕过生成的 setter —— setter 里的订阅步骤永远不跑。getter 侧的 `EnsureSubscribed` 就是补这个洞：懒订阅 + 幂等。

**去重的键是 `(Method, Target)`，不是委托引用**（`ObservableCollectionTracker.cs` 的 `MethodTargetEqualityComparer`），`Target` 用 `ReferenceEquals` 比。当前生成器已缓存 handler 委托，但公开 API 与测试仍会传方法组新实例，比较器保证幂等。

**并发模型**：`Entry._subscribed` 是只整体替换的委托数组快照，getter 快路径 `IsSubscribed` 只读快照不取锁；每个 handler 的状态（`HandlerState`）在 `Entry._gate` 内维护，`Subscribe` 在锁外执行 `+=`、回来后按版本校验是否被并发 `Unsubscribe` 过，过期则撤销自己那一份并移除空闲状态，`Unsubscribe` 在锁内改版本、改快照并 `-=`。慢订阅等待同一 handler 的在途订阅结束（`Monitor.Wait`），不阻塞其他 handler。

**它只覆盖 `INotifyCollectionChanged`**：类型判定在生成器侧（`Analizer.IsNotifyCollectionChangedType`，走 `AllInterfaces`），运行期 `EnsureSubscribed` 自己还有一道 `is not INotifyCollectionChanged` 的早退。

**它与 WorkflowSystem 的关系是「被生成器牵连」，不是「被调用」**：Core 里大量 `[VeloxProperty]` 的集合属性（`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Compile/Model/`、`GUI/GeometryModels/`、`Templates/ViewModels/`）会自动带上这三处调用。而 `Src/Core/VeloxDev.Core/WorkflowSystem/Templates/Helpers/` 下的 `TreeHelper`（`tree.Nodes.CollectionChanged` / `tree.Links.CollectionChanged`）、`NodeHelper`（`node.Slots.CollectionChanged`）、`SlotHelper`（`slot.Targets.CollectionChanged` / `slot.Sources.CollectionChanged`）是**手工**订阅同一批集合的 —— 两条路径并行，不是互相调用。**TransitionSystem 完全不用它**（`Src/Core/VeloxDev.Core/TransitionSystem/` 下零引用）。

---

## 五、不变量

1. **`_isCtsNeeded == false` ⇒ 命令不可打断。** 所有以 `isCtsNeeded: false` 构造的形状都把 `item.Cts` 留成 `null` —— 写入点在 `VeloxCommand.cs`（`CreateTaskOnlyWithResult`、`CreateTaskOnlyWithParameter`、`CreateTypedTaskOnlyWithParameter<T>`、`CreateTaskOnlyWithValueTaskParameter`、`Task`/`Action<object?>`/`Action` 三个主构造；其中 ValueTask 那对在 `#if` 里）。此时 `Interrupt` / `Clear` 仍然会发 `Canceled` 事件、仍然会从 `_active` 摘掉它，但**底层那个 task 继续跑到底**（`it.Cts?.Cancel()` 是 null 条件调用）；体跑完后只补 `Exited`，不发 `Completed`（终态声明已归取消方）。带 `CancellationToken` 的形状才拿得到真 token：兜底主构造、`CreateTaskWithResult`、`CreateTypedWithParameter<T>`、`CreateTaskOnlyWithCancellationToken`、`CreateTaskOnlyWithValueTaskCancellationToken`。生成器对「零形参 + token」的方法发的是 `CreateTaskOnlyWithCancellationToken`（`CommandWriter.ConstructionPrefix` 的 `UntypedTokenOnlyFactory`），测试也直接用它（`VeloxCommandCancellationTests.cs`）。
2. **事件 handler 抛异常被吞掉，出口是 `HandlerException` 钩子。** `RaiseCanExecuteChanged` 与 `RaiseCommandEvent` 仍然 `catch` 住不往外抛 —— 这是刻意的：`Exited` 的 handler 若把异常漏出去，`OnExecutionCompleted` 会中断，**队列永远停摆**；`Completed` 的 handler 漏出去则会被 `ExecuteCoreAsync` 的 `catch (Exception)` 抓住，把一次成功误报成 `Failed`。静态钩子 `HandlerException`（`CommandPipeline{TParam,TResult}.HandlerException`）在非泛型的 `CommandDiagnostics` 上存事件槽（`CommandDiagnostics.HandlerException`），默认不订阅 ⇒ 不改动既有行为。**钩子自身也被 `catch` 包住**（`ReportHandlerException` / `CommandDiagnostics.Report`），坏掉的诊断订阅者无法制造上面两种事故。
3. **`semaphore < 1` 抛 `ArgumentOutOfRangeException`**：`CommandPipeline` 的构造、`ChangeSemaphoreAsync` 开头、以及同步入口 `ChangeSemaphore` 各校验一次。**同步版必须自己校验** —— 它是 `_ = ChangeSemaphoreAsync(...)`，异常若只在 async 方法里抛就没人接得住，会变成未观察异常（静默夹紧/静默 no-op 都会把越界参数藏起来）。
4. **`Interrupt` / `Clear` 保留调用方已有的锁。** 两者用 `_borrowCount` 借一份锁，收尾走 `RestoreBorrowedLock` 只归还自己那一份，不碰 `_userLocked`；**无条件解锁是错的** —— 对一个本来锁着的命令调 `Interrupt()` 会放行整个排队队列。仓库自带的 WPF/Avalonia demo（`Examples/MVVM/*/Demo/*ViewModel.cs` 的 `Lock(); Interrupt(); Clear(); Unlock();`）依赖这个语义。
5. **`Interrupt` 与 `Clear` 的差别只在排队项**：`InterruptAsync` 只清 `_active`，`_pendingQueue` 原封不动、稍后被放行；`ClearAsync` 把两者都清，排队项在自己的 lane 上依次投递 `Dequeued`、`Canceled`。两者都只声明取消、入队事件并取消 token 后返回，等待 handler 不在调用线程。
6. **`ContinueAsync` 在锁着时是空操作**（`ContinueAsync` 读到 `_isForceLocked` 就直接 return）。它的存在意义是「解锁之外再踢一次队列」。
7. **`ExecuteCore` 自己不抛**：内层 `catch` 都在 `ExecuteCoreAsync` 里。但注意 `Notify()` 已从 `finally` 挪到末尾（`ExecuteCore` 结尾）—— 中间那段现在只有赋值和 `RaiseCommandEvent`（自己吞异常），所以仍不会漏发。
8. **`Notify()` 与 `RaiseCanExecuteChanged()` 语义相同**：`Notify()` 就是 `RaiseCanExecuteChanged()` 的公开别名。`IVeloxCommand` 把它放进契约（`Src/Core/VeloxDev.Core/Interfaces/MVVM/IVeloxCommand.cs` 的 `Notify`）是为了让视图模型在**谓词外部状态**变了时手动催一次 —— 注意这是唯一能让 `CanExecuteChanged` 提前到达的途径。
9. **`CancellationTokenSource` 的所有权是「谁取出谁释放」**。`CommandEventArgs.TakeCts()`（`CommandEventArgs.cs`）用 `Interlocked.Exchange` 取出并置 null，**恰好一个调用者拿得到**。释放规则不同：
   - **正在跑的项**：只有 `ExecuteCoreAsync` 的 `finally` 释放 —— 那是唯一能确定「命令体已经结束、没人再观察 token」的位置。`Interrupt`/`Clear` 对它们**只 `Cancel()` 不 `Dispose()`**（`InterruptAsync` / `ClearAsync` 里对 `activeToCancel` 的循环），且 `Cancel()` 包了 `catch (ObjectDisposedException)` **与 `catch (AggregateException)`**（命令体可能已自行跑完并释放；或它注册的取消回调抛了异常 —— 后者若逃逸会跳过 `UnlockAsync`，让命令永久锁死）。**提前释放会让命令体里的 `ct.Register` 抛异常，把一次本该是 `Canceled` 的执行变成 `Failed`。**
   - **`Clear` 掉的排队项**：从不进入 `ExecuteCoreAsync`，所以只能由 `ClearAsync` 自己 `Cancel` + `Dispose`（`ClearAsync` 里对 `pendingToCancel` 的循环）。漏了这一步就是纯泄漏。

---

## 六、生成器那一半

两份产物、对应的 writer，文件名都是 `<类>_<命名空间>_{后缀}.g.cs`：

| 产物 | writer | 触发条件 | 内容 |
|---|---|---|---|
| `_MVVM.g.cs` | `MVVMWriter` | `MVVMProperties.Count > 0 \|\| AutoProperties.Count > 0 \|\| IsWorkflowComponent`（`MVVMWriter.CanWrite`） | 属性/字段重写 + 通知调用 + 集合钩子 + 可能的事件声明 |
| `_Commands.g.cs` | `CommandWriter` | 有 `[VeloxCommand]` 方法（`CommandWriter.CanWrite`） | 惰性 `{名}Command` 属性；参数类型是具体类型时为 `IVeloxCommand<P, R>`；方法的类型参数出现在参数类型里时改为 `Get{名}Command<T>()` 访问器 |

- **`[VeloxProperty]` 有两条路，产物不同。** 标在**字段**上（`MVVMWriter.ReadMVVMConfig`，要求 `global::VeloxDev.MVVM.VeloxPropertyAttribute` 全名精确匹配）走 `MVVMFieldAnalizer`；标在**partial 属性**上（`MVVMWriter.ReadAutoProperties`）走 `MVVMPropertyAnalizer`，且 `ShouldGeneratePartialProperty` 会挡掉非 partial 的。两条路都能用，但 `HasSetter` 的推导不同（`MVVMPropertyFactory` 从字段构造时恒 `true`，从属性构造时照抄属性）。
- **两半可以同时声明，认成同一个逻辑属性。** 字段 `_id` + `partial` 属性 `Id` 同时标 `[VeloxProperty]` 时：字段路被 `ShouldGenerateFieldProperty` 挡掉（它扫**整条继承链**找同名属性），属性路照常跑，但**不再声明 backing 字段** —— 它去复用那个已存在的字段。于是「默认值/初始化器放字段、访问形态与修饰符放属性」成立，而字段专属特性与属性专属特性各自留在原位。
- **复用的判据在 `MVVMWriter.ResolveBackingStorage`。** 按 `_camelCase(属性名)` 推出字段名，用 `FindFieldInHierarchy`（照同文件 `FindEventInHierarchy` / `FindMethodInHierarchy` 的范式）沿基类上溯，再用既有的 `IsAccessibleFromTarget` 判可访问性。**字段标不标 `[VeloxProperty]` 都算** —— 只写属性、字段是手写私有时也复用。可用性再过滤 `static`/`const`/`readonly`（`CanBackProperty`：只读属性连 `readonly`/`const` 都能用，可写属性不能）。
- **`MVVMPropertyFactory.ShouldEmitField` 是发出判据。** 字段路恒 `false`、属性路默认 `true`，复用命中时置 `false`；`GenerateFieldDeclaration` 只读 `ShouldEmitField`，不读 `IsFromField`。`SourceName` **不做 `this.` 统一**：属性路它是裸名，同时兼任字段声明名与读写表达式，改成 `this._x` 会写出非法的 `private T this._x`。
- **类型比较必须走 `Analizer.DisplayFullTypeName`（共享方法）。** 用 `SymbolDisplayFormat.FullyQualifiedFormat` 去比会得到 `string`，而 `FullTypeName` 是 `System.String` —— **每一次复用都会被误判成类型冲突**（实测踩到）；两处调用都委托给这一个共享实现。
- **非法字段名不是崩溃或坏产物。** `GetPropertyNameFromFieldName` 推不出合法标识符时返回空串，调用方报 `VELOX_MVVM_PROP002`（Warning）并跳过。所以单字符字段名 `_` 与 `_1x` 都只报 `VELOX_MVVM_PROP002`，不会越界打崩生成器（AD0001），也不会生成编不过的属性。
- **诊断**：`VELOX_MVVM_CMD001`（不支持的 `[VeloxCommand]` 签名，Error）、`VELOX_MVVM_PROP001`（`[VeloxProperty]` 声明冲突：字段/属性类型不一致、两个字段推出同一属性名、字段不可作 backing、同名非字段成员，Error）、`VELOX_MVVM_PROP002`（名字推不出合法成员，Warning）、`VELOX_MVVM_PROP003`（`[VeloxProperty]` 属性没写 `partial`，或标在索引器上，Warning）。都在 `Diagnostics.cs`；`MVVMWriter.Diagnostics` 收集、`MVVM.cs` 在 `CanWrite()` **之前**报出去 —— 被拒的声明不会进产物，只能这样让作者看到。**注意 `Diagnostics` 这个实例属性会遮蔽同名静态类**，所以 writer 里引用描述符要全限定 `VeloxDev.Generators.Diagnostics.X`（`CommandWriter` 就是这么写的）。
- **没写 `partial` 的属性只能放弃，不能「就地补全」**（`VELOX_MVVM_PROP003`）。生成器只新增代码，改不进用户已经写死的访问器体 —— 所以 `[VeloxProperty] public string Name { get; set; }` 这种写法没有任何补救手段，只能警告。**唯一的例外是 `HasCompetingPropertyGeneratorAttribute`**：属性另有 `[ObservableProperty]` / `[Reactive]` 之类时是把职责让给了别人，属于合法跳过，**不报**（`ShouldGeneratePartialProperty` 两种 `false` 的差别就在这里）。类级缺 `partial` 仍然完全静默 —— 那在 `IsCandidateClass` 就挡掉了，writer 根本不运行，无从报起。
- **命名是功能性判据，不是风格判据。** 只写字段时不要求下划线：`name` → `Name` 是良构的，**不报警**。按风格严查会在仓库自己的代码里炸出大量告警（写作时的口径，现树无法按同一口径复核，**不可复核**）。
- **不做特性复制/投射/去重。** 生成器只新增代码，改不了用户已写的源文件；两半上的特性各留原位。MVVM 路径下所有 `GetAttributes()` 都是**探测**用途，产物里不含任何特性。
- **没有「View 只透传、不发通知」这条路径** —— `grep IsView\|GenerateProxy Src/Generators/` 现无命中。`MVVMPropertyFactory.Generate()`（`Base/Analizer.cs`）是唯一出口，**所有** `[VeloxProperty]` 都按 ViewModel 形态生成通知。
- **`CanWrite()` 里含 `IsWorkflowComponent`**（`MVVMWriter.CanWrite`）⇒ 一个 `[Node]` / `[Tree]` 类即使零个 `[VeloxProperty]` 也会拿到一份 MVVM 产物，但里面**不是**槽位三件套：`MVVMWriter.GenerateBody` 里那段的条件是 `!_hasBaseWorkflowSlotInfrastructure && !IsWorkflowComponent && 任一属性 UseWorkflowSlotLifecycle`，**把 workflow 组件本身排除了**，它只服务「非组件、但继承链上有带槽位属性的类」这一种情况。workflow 组件本身的 `CreateSlotComponent<T>` / `OnSlotComponentAdded` / `OnSlotComponentRemoved` 由 `Writers/WorkflowWriter.cs` 写。这是与 `Src/Core/VeloxDev.Core/WorkflowSystem/Templates/` 的耦合点。

**属性与集合生成产物当前形态**：
- setter 的「没变」判据按类型分支：浮点仍比位模式；原始类型/枚举/`decimal`/`string` 直接 `==`；其余走 `EqualityComparer<T>.Default.Equals`（IEquatable 结构体不装箱）。避免 `Object.Equals(a, value)` 在值类型上产生两个 `box`。
- 自举的通知方法（`MVVMWriter.BuildNotificationMethodDeclaration`）把已知属性名编译成静态只读 `PropertyChangedEventArgs` / `PropertyChangingEventArgs` 并按名字 `switch`；只有未知名字（手工调用 `OnPropertyChanged("...")`）才 `new`。
- 集合 handler 在「本类自举 `OnCollectionChanged` 且没有真实基类基础设施」时：sealed 类直接只走 partial 钩子，非 sealed 类对 `GetType() != typeof(本类)` 的派生类型走完整路径（保留 `oldItems/newItems`），本类实例只执行 partial 钩子——没有钩子实现时编译器会删掉调用及其参数，`Add/Remove` 不产生数组。基类已提供真实 `OnCollectionChanged`（如测试观察基类）时，`oldItems`/`newItems` 每事件只枚举一次并在 `OnCollectionChanged` 与 partial 钩子/槽位循环间共享。
- get-only 集合 partial 属性也生成完整 tracker 订阅、handler 与 partial 钩子（只省略 setter 相关调用）。
- sealed 且无基类观察、无用户 partial 钩子实现的集合属性自动省略 tracker（getter 直接读字段、setter 不订阅）；`HasUserCollectionHooks` 按用户源码里有方法体的 partial 钩子声明判断。
- 字段或 partial 属性复用的 backing 字段为 `volatile` 时，生成器给类发一个共享私有锁字段（`ResolveVolatileSyncGateFieldName`）并把 setter 整体包进 `lock`；getter 保持直接字段读。非 volatile 属性不生成锁字段。

**`[VeloxCommand]` 的方法签名决定它可不可取消**：判定在 `CommandWriter.BuildSpec`，返回类型决定「值怎么变成 Task」，形参决定「走哪个构造入口」与「属性强不强类型」。入口枚举 `CommandConstruction`：

| 入口 | 何时 |
|---|---|
| `UntypedMainCtor`（`new VeloxCommand`） | 带 token 的方法组；`void` 走 `Action`/`Action<object?>` 重载 |
| `UntypedParameterOnlyFactory` | 单参数是 `object?`、无 token、返回 `Task` |
| `UntypedTokenOnlyFactory` | 单参数是 `CancellationToken` |
| `TypedMainCtor`（`new VeloxCommand<P>`） | 具体类型形参 + token |
| `TypedParameterOnlyFactory`（`CreateTypedTaskOnlyWithParameter<P>`） | 具体类型形参、无 token |

**只有形参里带 token 的拿得到真 token**，其余生成的命令 `Interrupt`/`Clear` 打不断（见 §五·1）。`TypedParameterOnlyFactory` 不是可选项：无 token 的强类型命令若走主构造，`_isCtsNeeded` 会从 `false` 变成 `true`，每次执行白分配一个命令体根本观察不到的 `CancellationTokenSource`，并打破 `AParameterOnlyBody_GetsNoCancellationTokenSource_ForEitherReturnType` 钉住的对称性。

**强类型只在「T 已知」时成立，分两种**：

| | T 从哪来 | 产物 | 判据 |
|---|---|---|---|
| 情形 1 | 所属类（`class Vm<T> { Task M(T x) }`） | 属性类型 `IVeloxCommand<P>`，P 可直接写出 | `CollectTypeParameters(P)` 里没有**方法**声明的类型参数 |
| 情形 2 | 方法（`Task M<T>(T x)`） | 只能生成方法 `Get{名}Command<T>()`，按类型实参用 `ConcurrentDictionary` 缓存 | 参数类型里出现了方法自己的类型参数 |

**判据必须按符号身份，不能按名字**：`class Vm<T> { Task M<T>(T x) }` 里方法的 `T` 遮蔽了类的 `T`，按名字判会错生成情形 1。四条实测结论（Roslyn 4.3.1 实编）：

1. **派生接口给不了编译期检查。** `IVeloxCommand<TParam, TResult> : IVeloxCommand` 时 `c.Execute(42)` 仍然编译通过（基接口的 `object?` 重载始终可达），加 `new` 隐藏也照样通过。强类型买到的是**类型信息**，不是保证 —— 这一点写在 `IVeloxCommand{TParam,TResult}.cs` 的 XML 注释里。
2. **属性类型改成强类型会打断接口实现。** `I{Node,Slot,Tree,Link}Component` 里一组命令属性声明为非强类型 `IVeloxCommand`，派生接口类型**不会**隐式实现它（CS0738）。所以 `DeclaredCommandPropertyTypeInHierarchy`（`CommandWriter`）命中时只把**属性类型**退回声明的那个类型（`ForcedPropertyTypeName`），缓冲字段与构造保持强类型，getter 上转。
3. **强类型成员上不能加 `new`** —— CS0109（形参类型是类型参数，`Execute(T)` 与 `Execute(object)` 是两个不同重载，谈不上隐藏）。
4. **`_isCtsNeeded` 走构造参数**，不是对象初始化器 —— 管道泛型化之后 `private` 字段跨闭合类型不可写，而且构造里本来就有这个参数。

**情形 2 的访问器不可绑定**（是方法不是属性），且**每个封闭 `T` 一套队列/锁/并发上限** —— `GetXCommand<int>().Lock()` 不影响 `GetXCommand<string>()`。缓存键覆盖**全部**类型参数：只按第一个索引会让 `M<T, U>` 的不同 `U` 共用同一个实例。约束逐字抄源码文本（`where T : U` 依赖书写顺序，符号渲染容易改错）。

**命令支持最多 15 个形参**。命令只有一个实参槽，而 C# 没有可变泛型 —— 所以 N 个形参只能靠一个**载体**共享管道。载体是 `ValueTuple`（结构体，任意元数都不分配；>7 时嵌套的 `TRest` 也是结构体内联存储），外面套一层**薄门面**把它挡在公开面之外：调用点写 `cmd.ExecuteAsync(a, b, ct)`，永远看不到元组。

- **元数 = 形参个数 + 1**，最后一个类型参数永远是结果 —— 与 `Func<TResult>`、`Func<T1, TResult>` 同一套排法。上限 **15 个形参**：体是 `Func<T1..Tn, CancellationToken, Task<TResult>>`，共 n+2 个类型实参，而 `Func` 最多 17 个。
- **最小形状是两个泛型参数**：`IVeloxCommand<TParam, TResult>`。无返回值时 `TResult = object?` 且恒为 null。**没有 1-arity 的 `IVeloxCommand<T>` 与 `VeloxCommand<T>`** —— 1 形参无结果会与「结果族」在元数上撞车。1-arity 的成员（`CanExecute/Execute/ExecuteAsync` 单参版）折进了 2-arity。
- **族是生成的**：`Src/Core/VeloxDev.Core/MVVM/CommandArities.cs`（2..15 形参）。内容是机械的 —— 新增一档就是照抄相邻那档、把元数整体加一。上限 15 个形参，因为体是 `Func<T1..Tn, CancellationToken, Task<TResult>>` 而 `Func` 最多 17 个类型实参。
- **void 通道只留给「单形参 + 无返回值」**：arity 族没有无返回体的公开入口，多形参的 void / `Task` / `ValueTask` 体只能包一层 `async` lambda 进结果通道。**必须显式 `return default!`** —— `async` lambda 落到 `Task<T>` 目标时不允许从末尾漏出去（**CS1643**，与 `async Task<T>` 方法不同，实测过）。同步跑完的 async 由编译器缓存状态机，所以这条不额外分配。
- **校验器的形参表跟着源方法走**（类型与名字都是），`canValidate: false` 时交给构造的恒真谓词**也要跟着元数**（arity 族收 `Func<T1..Tn, bool>`，写死 `_ => true` 是 CS1593）。

**强类型入口不装箱**。管道本身泛型化成了 `CommandPipeline<TParam, TResult>`，两个具体形状共享它做基类（它抽出来当共同基类，因为 `VeloxCommand : VeloxCommand<object?,object?>` 写不出来 —— 泛型叶子上 `IVeloxCommand<object?,object?>.ExecuteAsync(object?, ct)` 与继承来的 `IVeloxCommandResult.ExecuteAsync(object?, ct)` 同签名不同返回，CS0111）：

| 类 | 是什么 |
|---|---|
| `CommandPipeline<TParam, TResult>` | 抽象，**唯一**的管道实现：队列、锁、并发、生命周期事件、两个 sink 全按 `TParam`/`TResult` 定型 |
| `VeloxCommand` | `: CommandPipeline<object?, object?>`，兜底面，构造/工厂都在这（`VeloxCommand.cs`） |
| `VeloxCommand<TP,TR>` | `: CommandPipeline<TP,TR>` + `IVeloxCommand<TP,TR>`，强类型入口（`VeloxCommand{TParam,TResult}.cs`） |

**免装箱的只有那几个强类型入口**：`CanExecute(T)`、`Execute(T)`、`ExecuteAsync(T)`、`ExecuteAsync(T, ct)`、`Execute(T, out TR)`、强类型事件投递。`ICommand`/`IVeloxCommand`/`IVeloxCommandResult`/`IVeloxCommandCompletion` 的重载、`e.Parameter`、`CommandCompletion.Result` 按契约就是 `object?`，**仍然装箱** —— 那是兜底面。**从 XAML 绑定过来的值本来就已装箱**（`CommandParameter` 是 `object`），所以省下的只对**代码调用点**有效。

`CommandBoxingTests` 拿两条结构完全相同、只差 `T` 是值类型还是引用类型的命令做差分，值类型那侧不得高于引用类型那侧。它用 `GC.GetTotalAllocatedBytes(precise: true)` 而不是按线程计数 —— 管道把续体排在池线程上，按线程计数会漏掉要找的那次分配。

**事件的两副面孔**：一个类不能有两个同名公开事件，所以强类型那些走 `IVeloxCommandEvents<TParam,TResult>` 的**显式实现**，类上的名字留给兜底形状。投递时**只建一份副本**，两副面孔共用；一边都没订阅就一份都不建。事件槽是每个命令实例一份，不是每次执行。

**`TypedResult` 在终态事件之前写入**（`SetTypedResult`）：从 `Created` 捕获到的那份原件在 `Completed`/`Exited` 里读得到结果。`With()` 的副本不带结果，与 `CompleteTyped` 的 sink 槽一样只属于原件。

**`HandlerException` 不能进泛型类型**：它是 static 事件，泛型类型上的静态成员是每个闭合类型一份，搬进去就等于让订阅者只收到自己那个形状的命令上报的异常。它留在非泛型的 `CommandDiagnostics` 上，`CommandPipeline<TParam,TResult>` 上的同名事件转发过去。

**兜底路径的代价**：每次执行的 item 现在是 `CommandEventArgs<TParam,TResult>`，强类型命令还要多带一个 `object?` 原始参数槽（用 `object?` 入口进来时值已经装箱了，但转换必须推迟到命令体调用那一刻，否则传错类型会变成同步抛而不是 `Failed`）。**既有路径不是逐字节不变。**

**命令体的返回值交得出来**。`_command` 若写成 `Func<object?, CancellationToken, Task>`，`Task<T>` 会靠**返回类型协变**绑定进来、`T` 在委托绑定那一刻就没了 —— 生成器每个 `Task<T>` 形态发的都是丢值的表达式。

- **不改 `_command`**，另加第二条内部委托 `private readonly Func<TParam, CancellationToken, Task<TResult>>? _resultCommand`（`CommandPipeline{TParam,TResult}.cs` 的 `_resultCommand` 字段），**默认 null**；兜底面各构造/工厂经 `resultCommand: null` 一律不碰它，所以既有路径的行为与分配逐字节不变（`CommandAllocationTests` 是护栏）。带结果的入口（`CreateTaskWithResult`、`VeloxCommand<TP,TR>` 的构造）把它填上。
- **捕获点只有一处**：`ExecuteCoreAsync` 里调用 `_resultCommand`/`_command` 的那两处；返回值顺着 `item.CompleteTyped(outcome, failure, result)` 流进 sink。所以值天然属于**本次执行**，从不上命令字段。
- `CommandCompletion` 加 `object? Result` + `GetResultOrThrow()` / `GetResultOrThrow<TR>()`。它是 `public readonly struct` —— **加字段会改尺寸，对已编译的消费者是二进制破坏**。
- **接口**：`IVeloxCommandResult`（装箱通道：`Task<object?> ExecuteAsync(object?, ct)` + `void Execute(object?, out object?)`，由 `CommandPipeline<TParam,TResult>` 实现，所以每条命令都有）；`IVeloxCommand<TP,TR> : IVeloxCommand`（参数与结果都不装箱；继承的是**非泛型** `IVeloxCommand`，没有 1-arity 接口）。
- **2-arity 不继承 `IVeloxCommandResult`**：两者都声明双参 `ExecuteAsync`，同时实现时除 `TP = object` 外都合法，而那正是不会生成强类型命令的组合。
- **失败语义**：`Task<TR>` / `GetResultOrThrow` **失败即抛** —— `Failed` 用 `ExceptionDispatchInfo` 重抛**原异常实例**（保栈），`Canceled` 抛 `OperationCanceledException`，`Refused` 抛 `InvalidOperationException`。这与 `ExecuteAndWaitAsync` 的「不抛、只报结局」是**两种取用方式**，不是替代。
- **同步 `Execute(p, out r)` 会阻塞调用线程**（含排队与等锁），命令内部全程 `ConfigureAwait(false)` 所以不会因同步上下文死锁，但在命令体内部对自己调用会自锁。
- **三条 C# 硬约束**（实测）：`async` + `out` 是 CS1988，所以「带 out 的 `ExecuteAsync`」写不出来，`out` 只能落在同步方法上；同名、形参相同、只有返回类型不同是 CS0111，所以异步那半必须靠**元数**区分；同名不同元数合法。

**校验器的形参名跟随源方法（破坏性）**：生成的是 `CanExecute{名}Command({P} {源形参名})` —— `HandleNote(NotePayload note)` ⇒ `note`。零形参与仅 token 的方法没有源形参名可抄，仍用 `parameter`。**校验器若用了与源形参不同的名字会报 CS8826** —— 仓内 WPF/Avalonia demo 写的是 `sender`，因为它们的源方法形参就叫 `sender`（`Examples/MVVM/WPF/Demo/MainWindowViewModel.cs` 的 `Minus(object? sender, ct)` ↔ `CanExecuteMinusCommand` 校验器）。

**参数类型的可访问性会外溢**：生成的命令属性一律 `public`，而强类型属性的类型里带着参数类型 —— 参数类型若不可见（`internal`）就是 **CS0053**（`object?` 形参不暴露任何类型，所以强类型化才带来这条约束）。

**`CanExecute` 始终可能收到 null 实参，这不是异常路径**（Demo 实跑暴露）：`ICommand.CanExecute(object?)` 是公开的，**WPF 在应用按钮模板时会带着 null 调一次**。于是强类型校验器有两档命运：

- **值类型的 T**：`(T)value` 在 `CommandPipeline<TParam,TResult>.CanExecute(object?)` 里就抛，校验器根本没机会执行。`CanExecute` 的异常落在 UI 线程上会**直接崩掉整个应用**。所以那条兜底适配器在「实参为 null 且 `default(TParam) is null` 不成立」时直接返回 `false`（只有引用类型的 T 才把 null 交给校验器）。
- **引用类型的 T**：null 原样交给校验器 —— **用户写的校验器必须自己 null 检查**（`parameter is not null && …`）。不写就是 UI 线程上的 NRE。

这是「强类型是类型信息、不是保证」在实践中的具体形态：类型签名说 `NotePayload` 非空，运行时照样能收到 null。

**`[VeloxCommand]` 的命名**：`name = "Auto"` 时用 `方法名.Replace("Async", "")`（`Base/AIContextNaming.cs` 的 `CommandBaseName`）—— 是**全局替换**，`GetAsyncDataAsync` 会变成 `GetData`；且位置参数先读、具名参数覆盖（`CommandWriter.ReadCommandConfig`）。

**`{名}Command` 属性是惰性 + 缓存的**：`_buffer_{名}Command ??= 构造(...)`（`CommandWriter.AppendProperty` / `AppendTypeParameterAccessor`）。所以命令对象在**第一次读属性时**才建，`[VeloxCommand]` 不保证构造顺序。

---

## 七、入口：我要改 X，先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 并发/排队/锁/中断的语义 | `CommandPipeline{TParam,TResult}.cs`（`ExecuteCore`、`ExecuteAndWaitAsync`、`TryStartPendingAsync`、`InterruptAsync`、`ClearAsync`） |
| 事件在什么时候发、发几次 | 同上，`CommandEventType` + `RaiseCanExecuteChanged` / `RaiseCommandEvent` / `RaiseCommandEventAs` / `RaiseCanceled` + 各 stage 的调用点 |
| 锁的语义 / 「持锁期间不许干什么」 | `InterruptAsync` / `ClearAsync` 的借用计数与 `RestoreBorrowedLock` + §三 |
| CancellationTokenSource 谁释放 | `TakeCts()` + `ExecuteCoreAsync` 的 `finally` + `ClearAsync` + §五·9 |
| handler 抛异常去哪了 | `ReportHandlerException` + `VeloxCommand.HandlerException`（继承自 `CommandPipeline<TParam,TResult>`；槽在 `CommandDiagnostics.HandlerException`） |
| 「这个命令能不能取消」 | `isCtsNeeded: false` 的写入点（`VeloxCommand.cs` 各构造/工厂）+ `CommandWriter.BuildSpec` |
| `[VeloxProperty]` 生成出什么 | `Base/Analizer.cs` 的 `MVVMPropertyFactory`（`GenerateGetter`、setter 前后 `GetCollectionBeforeAssignmentLines`/`GetCollectionAfterAssignmentLines`、集合成员 `GenerateCollectionMembers`） |
| 集合订阅的兜底 | `ObservableCollectionTracker.cs` + 上表的生成点 |
| `[VeloxCommand]` 的命名与构造选择 | `Base/AIContextNaming.cs` 的 `CommandBaseName`（命名）、`CommandWriter.BuildSpec`（构造选择）、同文件 ValueTask thunk 与 `AppendProperty` 属性模板 |
| 「框架基类已经把 setter 写好了」 | `Writers/MVVMWriter.cs` 的 `DetectSetterMode`（CommunityToolkit / Prism / ReactiveUI / Caliburn 的 setter 模式探测） |
| 集合钩子的接缝 | `MVVMWriter.cs` 的 `CheckBaseClassForCollectionInfrastructure`（基类是否已有 `OnCollectionChanged` 的递归检查）+ `HasCollectionInfrastructureMethods`（判定）+ `GenerateBody`（`protected virtual` 落笔） |

---

## 八、陷阱（带依据）

1. **生成器会自举通知基础设施。** `MVVMWriter.ConfigurePropertyNotificationInfrastructure` 在「基类链上没有 `PropertyChanged` 事件 + 宿主框架/上层 Velox 类都没提供」时，把 `_generatePropertyChangedEvent` / `_addNotifyPropertyChangedInterface` 置真，产物因此自带事件、接口与 `OnPropertyChanged(string)`（`GenerateBody`、`GenerateBaseInterfaces`）。**判据是符号，不是「有没有基类」。** 基类存在时生成器仍然只发**调用**（`Analizer.Generate` 发 `partial void On{X}Changing/Changed` 声明），事件与 `OnPropertyChanged` 由基类给。
2. **`ObservableCollectionTracker.Unsubscribe` 不「拉黑」这个 (handler, 集合) 对。** 它只做 `-= handler` 与 `entry.Remove(handler)`（`ObservableCollectionTracker.Unsubscribe`），**不移除表项**。所以 `Unsubscribe` 之后再 `EnsureSubscribed` 同一 handler 会**重新订阅**（因为 `Entry` 还在、`TryAdd` 返回 true）。**生成器依赖这个行为** —— setter 换值时 `Unsubscribe(old)`，而 getter 每次都 `EnsureSubscribed`，靠的就是这份可逆性（`ObservableCollectionTrackerTests` 钉住了这个语义）。
3. **`Unsubscribe` 的减法依赖委托等价**：`-=` 用的是 `Delegate.Equals`（方法 + 目标的**值**比较），而 tracker 自己的去重用的是 `ReferenceEquals(Target)`（`MethodTargetEqualityComparer.Equals`）。对普通视图模型两者一致；对 `Target` 被重写过 `Equals` 的类型，两条判定会分叉 —— 一行注释也没写，属于**只从代码看出的不一致**。
4. **`Clear` 之后再 `Continue` 没用**：`ClearAsync` 已经把 `_pendingQueue` 掏空，`ContinueAsync` 只是再踢一次空队列。想「暂停队列」该用 `Lock()`。
5. **只有 `Failed` 携带 `Exception` —— `Exited` 带的是 `null`。**（别读成「`Exited` 也带同一个 `Exception`」。）
   推导：`ExecuteAsync` 造出的那个 `item`（`ExecuteCore` 收到的 `CommandEventArgs<TParam,TResult>.FromBoxed(...)`）`Exception` 恒为 `null`，且**全程不被改写** —— 所有 `With(...)` 都返回**新实例**并且只喂给 `RaiseCommandEvent`。所以 `ExecuteCoreAsync` 的 `catch (Exception)` 里那条 `With(..., ex)` 的 `ex ?? Exception` 里，接收者的 `Exception` 永远是 null，内部**没有任何一处**触发过它。
   `With` 的 `ex ?? Exception`（`CommandEventArgs.With`）本身是**粘性**的：对一份已带异常的 args 再 `With(别的 stage)` 会继承下去。命令自己走不到（它只从「出厂 args」投影），只有**外部手工链式调用 `With`** 才会碰到 —— 所以它是 `With` 的契约细节，不是运行时行为。
   `VeloxCommandLifecycleTests` / `CommandEventArgsTests` 把这两条都钉住了。
6. **`CommandEventArgs.Cts` 整个是 `internal`**。理由：命令在本次执行结束时就把它释放掉，公开读只会让人从 `Exited` 里拿到一个正在失效的对象 —— 实测全仓**零外部读取**。要让自定义命令拿到 CTS，只能在 `_command` 闭包里自己接 `CancellationToken`。
7. **`CommandPipeline` 实现了 `IDisposable`**：`Dispose()` 置 `_disposed`、取消 `_disposeCts` 唤醒所有挂在状态门上的等待者（以 `ObjectDisposedException` 结束），并把排队项以 `CommandOutcome.Failed` + `ObjectDisposedException` 收尾；已在跑的体允许跑完，它的 `finally` 完成自己的 sink，`OnExecutionCompleted` 的 disposed 分支（`CompleteDisposed`）只把项从 `_active` 摘掉、递减 `_busyCount`、不发 `Exited`。`_stateLock` / `_disposeCts` **不 Dispose**（可能仍有持有者，且没有非托管资源）。只是被丢弃的命令不需要释放。生成出来的命令属性是惰性缓存的，没有谁会去释放它们；这个 API 专供**手动 teardown**。
8. **`_active` 是 `HashSet<CommandEventArgs>`**：`OnExecutionCompleted` 的按项摘除是热路径，O(1)。`CommandEventArgs` 没重写 `Equals`/`GetHashCode`，仍是引用语义。**代价**：`Interrupt`/`Clear` 收集多个在跑项时顺序不确定 —— 但仓库里 `semaphore` 恒为 1，`_active` 至多一项。
9. **`Exited` 在池线程上触发 —— UI 处理器必须自己跳回界面线程，而且它抛的异常会被吞掉（现在至少能被钩子看见）。** `ExecuteCoreAsync` 以 `ConfigureAwait(false)` 等待命令体，所以 `RaiseCommandEvent` 发出的事件不在 UI 线程上；而它把处理器包在 `try/catch` 里**静默吞掉**异常 ⇒ 一个在 `Exited` 里写控件属性的 WPF/WinUI 处理器会抛 `InvalidOperationException`、被吞、**界面看起来只是"什么都没发生"**（典型症状：按钮永远不亮）。实测（把 demo 的运行控制接进各家时撞上）：WPF 用 `Dispatcher.InvokeAsync`、WinUI 用 `DispatcherQueue.TryEnqueue`、Avalonia 用 `Dispatcher.UIThread.Post`、Blazor 用 `InvokeAsync(StateHasChanged)`、MAUI 用 `MainThread.BeginInvokeOnMainThread`。这些被吞的异常会经 `VeloxCommand.HandlerException` 报出来（订阅它即可定位「代码没跑也不报错」），但**吞掉本身没有变**。**要读 `CommandEventArgs` 也顺手**：委托是 `CommandEventHandler(CommandEventArgs e)` —— 一个参数，写 `+= (_, _)` 编译不过。

---

## 九、`ExecuteAndWaitAsync`：把「这一次执行真的结束」变成可等待的

**为什么需要它。** `ExecuteAsync` 只等到入队，调用方只能自己配对 `Exited` + `Failed` —— 而**那两条不进 `ExecuteCoreAsync` 的路径根本不发 `Exited`**，配对者会永久挂起。

**全部终止点，一个都不能漏** —— 漏一个就是一条永久挂起的路径：

| 路径 | 发信号的人 | `CommandOutcome` | 发 `Exited` 吗 |
|---|---|---|---|
| 立刻跑完 / 排队后跑完 | `FinishExecution` 内的 `OnExecutionCompleted`（外层 `CompleteSinks`） | `Completed` / `Failed` | 会 |
| 跑着被 `Interrupt` 打断，命令体仍收尾 | 同上 | `Canceled`（`Interrupt` 抢占终态） | 会（体结束时排进同一 lane，在 Canceled handler 返回后） |
| 排队时被 `Clear` 丢弃 | `ClearAsync` 的排队项循环 | `Canceled` | **不会** |
| 被 `Lock` 挡下 | `ExecuteCore` 的拒绝分支 | `Refused` | **不会** |

判据：一个 item 任一时刻只处于「被拒 / 在 `_pendingQueue` / 在 `_active`」三者之一，而**凡进过 `_active` 的，`ExecuteCoreAsync` 必被调用一次且必走完 `FinishExecution`**。只有那两条不进 `_active` 的路径要在别处补信号。

三条纪律：

- **`InterruptAsync`/`ClearAsync` 对正在跑的项不发信号** —— 它们的命令体会自己走完 `finally`。若那里也发，一次「体不理会 token 的中断」会先被记成 `Canceled`，等体真跑完时正确的 `Completed` 已经输给 `TrySetResult`，**报出错的结局**。
- **`Failed` 的异常在 `catch` 里算出来往下传**，不从 `item` 或事件上读回来：等结果不能依赖「恰好有人订阅了 `Failed`」。`CommandEventArgs.Exception` 恒为 null（§八·5）。
- **无 token 等待同步完成时不建 TCS**：入口先把 `_completionSlot` 置为 `CommandEventArgs.CompletionWaiting`；同步完成时 `CompleteTyped` 只用 CAS 把槽换成 `CompletionCompleted`/`CompletionCanceled`/`CompletionRefused` 或失败异常，`FinishTypedWait`/`FinishBoxedWait` 直接构造已完成 Task；只有仍未完成才创建 `TypedCompletionSource<TResult>`/`TaskCompletionSource<CommandCompletion>` 并用 CAS 安装。`TypedCompletionSource<TResult>` 派生自 `TaskCompletionSource<TResult>`，与装箱等待的 `TaskCompletionSource<CommandCompletion>` 区分，`TResult == CommandCompletion` 时也不会误判通道。超时/取消的 caller token 走 `TrySetCanceled(token)`。
- **信号在 `finally` 里，且嵌一层** —— `OnExecutionCompleted` 抛异常时收尾与释放都不能被跳过。

`With(...)` 产生的副本**不带**信号槽，这是有意的：副本不该能收尾。`CommandEventArgs.Completion` / `CompletionSlot` 是 `internal`，公开面不变。

---

## 十、`EventContext`：事件编组（默认关）

非空且与 `SynchronizationContext.Current` 不是同一实例时，事件改走 `Post`。

- **默认关 ⇒ 行为不变**（`VeloxCommandEventContextTests` 钉的就是这个）。
- 开启后**发事件变成异步的**：`Post` 有序，但事件可能在其触发调用返回之后才到达处理器。需要处理器「在事件触发那一刻」观察命令的话，不要开。
- 编组路径每次 `Post` 一次装箱分配；未开启时零额外分配（快路径只做一次字段读 + 引用比较）。
- 后备字段 `_eventContext` 是 `volatile`：设置与读取可能跨线程。

---

## 十一、忙碌读模型

`IsBusy` / `ActiveCount` / `PendingCount` —— `CommandPipeline` 上是属性，`IVeloxCommand` 上是 `VeloxCommandExtensions` 的扩展方法。

**为什么需要**：`CanExecute` 只读谓词与 `_isForceLocked`，**完全不看队列**（§二），所以槽位占满时按钮照样显示为可执行。`VeloxCommandStatusTests` 专门把这个反直觉行为钉住。

**`IsBusy` 读单一原子计数**：`_busyCount` 在接受时（进 `_active` 或 `_pendingQueue`）递增，在完成或从队列丢弃时递减；`IsBusy` 只读它；「出队 → 进 active」的交接窗口不会读出 false。`ActiveCount` / `PendingCount` 仍直接读两个集合的 `Count`，并发下可能差一步 —— 刻意如此，属性 getter 不能阻塞在 `SemaphoreSlim` 上。

**交接窗口的确定性测试**：`PendingActivationBarrier`（internal）在 `TryStartPendingAsync` 的 `Dequeue` 与 `_active.Add` 之间回调，`OnPendingActivation` 带 `[Conditional("DEBUG")]`，Release 不进入生产路径。`CommandBusyStateTests.IsBusy_StaysTrueAcrossTheQueuedToActiveHandoff` 用它把窗口钉死。

**`ObservableCollectionTracker` 的订阅记录与事件挂接按版本串行**：`Entry.Subscribe` 在锁内登记 `HandlerState.Adding` 并取版本，锁外 `+=`，回锁后版本未变才提交快照，版本变化时在锁内 `-=` 撤销；`Unsubscribe` 在锁内递增版本、清快照并 `-=`。快路径 `IsSubscribed` 只读不可变数组快照，不取锁。并发 getter 与替换 setter 的竞态由 `ObservableCollectionTrackerTests` 与 `ObservableCollectionTrackerThreadSafetyTests` 钉住。

**`CommandPipeline` 的强制锁拆成「用户锁 + 借用计数」**：`_userLocked` 与 `_borrowCount` 分开，`_isForceLocked = _userLocked || _borrowCount > 0`；Interrupt/Clear 只还自己的借用，取消回调里用户的 `Lock()` 不会被收尾抹掉，并发 Interrupt 也不会把锁泄漏成永久锁定（`VeloxCommandControlTests.Clear_DoesNotEraseALockTakenInsideTheCancellationCallback` 与 `Interrupt_...`）。

**`_isForceLocked` 是 `volatile`**：`CanExecuteCore` 在锁外读它，`LockAsync` / `UnlockAsync` / `InterruptAsync` / `ClearAsync` 在 `_stateLock` 内写，volatile 是这两条路径唯一的配对。忙碌读模型的两个 `Count` 仍是单个 `int` 字段的无锁读 —— 不撕裂，只过期。

**队列排空是单所有者 trampoline**：`_drainingPending`（`_stateLock` 保护）标记有一个调用者正在循环出队/启动；`RunDrainOwnedLocked` 每次只出队一个，释放锁后发 `Dequeued`/`Started` 并启动，同步体完成重入 `TryStartPendingAsync` 只看到标志已占用并返回，外层循环继续取下一个，栈深度恒定。`StartPending` 在发 `Dequeued` 前后检查 terminal/disposed：若在窗口中被 `Clear`/`Interrupt` 取消或 `Dispose`，直接走 `FinishExecution` 收尾而不启动命令体。`AcceptUnderLock` 在 `_pendingQueue` 非空或 `_startingInProgress` 为 1（已出队未进入 Started）时一律入队，防止新调用越过正在启动的项；入队时置 `EnqueuedPendingFlag`，`DequeuePendingUnderLock` 遇到尚未宣告的队头返回 null，`CompleteAccept` 在 Enqueued handler 返回后清位并踢一次 `TryStartPendingAsync`，确保 Enqueued 不会晚于 Dequeued/Started/Completed；`ExecuteCoreAsync` 进入 Started 前清掉 `_startingInProgress`，避免排空线程同步阻塞命令体时挡住空余容量。

**事件投递的两处防线**：显式强类型事件访问器经 `AddTypedHandler` / `RemoveTypedHandler` 的 `Interlocked.CompareExchange` 增删（`+=` 在显式访问器里不是编译器的 CAS 版本）；`SynchronizationContext.Post` 自身的异常在 `PostEvent` / `PostEventTyped` / `RaiseCanExecuteChanged` 里被 `ReportHandlerException` 吞掉 —— 处理器异常与调度异常同一种后果，不能让 `Started` 的投递在 try 之前穿出去占住槽位。

**外部取消事件 lane**：per-execution `ExecutionEventLane`（`CommandPipeline` 内部类）用私有队列入队 `LaneEvent`（捕获 handler 与事件参数副本），ThreadPool 单泵 FIFO 投递；`DispatchLaneEvent` 先 `item.WaitForEventDispatch()` 等预终态内联事件结束。`EventBusy` 在预终态事件期间置位，`EndEventDispatch` 清零并在需要时用 `Monitor.PulseAll` 唤醒 lane（不自旋）；lane 表只在外部取消冷路径分配。
