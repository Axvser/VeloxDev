# TimeLine 扩展

> 契约：`Src/Core/VeloxDev.Core/Interfaces/Tickable/`。
> 实现：`Src/Core/VeloxDev.Core/TimeLine/`。生成器：`Src/Generators/VeloxDev.Core.Generator/Writers/TickWriter.cs`。
> 架构与不变量见同目录 `architecture.md`。

给用户的扩展点有两类：**写一个 `[Tickable]` 生成的行为**（默认 `Owner` 线程模式），以及**给 channel 换一个宿主帧驱动**（`ITickFrameDriver`）。其余（事件参数族）是给 `TransitionSystem` 消费的，不该在这里扩。

---

## 一、扩展点地图

| 扩展点 | 在哪 | 谁该用 |
|---|---|---|
| `[Tickable(channel, fps, Weak, Order, ThreadMode, FixedMode)]` | `TimeLine/TickableAttribute.cs` 的 `TickableAttribute` | **首选**：声明一个行为；`Weak = true` 走弱注册（channel 不 root 该对象）；`Order = N` 指定执行顺序（缺省 0，越小越先）；`ThreadMode` 缺省 `Owner`，可选 `Background`；`FixedMode` 缺省 `Step`，可选 `Batch`，生成器在注册前总是用 `SetFixedUpdateMode` 绑定通道模式 |
| `TickThreadMode`（`Owner = 0` / `Background = 1`） | `TimeLine/TickThreadMode.cs`；`TickableAttribute.ThreadMode` | `Owner`：注册时捕获 `SynchronizationContext.Current`，钩子在宿主上下文线程执行；`Background`：在泵线程/回调线程执行 |
| `TickFixedMode`（`Step = 0` / `Batch = 1`） | `TimeLine/TickFixedMode.cs`；`TickableAttribute.FixedMode`；`TickManager.SetFixedUpdateMode` | 通道级固定步投递模式；首次显式设置绑定，之后不同值报 `FixedMode` 错误并保留原模式；未知枚举归一为 `Step` |
| 生成的 `InitializeTickable()` / `CloseTickable()` | `TickWriter.cs` 的 `GenerateBody` 模板 | 与上一条配对，**必须由你调**；`InitializeTickable` 展开成 `SetFixedUpdateMode(FixedMode, "{Channel}")` +（`fps >= 1` 时）`SetTargetFPS` + `RegisterGeneratedBehaviour[Weak](this, "{Channel}", ThreadMode.X, SynchronizationContext.Current)`，`CloseTickable` 展开成 `UnregisterGeneratedBehaviour` |
| 生成的显式接口实现与 `partial void` 钩子：`Awake`/`Start`/`Update`/`LateUpdate`/`FixedUpdate`/`FixedBatch`/`Exit` | `TickWriter.cs` 的 `GenerateBody` 与对应 `partial void` 声明 | 接口成员（`ITickable.Invoke*`、`ITickableLifecycle.InvokeExit`、`ITickableOrder.Order`）全显式实现，公开面只有 `InitializeTickable`/`CloseTickable`；生成类**总是**同时实现 `InvokeFixedUpdate` 与 `InvokeFixedBatch` 并声明两个 `partial void`，运行时只调与通道模式匹配的那个 |
| `ITickableOrder`（`Order`） | `Interfaces/Tickable/ITickableOrder.cs`；手写实现或 `TickableAttribute.Order` 生成 | 指定行为在同一 channel 各阶段中的执行顺序；未实现按 0 |
| `ITickableLifecycle`（只有 `InvokeExit`） | `Interfaces/Tickable/ITickableLifecycle.cs`；`[Tickable]` 自动生成并转发到 `Exit` | 移除收尾钩子（移除结算、`RemoveChannel` 拆卸）；停止/重启/暂停不调 |
| `ITickFrameDriver`（`Attach(Action)` / `Detach()`） | `Interfaces/Tickable/ITickFrameDriver.cs` | 宿主把渲染/vsync 帧作为 channel 的帧源；挂上后替换内置定时泵 |
| `TickManager.SetFrameDriver(driver, channel)` / `GetFrameDriver(channel)` | `TickManager.cs` 的静态门面 + `LoopChannel.cs` 的 `SetFrameDriver` | 运行中热插拔/摘除宿主驱动；传 null 恢复内置泵；查询不创建 channel |
| `TickManager.RegisterBehaviour*` / `RegisterBehaviourWeak*` / `UnregisterBehaviour`（internal）与生成入口 `RegisterGeneratedBehaviour[Weak]` / `UnregisterGeneratedBehaviour`（`[Experimental("VELOXTICK001")]` + `[EditorBrowsable(Never)]`） | `TickManager.cs` 的静态门面 + `LoopChannel.cs` 同名方法 | **闭合的手写面**：手写只能经 `InitializeTickable()`/`CloseTickable()`；生成入口直接调是编译错误，`VeloxDev.Core.Test` 经 `InternalsVisibleTo` 用 internal 方法 |
| `TickManager.Bus(channel)`（实例版） | `TickManager.cs` 的 `TickManager.Bus` 静态门面 | 让一条动画与 channel 共用时间轴 |
| `TickManager.SetFixedUpdateMaxSteps` | `TickManager.cs` 的静态门面 + `LoopChannel.cs` 同名方法 | 限制 Step 模式单次 `Advance` 的补步数；小于 1 静默忽略；Batch 模式忽略该上限；欠账无上限保留 |
| `TickManager.SetFixedUpdateMode` | `TickManager.cs` 的静态门面 + `LoopChannel.cs` 的同名方法 | 绑定通道级固定步模式（首次显式调用生效，之后不同值报 `OnBehaviorError` `Stage = "FixedMode"` 并保留原模式），下一泵迭代生效 |
| `TickManager.SkipFixedSteps` | `TickManager.cs` 的静态门面 + `LoopChannel.cs` 的同名方法 | 原子排队跳过请求，由泵在 `Advance` 后与 Step 每步之后消费；缺失通道不创建，`<= 0` 忽略；结果计入 `FixedSkippedSteps` |
| `TickManager.SetFrameBudget(TimeSpan, channel)` | `TickManager.cs` 的静态门面 + `LoopChannel.cs` 的 `SetFrameBudget` | 设定长帧判定预算；≤0 关闭；下一帧生效 |
| `TickManager.GetStatistics(channel)` + `TickChannelStatistics` | `TickManager.cs` 的静态查询 + `TickChannelStatistics.cs` | 帧率、最近 256 个更新间隔的均值/百分位/最大值、固定步欠账与跳过数、长帧计数；缺失通道返回 null 且不创建 |
| `TickManager.TryStopAsync(channel)` | `TickManager.cs` 的静态门面 + `LoopChannel.cs` 的 `TryStopAsync` | 停止并返回泵是否在 1000ms 预算内确认退出；`StopAsync` 同签名不返回结果 |
| `TickManager.RemoveChannel(channel)` | `TickManager.cs` 的静态门面 + `LoopChannel.cs` 的 `TryBeginRemoval` / `CompleteRemoval` | 停止后从进程级注册表移除并同步收尾已注册行为；同名命令之后新建通道 |
| `FrameEventArgs` 固定步元数据 + `FixedInterpolationAlpha` | `FrameEventArgs.cs`；由 `LoopChannel.FillFixedMetadata` / `ComputeFixedInterpolationAlpha` 写入 | 在任意钩子里读取固定步序号、挣得/欠下/跳过步数、步长、余数比例、epoch 与 `[0,1)` 插值系数 |
| `FixedBatchEventArgs`（`: FrameEventArgs`） | `TimeLine/FixedBatchEventArgs.cs`；`LoopChannel.RunFixedBatchStage` 写入 | Batch 模式 `InvokeFixedBatch` 的参数：`FirstStepIndex`/`Steps`，继承字段给出整批跨度与批末状态；池化对象，不可跨调用保存 |
| 全局 channel 事件 `OnChannelStarted/Paused/Resumed/Stopped` | `TickManager.cs` 的 `OnChannel*` 静态事件 | 观察 channel 生命周期 |
| `TickChannelEventArgs`（含 `ChannelName`） | `TickChannelEventArgs.cs` | 上一条的参数 |
| 全局错误事件 `OnBehaviorError` + `TickBehaviorErrorEventArgs`（`ChannelName`/`Stage`/`Exception`） | `TickManager.cs` 的 `OnBehaviorError` 与 `LoopChannel.cs` 调用的 `ReportBehaviorError` | 观察钩子与主线程队列里的异常；在循环线程上触发，处理器里不要做重活 |
| `TimeLineEventArgs` | `TimeLineEventArgs.cs` | `TransitionSystem` 的 `TransitionEventArgs` 的基类（`Handled` / `DeltaTime` / `TotalTime`） |
| `ExecuteOnMainThread` | `LoopChannel.cs` 的 `ExecuteOnMainThread` 与 `TickManager.cs` 的静态转发 | **死扩展点**，见 §五 |

**不需要扩展的**：`ITickable` 本身（实现全由生成器产出）；`ITickableOrder`/`ITickableLifecycle` 也由生成器实现，手写 `ITickable` 才需要自己实现。

---

## 二、官方做法 vs 看着能编译、但错的捷径

### 1. 定一个行为 —— 生成器，而不是手写接口

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | `[Tickable("我的通道", fps: 30, Order = 5)] public partial class Foo { partial void Update(FrameEventArgs e) { ... } }`，然后在合适的时机调 `InitializeTickable()` | 生成器补一个 partial 部分，显式实现 `ITickable` + `ITickableOrder` + `ITickableLifecycle` 的成员，把 `Invoke*` / `InvokeExit` 转成你那些 `partial void`；`Order` 缺省 0，同序保持注册顺序；`ThreadMode` 缺省 `Owner`，`InitializeTickable()` 传当前 `SynchronizationContext`，钩子自动在宿主上下文线程运行 |
| ❌ 捷径 | 手写 `class Foo : ITickable { public void InvokeUpdate(FrameEventArgs e) ... }` 再自己注册 | 没有公开的手写注册入口：`TickManager.RegisterBehaviour*`/`UnregisterBehaviour` 是 internal，生成入口 `RegisterGeneratedBehaviour*` 调了报 `VELOXTICK001`。手写 `ITickable` 只能自己实现全部成员（模板见 `TickWriter.cs` 的 `GenerateBody`），且拿不到生成器的 `SetTargetFPS`/`Order`/生命周期转发；必须用 `[Tickable]` + `InitializeTickable()` |
| ❌ 捷径 | 靠注册先后决定执行顺序 | 顺序按 `(ITickableOrder.Order, 注册序号)` 稳定排序；想指定顺序就写 `[Tickable(Order = N)]` 或实现 `ITickableOrder`，`N` 越负越先 |
| ❌ 捷径 | 贴了 `[Tickable]` 就以为生效 | 特性**只有生成器读**（`TickWriter.ReadTickableConfig`），运行时的 `TickManager` 从不反射它。而不调 `InitializeTickable()` 就永远不注册（生成器也不会替你调） |
| ❌ 捷径 | `[Tickable]` 贴在**非 partial** 类上 | 生成器**静默跳过**：`Analizer.cs` 的 `IsCandidateClass` 要求 `IsPartialClass(declaration)`。编译通过、什么都不生成 |
| ⚠️ 注意 | `fps` 参数传 `-1`（默认） | `TickWriter.GenerateBody` 里 `TargetFPS >= 1` 不成立，**整句 `SetTargetFPS` 不生成**。想要帧率就得写正数 |
| ⚠️ 注意 | 手写调 `TickManager.RegisterGeneratedBehaviour*` / `UnregisterGeneratedBehaviour` | 它们带 `[Experimental("VELOXTICK001")]`，手写调用是编译错误；生成文件用 `#pragma warning disable VELOXTICK001` 包裹才算合法 |
| ⚠️ 注意 | 需要后台线程却留默认 `Owner` | 默认 `Owner` 会把迭代投递到注册时捕获的 `SynchronizationContext`；宿主上下文忙时钩子会等待。像 `TreeHelper` 那样自带背压/合并的行为应显式 `ThreadMode = TickThreadMode.Background` |
| ⚠️ 注意 | 同一 channel 注册两个不同的非空 Owner 上下文 | 第二条在结算时通过 `OnBehaviorError` 报 `Stage = "ThreadMode"` 并回退后台线程；channel 只绑定第一条的上下文，直到 `RemoveChannel` |

### 2. 生命周期 —— 用钩子，不要在构造函数里注册

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | 在钩子（`Awake`/`Start` 准备状态，`Exit` 收尾）；注册由调用方在合适的时机调 `InitializeTickable()`，注销调 `CloseTickable()` | 注册/注销共用 FIFO 队列，泵线程按调用顺序结算（`TickManager.ProcessBehaviorOperations`）：注册结算只跑 `Awake`，`Start` 延后到首次帧阶段前由 `InvokePendingStarts` 按派发顺序补跑（先于本轮 FixedUpdate/Update）；注销结算跑 `Exit` 后出存储 |
| ❌ 捷径 | 构造函数里 `InitializeTickable()` | 入队的是 `this`，泵线程一旦结算就立刻 `InvokeAwake`——**对象的构造还没走完就可能先跑 Awake**。`Examples/Tickable/WPF/Demo/MainWindow.xaml.cs` 是在 `Loaded` 里调的，不是构造里 |
| ❌ 捷径 | 依赖「停 channel 再启」或重复注册来重跑 `Awake`/`Start` | 停/启（`StopAsync` → `Start`）不重跑钩子；已注册实例的重复注册是幂等空操作（`ProcessBehaviorOperations` 查两个存储后直接忽略）。只有先 `CloseTickable()` 让移除结算完成（或先注销再注册按 FIFO 结算）才会重新跑起始钩子 |
| ⚠️ 陷阱 | 以为 `StopAsync` / `RestartAsync` / `Pause` 会调 `Exit` 做清理 | **不会**。行为跨重启保留，停/重启/暂停 channel 不触发 `Exit` 与 `Start`；要按泵线程结算顺序收尾用 `CloseTickable()`，`RemoveChannel` 则在调用线程同步对所有已注册行为跑 `Exit`。单个钩子抛异常被隔离并报给 `OnBehaviorError`（`Stage` = `Awake`/`Start`/`Exit`），不跳过同组后续钩子 |
| ⚠️ 陷阱 | 首次帧前就 `CloseTickable()` 或通道被拆 | `Start` 还没跑就被移除：`Awake` 与 `Exit` 跑了，`Start` 永远不跑；依赖 `Start` 初始化的清理会扑空 |
| ⚠️ 陷阱 | 没先 `CloseTickable()` 就再注册一次 | 不报错也不重复：第二次注册是空操作，`Awake`/`Start` 只跑一次、只派发一次；要重跑先注销并等移除结算（`ProcessBehaviorOperations`） |

### 3. 线程模式 —— 默认 `Owner`，显式 `Background` 才自己编组

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | 留默认 `ThreadMode = Owner`（生成器传 `SynchronizationContext.Current`），钩子直接碰宿主绑定状态 | 内置泵把整次迭代投递到该上下文且同一时刻只排一次；宿主驱动在宿主线程内联、否则投递到上下文；无上下文时无报错回落 Background |
| ✅ 官方 | 确实需要独立后台线程（不碰宿主状态、不能等 UI）才写 `ThreadMode = TickThreadMode.Background` | 钩子留在泵线程/宿主回调线程；跨线程共享数据用 `Interlocked`/`Volatile` + 不可变报告或队列，宿主侧**轮询**（见 `Examples/Tickable/WPF/Demo/MainWindow.Hooks.cs` 的 `Report` 与 `RecordIf`） |
| ❌ 捷径 | 用 `Background` 后在钩子里直接 `Dispatcher.Invoke(...)` 回 UI 线程，或依赖 `ExecuteOnMainThread` | `ExecuteOnMainThread` 排的还是 channel 自己的迭代线程（见 §五）；阻塞回投可能卡住驱动线程或与宿主上下文互等，异常只报给 `OnBehaviorError` |
| ⚠️ 混合 | 同一 channel 混用 Owner 与 Background（或冲突 Owner） | 绑定上下文后 Owner 行为在上下文内联，其余经 `RunOnBackgroundThread` 到线程池并等待完成；仍按 `(Order, 注册序号)` 串行；冲突注册报 `ThreadMode` 错误。稳态帧在 `TickManager` 内零分配（`PostHostFrameToOwner` / `RunOnBackgroundThread` / `RunOnOwnerContextSync` 复用状态与委托，见 architecture §六·33）；自定义钩子、`ITickFrameDriver` 或宿主 `SynchronizationContext.Post` 自己不要逐帧建闭包 |

### 4. 让动画与 channel 共用时间轴 —— 传 `Bus`，不要各用一条

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | `Transition<T>.Execute(target, timeline: TickManager.Bus(channel))` | 一次 `Pause()` 同时冻住帧回调与动画，rate 同时乘两者（`TickManager.Bus` 的注释与 `LoopChannel.Bus`） |
| ❌ 捷径 | 动画用默认时间轴 | 两条钟各自走：暂停 channel 动画不停，反之亦然 |
| ❌ 捷径 | 用 `TickManager.Bus(channel)` 去**创建** channel | 它对不存在的 channel 返回 `null`，**刻意不创建**（`TickManager.Bus` 的注释）。要创建得调 `Start`/`InitializeTickable` 之类的命令面 |

### 5. 暂停 / 倍速 —— 用 channel 的，不要另建一套

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | `TickManager.Pause/Resume/SetTimeScale(channel)` | 全部落在 channel 的总线上（`LoopChannel.SetTimeScale` / `Pause` / `Resume`），停摆时泵 park 在总线上、**零唤醒**（`Pump`/`PumpAsync` 里 `if (!_bus.IsAdvancing)` 上方的注释） |
| ❌ 捷径 | 自己在一个 `bool _frozen` 上判、在钩子里 `return` | 泵仍在按目标帧率唤醒，暂停的 channel 还在烧 CPU；而且 `TotalTime` 会继续走，因为 `TotalTime` 是**总线**的，不是你的标志的（`CreateFrameEventArgs` 的注释与 `UpdatePerformanceStats`） |
| ⚠️ 陷阱 | `SetTimeScale(0)` 之后调 `Resume()` | 不会恢复。rate 为 0 是「冻结不是暂停」，`Resume` 只解除暂停（`Timing/TimeSourceCore.cs` 的 `Resume` 注释）。要恢复得把 rate 调回非零。demo 的单元格工具提示明说这条（`MainWindow.xaml.cs` 的 `ChannelLine.ToolTip`） |

### 6. 目标帧率与固定步长 —— 走对公器的入口

| 想改 | 用 | 为什么 |
|---|---|---|
| 目标帧率 | `SetTargetFPS(fps, channel)` | 入队，由**泵**在下一轮迭代里同时改 `_targetFPS` 与 `_cachedTargetFrameDurationTicks`（`TickManager.ProcessConfigChanges`）——两者必须同时生效 |
| 固定步长 | `SetFixedUpdateInterval(ms, channel)` | **不走配置队列**，用 `_pendingFixedIntervalMs` 交给**泵线程**在 `Advance` 前落（`SetFixedUpdateInterval` 写入、`PumpOnce` 取走）。从外部线程写 `Step` 会与 `Advance` 争它要重置的累加器 |
| 固定步上限 | `SetFixedUpdateMaxSteps(n, channel)` | 同样经 `_pendingFixedMaxSteps` 交给泵线程在 `Advance` 前落；小于 1 静默忽略（与 `SetFixedUpdateInterval` 同规矩），不在运行中直接写采样器的 `MaxStepsPerCall`；只切 Step 模式，Batch 模式忽略，采样器本身永不丢步 |
| 固定步模式 | `[Tickable(FixedMode = TickFixedMode.Batch)]` 或 `SetFixedUpdateMode(mode, channel)` | 通道级模式，首次显式绑定生效；之后不同值通过 `OnBehaviorError` 报 `Stage = "FixedMode"` 并保留原模式（运行中与已绑定都拒绝改值）；生成类总是两个钩子都在，切换模式不搬代码 |
| 跳过欠步 | `SkipFixedSteps(steps, channel)` | 跨线程原子排队，由泵在 `Advance` 后与 Step 每步之后消费；Step 当前 `MaxStepsPerCall` 切片已交付不可取消，跳过作用于之后的欠账；Batch 整批交付后通常无可跳过；缺失通道不创建 |
| 批固定步钩子 | `partial void FixedBatch(FixedBatchEventArgs e)`（Batch 模式）；`partial void FixedUpdate(FrameEventArgs e)`（Step 模式） | 生成类总是声明两个 `partial void` 与显式实现；同一通道行为按 `(Order, 注册序号)` 派发，`Handled` 阻止本批剩余行为，异常逐行为隔离但时间照常记账（不重放）；不可缓存参数对象 |
| 固定步插值系数与元数据 | 读 `FrameEventArgs.FixedInterpolationAlpha` 与 `FixedStepIndex`/`FixedEarnedSteps`/`FixedPendingSteps`/`FixedStep`/`FixedAccumulatorFraction`/`FixedEpoch`/`FixedSkippedSteps` | `FixedInterpolationAlpha` 由 `ComputeFixedInterpolationAlpha` 在本次唤醒固定步之后算；`[0,1)`，有欠步时 0，FixedUpdate 固定 0，FixedBatch 取 `FixedAccumulatorFraction`；Update/LateUpdate 报告最近交付的固定步；池化对象，不可跨帧保存 |
| 帧预算与长帧计数 | `SetFrameBudget(budget, channel)` + 读 `GetStatistics` | 先经 `_pendingFrameBudgetTicks` 交到泵线程，下一帧前生效；产生的 Update 帧间隔严格大于预算才计 `LongFrameCount`（首帧无间隔）；≤0 关闭（不清既有计数）。它只统计，不改变排帧或限速 |
| 统计快照 | `TickManager.GetStatistics(channel)` | 查询走 `_channels.TryGetValue`，不存在返回 null 且不创建；不可变快照，百分位在查询时对窗口副本排序计算；`FixedPendingSteps`/`FixedSkippedSteps` 来自泵发布的字段；停止时计数清零，配置保留 |
| 停止结果与拆卸 | `TryStopAsync(channel)` / `RemoveChannel(channel)` | `TryStopAsync` 返回泵是否在 1000ms 内确认退出（缺失或未运行也为 true）；`RemoveChannel` 仅对未运行通道生效，同步跑 `Exit`、丢弃未结算操作、不触发 `OnChannelStopped`；之后同名命令新建默认配置通道 |
| ❌ 捷径 | 直接改 `FrameEventArgs.TargetFPS` / `FixedInterpolationAlpha` | 属性是 `internal set`（`FrameEventArgs.cs`），外部改不了；就算在测试里能改也只影响这一帧，下一帧 `CreateFrameEventArgs` 会重写 |
| ❌ 捷径 | 用上一帧的 `FrameEventArgs` 在 Update 与 LateUpdate 之间缓存状态 | 两者共用同一个对象且每帧回收重写；要跨钩子传值用自己的字段 |

### 7. 宿主帧驱动 —— 用 `SetFrameDriver` 替换内置泵，不要自己再起一条循环

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | 实现 `ITickFrameDriver`：`Attach(Action)` 订阅宿主帧源并保存回调、每来一帧调用一次；`Detach()` 取消订阅；调 `TickManager.SetFrameDriver(driver, channel)`（运行中可直接热插拔；传 `null` 恢复内置泵） | 同一 channel 只有一个活跃驱动；内置泵完全停摆，没有第二次定时器唤醒；`PumpOnce` 仍按 `TargetFPS` 与固定步上限门控；被替换驱动摘除后的回调被代数检查丢弃 |
| ✅ 官方 | 停止/重启只依赖 channel 的 `StopAsync`/`Start`；`RemoveChannel` 收尾 | 停止会 `Detach` 当前驱动并保留配置，下一次 `Start` 重挂同一驱动；`RemoveChannel` 清配置并摘除已挂接驱动 |
| ❌ 捷径 | 在 `Attach` 里另起 `Timer`/线程循环，或同时期望 `UseAsyncLoop` 驱动同一个 channel | 两个驱动源会与宿主帧竞争；`UseAsyncLoop` 只影响未挂宿主驱动的内置泵（Owner 模式固定走上下文投递泵） |
| ❌ 捷径 | 在 `Attach` 内同步调用回调、或假设 `Detach` 后先前回调不会被执行 | `Attach` 应尽快返回再开始投递；channel 虽会丢弃摘除后到达的回调，但驱动自己仍应在 `Detach` 停止投递 |
| ❌ 捷径 | 宿主帧很快时自己在回调里补多帧或改写帧率 | 每帧回调最多一次 `PumpOnce`，Update 由 `_nextFrameDeadline` 门控；超速帧不增产出，慢帧只产迟到帧 |
| ⚠️ 注意 | 同一 `ITickFrameDriver` 实例重复 `SetFrameDriver` 或挂多个 channel | 同实例重复设置是空操作（要重挂先换新实例或 detach）；一个实例只挂一个 channel |

---

## 三、步骤清单：新增一个 Tickable 式行为

1. **确认你要的是这条循环**：需要一条与 UI 渲染无关、能独立调速、暂停时不占 CPU 的帧泵。若你要的是「UI 线程上出帧的动画」，用 `TransitionSystem`，别用这里。
2. **建类，标 `partial`**（不 partial 生成器静默跳过，`Analizer.cs` 的 `IsCandidateClass`）。
3. **贴特性**：`[Tickable("通道名")]`；要帧率就写 `fps: 正数`（`-1` 不生成 `SetTargetFPS`）；要排序写 `Order = N`（缺省 0，越小越先；同序按注册顺序）；由别的对象拥有生命周期时加 `Weak = true`（生成 `RegisterGeneratedBehaviourWeak`）；线程模式缺省 `ThreadMode = Owner`（传当前 `SynchronizationContext`，无上下文回落泵线程），确需后台语义才写 `ThreadMode = TickThreadMode.Background`；固定步模式缺省 `FixedMode = Step`，要一次醒来交付全部欠步就写 `FixedMode = TickFixedMode.Batch`（同一通道的生成行为必须声明相同模式，首个 `InitializeTickable()` 绑定通道模式）。通道名建议用 `nameof(你的类)`（参照 `TreeHelper.Generic.cs` 的 `[Tickable(channel: nameof(TreeHelper), fps: 10, Weak = true, ThreadMode = TickThreadMode.Background)]`），或 `TickManager.DEFAULT_CHANNEL`。
4. **实现需要的 `partial void` 钩子**（可以一个都不实现——钩子是 `partial void`，不实现就是空体，`TickWriter` 的 `GenerateBody`）：生命周期为 `Awake`/`Start`、帧为 `Update`/`LateUpdate`/`FixedUpdate`（Step 模式）/`FixedBatch`（Batch 模式）、收尾为 `Exit`。
5. **在合适的时机调 `InitializeTickable()`**。参考顺序（`Examples/Tickable/WPF/Demo/MainWindow.xaml.cs` 的 `Loaded` 处理器）：注册 → 配帧率 → 启动 channel。注释写死了理由：注册只入队，由泵在其第一轮迭代里取走并触发 `Awake`，`Start` 在首次帧阶段前补跑，所以这个顺序不影响「生命周期先于第一帧」。
6. **启动 channel**：`TickManager.Start(通道名)`。**这一步不可省**——入队不等于有人排空队列。
7. **在同一时机成对调 `CloseTickable()`**（通常在窗口/控件关闭处），并 `StopAsync`（不 await 是合理的：泵是后台线程，`MainWindow.xaml.cs` 的 `StopAsync` 调用）。要按泵线程移除结算跑 `Exit`，在 `StopAsync` 之前调 `CloseTickable()`；只停不注销时钩子不跑，停止后也可用 `RemoveChannel` 在调用线程同步收尾（未结算的注销/注册会被丢弃）。
8. **钩子线程**：默认 `Owner` 下钩子已在宿主上下文线程，可直接碰宿主绑定状态；只有显式 `Background` 才需要按「数据只往外发，不往回编组」写 `Interlocked`/`Volatile` 字段 + 队列由宿主轮询。
9. **若要动画共享这条时间轴**，把 `TickManager.Bus(通道名)` 传给 `Execute(target, timeline)`。
10. **若要宿主渲染/vsync 驱动 channel**：实现 `ITickFrameDriver` 并 `TickManager.SetFrameDriver(driver, 通道名)`；`Attach` 只订阅并保存回调，回调每帧触发一次；停止/替换由 channel 负责 `Detach`。
11. **加测试**：参照 `Src/Test/Unit/Core/VeloxDev.Core.Test/TimeLine/TickManagerTests.cs`（channel 生命周期）、`TickableBusTests.cs`（总线与动画共享）、`TickableAttributeTests.cs`、`WeakTickableTests.cs`（弱注册可回收）、`TimeLineEventArgsTests.cs`、`TickManagerOrderTests.cs`、`TickManagerLifecycleTests.cs`、`TickManagerInterpolationTests.cs`、`TickManagerSinglePumpTests.cs`、`TickManagerFrameDriverTests.cs`、`TickManagerOwnerModeTests.cs`、`TickWriterTests.cs`。

---

## 四、联动清单

改本模块时必须同步检查的位置：

| 改动 | 联动 |
|---|---|
| 加/改 `ITickable` 的成员 | ① 契约文件 `Interfaces/Tickable/ITickable.cs` ② `TickWriter` 的 `GenerateBody` 模板与 `GenerateBaseInterfaces` ③ 各个 `partial void` 声明（当前含 `InvokeFixedUpdate`/`InvokeFixedBatch`）④ 所有手写 `ITickable` 实现（Core 的 `SurfaceOverflowTicker`、测试 `TickProbe`/`Counter`/`OrderProbe`/各私有探针）⑤ `Src/Test/Unit/Core/VeloxDev.Core.Test/TimeLine/` ⑥ `Examples/Tickable/WPF/Demo/` |
| 加/改可选接口 `ITickableOrder` / `ITickableLifecycle` | ① `Interfaces/Tickable/` 下各自文件 ② `TickWriter.GenerateBaseInterfaces` / `GenerateBody`（显式 `ITickableOrder.Order`、`ITickable.Invoke*`、`ITickableLifecycle.InvokeExit` 与对应 `partial void`）③ `TickManager.ReadOrder` / `CompareOrder` / `ProcessBehaviorOperations` / `InvokePendingStarts` / `CompleteRemoval` / `InvokeHook` / `ExecuteStage` ④ 测试 `TickManagerOrderTests` / `TickManagerLifecycleTests` / `TickWriterTests` |
| 加/改 `[Tickable]` 的参数 | ① `TickableAttribute.cs` ② `TickWriter.ReadTickableConfig`（位置参数 + 命名参数两条读取路径，**命名参数覆盖位置参数**；`Weak` 决定 `GenerateBody` 用 `RegisterGeneratedBehaviour` 还是 `RegisterGeneratedBehaviourWeak`；`Order` 展开到显式 `ITickableOrder.Order`；`ThreadMode` 由 `ParseThreadMode` 解析并展开到生成注册入口，未知值回落 `Owner`；`FixedMode` 由 `ParseFixedMode` 解析，未知值回落 `Step`，总是展开到注册前的 `SetFixedUpdateMode` 调用，注册调用同时传 `SynchronizationContext.Current`）③ `TickableAttributeTests.cs`；改 `Weak` 时加 `WeakTickableTests.cs`，改 `Order`/`ThreadMode`/`FixedMode` 时加 `TickWriterTests.cs` 与 `TickManagerOwnerModeTests.cs` / `TickManagerFixedBatchTests.cs` |
| 加/改宿主帧驱动或 Owner 线程模式 | ① `Interfaces/Tickable/ITickFrameDriver.cs`、`TimeLine/TickThreadMode.cs` ② `TickManager.cs` 的 `SetFrameDriver`/`GetFrameDriver` 与 `LoopChannel.cs` 的 `StartHostDriverLocked`、`OnHostFrame`、`PostHostFrameToOwner`、`OwnerPumpAsync`、`PostedIterationState`、`ReusableYield`、`OwnerSyncDispatchSlot`、`BindOwnerContextLocked`、`InvokeFrameStage`/`InvokeHook`、`RunOnBackgroundThread`/`RunOnOwnerContextSync`、`CompleteRemoval` ③ `TickableAttribute.cs` + `TickWriter.cs`（`ThreadMode` 读取与注册重载）④ `TreeHelper.Generic.cs` 显式 `ThreadMode = Background`（若默认/联动变化需重核其背压语义）⑤ `TickManagerFrameDriverTests.cs` / `TickManagerOwnerModeTests.cs` / `TimeLineAllocationTests.cs` |
| 改 `TriggerAttributes` 的组合方式 | `Src/Generators/VeloxDev.Core.Generator/Base/Analizer.cs` 的 `TriggerAttributes`；`"VeloxDev.TimeLine.TickableAttribute"` 是其中一项。**它同时决定了「哪些类会进入生成器」**，删掉它等于整个特性失效 |
| 改事件参数族的形状 | `TransitionSystem`（`Runtime/TransitionDiagnostics.cs` 的 `Raise`、`Runtime/TransitionInterpreter.cs` 三处 `Args.Handled` 检查、`Effects/Transition.cs` 的 `InvokeError`）+ `Events/TransitionEventArgs{TStage,TValue}.cs`、`Interfaces/TransitionSystem/Enums/{Warn,Error}Stage.cs` + `TimeLineEventArgsTests.cs` |
| 改 channel 的静态 API 面 | `TickManager.cs` 的静态命令面/查询面与 `LoopChannel.cs` 的实例实现；注意**创建型命令走 `GetOrCreateChannel`，查询面与 `StopAsync`/`TryStopAsync`/`RemoveChannel` 走 `TryGetValue` 且不创建缺失通道**（`TickManager.Bus` 的注释写死了这条不对称） |
| 加一条「跨线程可见」的字段 | 检查它的写者是否只在一条泵的线程上：`_state` 那种「一条泵一个字段」的写法见 `Examples/Tickable/WPF/Demo/MainWindow.Hooks.cs` 的 `_updateSeenFrame` / `_lastFixedIndex` 等字段 |
| 改暂停/倍速语义 | 实现全在 `Src/Core/VeloxDev.Core/Timing/TimeSourceCore.cs`；本模块只转发（`LoopChannel.SetTimeScale` / `Pause` / `Resume`） |
| 改固定步长/上限/模式/跳过/插值/元数据 | `Timing/CompensatingTimeSampler.cs`（`Step` setter 清 `_acc`；`MaxStepsPerCall`；`Advance`/`AdvanceAll`/`SkipPendingSteps`；`TimeToNextStep` 供 `ComputeFixedWait`/`ComputeFixedInterpolationAlpha`；`EarnedSteps`/`DeliveredSteps`/`AccumulatorFraction`/`Epoch`/`SkippedSteps`）+ `TickManager.SetFixedUpdateMaxSteps`/`SetFixedUpdateMode`/`SkipFixedSteps` + `LoopChannel` 的 `PumpOnce`/`RunFixedStepsStage`/`RunFixedBatchStage`/`ConsumePendingSkip`/`PublishFixedStatistics`/`ComputeFixedWait`/`ComputeFixedInterpolationAlpha`/`FillFixedMetadata`/`MultiplyTicks`/`ExecuteBehaviorsFixedBatchSync` + `FrameEventArgs.cs`/`FixedBatchEventArgs.cs`/`TickFixedMode.cs` |
| 改统计快照或帧预算 | `TickChannelStatistics.cs` + `TickManager.UpdatePerformanceStats` / `ResetStatistics` / `GetStatistics` / `SetFrameBudget` / `LoopChannel.PublishFixedStatistics`（`_pendingFrameBudgetTicks` 与固定步欠账/跳过发布） |
| 改派发数组或排序 | `TickManager.ProcessBehaviorOperations`（两个存储 `_strongBehaviors` / `_weakBehaviors` 与 `_wrappersNeedSort`）+ `RebuildCachedWrappers` / `BuildSortedWrappersLocked` / `CompareOrder` + `ExecuteBehaviors*Sync`（`_cachedStrongTargets` 与弱目标回收置脏） |

> 本仓库没有 `Docs/`（`git ls-files Docs/` 为空）；依据只取本仓库。

**示例工程**：`Examples/Tickable/WPF/Demo/`（TFM `net10.0-windows`），本模块的**可执行规格**：两球同权重力学、`Drift = Σdt²`、`EffectiveDt = Σdt²/Σdt`，把泵的节奏做成可测量的量（`MainWindow.Hooks.cs` 的头部注释是全部设计意图）。

---

## 五、死扩展点与已失效的钩子

| 扩展点 | 状态 | 依据 |
|---|---|---|
| `ExecuteOnMainThread` | **零调用者**。`Src/` + `Examples/` 下只有 `LoopChannel.ExecuteOnMainThread` 的定义与 `TickManager.ExecuteOnMainThread` 的静态转发。且它的「Main」是 channel 的**泵线程**，不是 UI 线程 | grep `ExecuteOnMainThread` |
| `TimeLineEventArgs.Handled` 是 `virtual` | **全仓库零 `override`**；删它是 API 变更 | grep `override bool Handled` 无命中 |
| `ITickable.Invoke*`（含 `InvokeFixedBatch`）/ `ITickableLifecycle.InvokeExit` 系列 | **只能由泵调**，手写实现在仓库内不存在；生成类把它们的实现写成显式接口成员，类上不出现公开 `Invoke*` | 调用点只有 `ExecuteBehaviors*Sync`、`InvokePendingStarts`、`ExecuteStage`；手写实现只在测试 `TickProbe` 与 `SurfaceOverflowTicker` 等 |
| 通道级 `_useAsyncLoopOverride` | 活的，但**只在 channel 未运行时能设**（`SetUseAsyncLoop` / `ClearUseAsyncLoopOverride` 的 `if (_isRunning) throw`）；只影响未挂宿主驱动且未绑定宿主上下文的内置泵 | — |

本模块的**行为扩展面**是「生成器 + `partial void` 钩子（含 `Exit`）+ `InitializeTickable`/`CloseTickable`」加上「`ITickFrameDriver` + `SetFrameDriver`」与「`TickThreadMode` / `TickableAttribute.ThreadMode`」；手动注册 API 是 internal，生成入口带 `[Experimental("VELOXTICK001")]` 编译门禁。统计查询、帧预算、`TryStopAsync`、`RemoveChannel` 是消费通道状态的 API，不是新的行为契约。默认 `Owner` 模式下钩子自动在注册时捕获的宿主上下文线程执行；只有 `Background` 需要自己处理跨线程；`ExecuteOnMainThread` 的「Main」仍是 channel 自己的迭代线程。
