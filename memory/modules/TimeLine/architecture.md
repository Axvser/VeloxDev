# TimeLine 架构

> 代码：`Src/Core/VeloxDev.Core/TimeLine/` + 契约 `Src/Core/VeloxDev.Core/Interfaces/Tickable/`。
> 依赖：`Timing/`（总线与采样器）。反向：`TransitionSystem/` 的 `TransitionEventArgs : TimeLineEventArgs` 继承本模块的基类（见 §二）。
> 采样循环与帧节奏归 `TransitionSystem`（`FramePacerCore`）；本文写的是**时间轴与事件参数本身**。

---

## 一、这个目录其实是两个不相干的东西

`TimeLine/` 装了两样东西，交集只有 `FrameEventArgs : TimeLineEventArgs` 这一条继承：

| | 是什么 | 谁在用 | 依据 |
|---|---|---|---|
| **A. 事件参数族** | 两个 `EventArgs` 类型（抽象基类 `TimeLineEventArgs` + `FrameEventArgs`），跨模块共用的「回调参数」形状 | `TickManager`（`FrameEventArgs`）；`TransitionSystem` 的 `TransitionEventArgs` 继承本模块基类 | `TimeLineEventArgs.cs`、`FrameEventArgs.cs`、`TransitionSystem/Events/TransitionEventArgs.cs` 的 `TransitionEventArgs : TimeLineEventArgs` |
| **B. Tickable 式帧循环** | 命名 channel、一个活跃帧驱动（内置定时泵或 `ITickFrameDriver`）串行驱动 Update/FixedUpdate/FixedBatch、生命周期钩子、可选排序、统计与帧预算、按 `TickThreadMode` 在宿主上下文或泵线程执行 | Unity 式宿主；Core 内消费者是 `WorkflowSystem/Templates/Helpers/TreeHelper.Generic.cs` 与溢出 ticker `WorkflowInput.EnsureOverflowTicker` | `TickManager.cs`、`LoopChannel.cs`、`BehaviorWrapper.cs`、`ConfigChangeRequest.cs`、`ObjectPool.cs`、`TickChannelStatistics.cs`、`Interfaces/Tickable/ITickFrameDriver.cs`、`Interfaces/Tickable/ITickableOrder.cs`、`Interfaces/Tickable/ITickableLifecycle.cs`、`TimeLine/TickThreadMode.cs`、`TimeLine/TickFixedMode.cs`、`TimeLine/FixedBatchEventArgs.cs`、`TreeHelper.cs` 的 `[Tickable(channel: nameof(TreeHelper), fps: 10, Weak = true, ThreadMode = TickThreadMode.Background)]` 与 `partial void Update`、`GUI/Surface/Overflow/SurfaceOverflowTicker.cs` |

**不解决什么：**

| 你以为在这里 | 其实在哪 |
|---|---|
| 各家 GUI 适配器的帧循环 | 不在这里。各家的定时器由各自的 `TransitionInterpreter.CreateFramePacer` 建立（`Src/Adapters/VeloxDev.<GUI>/TransitionSystem/`） |
| 动画的采样节奏 / FPS 上限 | `TransitionSystem/Runtime/FramePacerCore.cs` + `TransitionInterpreter.RunPassAsync` |
| 时间本身（暂停/倍速/锚点/epoch） | `Timing/TimeSourceCore.cs`。本模块只是**持有**一条总线并用它 |
| UI 线程编组 | `Threading/IThreadDispatcher` + 各家 `UIThreadInspector`。这里的线程是**自己起的后台线程** |
| 序列化 / 场景图 | 没有这个概念。行为按引用相等认：强注册在 `_strongBehaviors`（键比较器 `TickableReferenceComparer`），弱注册用 `ConditionalWeakTable` `_weakBehaviors` 查找、用 `HashSet<BehaviorWrapper>` `_weakWrappers` 枚举与清扫（表键与 wrapper 都只弱持有行为）；见 `LoopChannel.cs` 的 `ProcessBehaviorOperations` |

---

## 二、事件参数族：类型与跨模块基类

| 类型 | 谁产生 | 谁读 | 状态 |
|---|---|---|---|
| `TimeLineEventArgs`（`TimeLineEventArgs.cs`） | 抽象基类 | — | `virtual bool Handled`（**全仓库零 `override`**）+ `DeltaTime`/`TotalTime`（`TimeSpan`，`internal set`）—— 基类给两条链路一份共享的时钟读数 |
| `FrameEventArgs`（`FrameEventArgs.cs`） | `LoopChannel.CreateFrameEventArgs` | 一组 `partial void` 钩子 | 自有属性 `CurrentFPS`/`TargetFPS`/`FixedInterpolationAlpha` + 固定步元数据 `FixedStepIndex`/`FixedEarnedSteps`/`FixedPendingSteps`/`FixedStep`/`FixedAccumulatorFraction`/`FixedEpoch`/`FixedSkippedSteps`（全 `internal set`，池化复用每帧重写）；两个时钟读数在基类 |
| `FixedBatchEventArgs : FrameEventArgs`（`FixedBatchEventArgs.cs`） | `LoopChannel.RunFixedBatchStage` | `ITickable.InvokeFixedBatch` | 自有 `FirstStepIndex`/`Steps`（`internal set`）；继承 `FixedStepIndex = FirstStepIndex + Steps - 1`、`FixedPendingSteps == 0`；`DeltaTime = Steps × FixedStep`，`TotalTime = FixedStepIndex × FixedStep`（`MultiplyTicks` 饱和保护），`FixedInterpolationAlpha == FixedAccumulatorFraction` |
| `TransitionEventArgs`（`TransitionSystem/Events/TransitionEventArgs.cs` 的 `TransitionEventArgs : TimeLineEventArgs`） | `TransitionInterpreter` 的 `Args`、`TransitionDiagnostics` 的 `Error`/`Warn`（各自 `new` 一份带载荷 args）、`Effects/Transition.cs` 的 `CoreExecute` catch | 用户挂在 effect 上的无载荷事件处理器 | `TransitionEventArgs : TimeLineEventArgs`；自有 `Loop`（int，本段第几趟，0 起）/ `Cycle`（long，这个 target 累计走了几趟），都 `internal set`。带载荷的 `Warn`/`Error` 改用派生泛型，见本节末 |

**五个读数（`FrameEventArgs` 的三个自有属性 + 基类的两个时钟）各有来源，都不是随手填的：**

- `DeltaTime` / `TotalTime` 都来自一个 `TimeSample`（`TickManager` 的 `PumpOnce` 里 `_updateSampler.Sample()`）。注释写死了这条（`CreateFrameEventArgs` 的 XML 注释）：速率是**时钟**施加的，不是这里事后缩放的；所以 `TotalTime` 不含停摆期。
- `TargetFPS` 是**配置值**（`CreateFrameEventArgs` 读 `_targetFPS`），`CurrentFPS` 是**实测值**（同方法读 `_currentFPS`，由 `UpdatePerformanceStats` 用墙钟每秒更新一次）。
- `FixedInterpolationAlpha` 是 `ComputeFixedInterpolationAlpha` 在本次唤醒的固定步之后从 `_fixedSampler` 算出的余数比例，落在 `[0,1)`；仍有欠步（`PendingSteps > 0`）时取 0；FixedUpdate 每步的参数固定传 0；FixedBatch 取 `FixedAccumulatorFraction`。池化复用时由 `CreateFrameEventArgs` / `RunFixedBatchStage` 每帧重写。
- 固定步元数据同源于 `_fixedSampler`：`FixedStepIndex`（FixedUpdate 当前步，FixedBatch 批末步，Update/LateUpdate 为已交付步数或 0）、`FixedEarnedSteps`、`FixedPendingSteps`（FixedUpdate 为 `earned - 当前步 - 本轮已跳过`，FixedBatch 为 0，Update/LateUpdate 为 `PendingSteps`）、`FixedStep`、`FixedAccumulatorFraction`、`FixedEpoch`、`FixedSkippedSteps`。`FillFixedMetadata` 负责写入，`CreateFrameEventArgs` 先把它们全部清零。

**stage 是枚举**（定义在 `Interfaces/TransitionSystem/Enums/`）。诊断走两条带载荷的通道，各配一个枚举，值只能取成员 —— 不存在的 stage 名编译不过：

| 枚举 | 成员 | 从哪里发出 |
|---|---|---|
| `WarnStage`（`Interfaces/TransitionSystem/Enums/WarnStage.cs` 的 `WarnStage`） | `Unreadable` | `Sampling/Interpolator.cs` 的 `Prepare` 里 `WarnStage.Unreadable` |
| | `Unsampled` | `Sampling/Interpolator.cs` 的 `Prepare` 里 `WarnStage.Unsampled` |
| | `Dropped` | `Runtime/TransitionScheduler.cs` 的 `if (!awoken)` 分支（Awake 投递被拒）与 `Sampling/SamplerSet.cs` 的 `Apply`（帧被宿主拒收）——**同一个枚举成员，两个不同的事** |
| `ErrorStage`（`Interfaces/TransitionSystem/Enums/ErrorStage.cs` 的 `ErrorStage`） | `Sampling` / `Run` / `Marshaling` | `Sampling/SamplerSet.cs` 的 `ApplyCore` / `Runtime/TransitionInterpreter.cs` 的 `Execute` + `Effects/Transition.cs` 的 `InvokeError` / `Runtime/TransitionInterpreter.cs` 的 `ReportMarshaling`（`ErrorStage.Marshaling`） |
| | `Awake` / `Prepare` | `Runtime/TransitionScheduler.cs` 的 `ErrorStage.Awake` / `ErrorStage.Prepare` |
| | `Start` / `Update` / `LateUpdate` / `Completed` / `Canceled` / `Finally` | `Runtime/TransitionInterpreter.cs` 的 `Report` 调用点（对应各 `ErrorStage`）/ `EmitFrame` / `Execute` 的 catch —— 这六个表示「**那个事件的某个订阅者抛了**」，不是引擎自己的步骤 |

枚举是封闭集合：消费方 `switch` stage 时，新增一个成员会让未覆盖的分支被编译器指出（`switch` 表达式无 `default` 时 CS8509；无 `default` 的 `switch` 语句不报）。引擎侧没有「必须处理每个 stage」的中央 `switch`，所以给枚举加成员不必改引擎代码，但也没有哪个调用点会替你保证新成员被用上。带载荷的 `Warn`/`Error` 把枚举装在 `TransitionEventArgs<WarnStage, string>` / `<ErrorStage, Exception>` 上（`Events/TransitionEventArgs{TStage,TValue}.cs` 的 `Stage` 属性）；无载荷事件用非泛型的 `TransitionEventArgs`（`Events/TransitionEventArgs.cs`），它只有 `Loop`/`Cycle`，没有 `Stage`。

---

## 三、`Handled`：一个属性名，两条互不相干的链路

`Handled` 是一个跨模块 ABI，同一个属性名在两个子系统里含义不同，且两边的读写者完全不同。

### 链路 A —— TickManager：终止本帧这个阶段剩下的行为

- **写**：钩子自己 `e.Handled = true`。
- **读**：各个 `ExecuteBehaviors*Sync` 的循环体**第一句**：`if (frameArgs.Handled || token.IsCancellationRequested) break;`（`LoopChannel.cs` 的 `ExecuteBehaviorsUpdateSync` / `ExecuteBehaviorsLateUpdateSync` / `ExecuteBehaviorsFixedUpdateSync`）。
- **含义**：本帧、本阶段、**剩余**的行为都不跑。已经跑过的不回滚。
- **重置点**：只在 `CreateFrameEventArgs` 里（`frameArgs.Handled = false;`），即**每帧一次**。

### 链路 B —— TransitionSystem：取消这一趟动画

- **写**：`TransitionDiagnostics.Raise`（`Runtime/TransitionDiagnostics.cs` 的 `Raise`）：`if (args.Handled && run is not null) run.Handled = true;` —— 即 effect 的带载荷 `Warn`/`Error` 处理器把 `TransitionEventArgs.Handled` 置上，落到 `run.Handled`。
- **读**：`TransitionInterpreter` 三处：趟循环起点、自动反向的第二趟之前、**每帧**（三处 `Args.Handled` 检查）。任一为真就 `throw new OperationCanceledException()`，走正常取消路径。
- **`Args` 的生命周期**：每个解释器一个（`Runtime/TransitionInterpreter.cs` 的 `Args` 属性），每个解释器只服务一段的一趟，所以 **`Handled` 不跨段**。

### 两条链路的三条实用结论

1. **`Handled` 在 Update 与 LateUpdate 之间不重置。** 同一个 `frameArgs` 对象先传给 `ExecuteBehaviorsUpdateSync` 再传给 `ExecuteBehaviorsLateUpdateSync`（`TickManager` 的 `PumpOnce` 里连续两次调用），中间没有清位。**在 Update 里置上 `Handled`，本帧的整个 LateUpdate 被跳掉**。WPF demo 把这个做成了一颗按钮并直接计数（`Examples/Tickable/WPF/Demo/MainWindow.Hooks.cs` 的 `Update` 里 `e.Handled = true` 与 `Interlocked.Increment(ref _state.SkippedLateUpdates)`，读数在 `MainWindow.xaml.cs` 的 `Ordering.Text`）。
2. **`FixedUpdate` 每步自建参数**（`LoopChannel.RunFixedStepsStage` 里每步 `CreateFrameEventArgs`，同步/异步泵共用这处），所以 `Handled` **不跨步**，也不与 Update 共享。`FixedBatch` 每次唤醒一个池化 `FixedBatchEventArgs`（全体行为共享，`Handled` 阻止本批剩余行为，下一批重置）。demo 的状态行明说了这条（`MainWindow.xaml.cs` 的 `FixedPump.Text` / `HandledLine.Text`）。
3. **不是每个 args 都能否决。** `TransitionDiagnostics` 造的那份带 `run`（构造参数，`Runtime/TransitionDiagnostics.cs` 的 `run` 参数），置 `Handled` 才落下去；而 `Effects/Transition.cs` 的 `async void CoreExecute` catch 里直接 new 的 `TransitionEventArgs<ErrorStage, Exception>` **没有 run**——在那个处理器里置 `Handled` 什么都不发生（那时这一趟已经结束了）。

---

## 四、Tickable 式帧循环：一个 channel 是什么

**一个 channel = 一条时间总线 + 一组采样器 + 一个活跃帧驱动（内置泵或宿主驱动）。** 没有全局单例状态，channel 之间完全隔离。

```
TickManager.<方法名>(channel)      ← 静态面，全部转发（注册表写操作过 TickManager._channelRegistryGate）
        │  Registries: _channels : ConcurrentDictionary<string, LoopChannel>
        ▼
LoopChannel
   ├ _bus = TimerCore.CreateTimeSource<ITimeSourceControl>()
   ├ _updateSampler : IUncompensatedTimeSampler
   ├ _fixedSampler  : ICompensatingTimeSampler（步长显式 16ms）
   ├ _strongBehaviors : Dictionary<ITickable, BehaviorWrapper>（引用相等）
   ├ _weakBehaviors   : ConditionalWeakTable<ITickable, BehaviorWrapper>
   ├ _weakWrappers    : HashSet<BehaviorWrapper>（只强持有 wrapper，用于枚举与清扫）
   ├ _behaviorQueue   : ConcurrentQueue<TickBehaviorOperation>（注册/注销 FIFO）
   ├ _hostDriver / _activeHostDriver : 配置与已挂接的 ITickFrameDriver（null = 内置泵）
   ├ _ownerContext / _ownerThreadId  : 首个带非空上下文的 Owner 注册绑定的宿主上下文与线程
   ├ _nextFrameDeadline / _iterationState : 跨驱动保留的更新截止点与迭代串行门
   └ 驱动之一 → PumpOnce
        ├ ProcessMainThreadOperations → ProcessBehaviorOperations / ProcessConfigChanges
        ├ 固定阶段：Step → _fixedSampler.Advance() 逐步 / Batch → _fixedSampler.AdvanceAll() 整批
        └ _updateSampler.Sample()    （后，到期才跑 Update + LateUpdate）
```

**总线是 channel 的对外接口，不是内部字段。** `LoopChannel.Bus` 是 public，静态面 `TickManager.Bus(channel)` 也是——它的注释写死了用途：把它传给 `Transition<T>.Execute(target, timeline)` 就能让**动画与帧回调共享同一条时间轴**，一次 `Pause()` 同时冻住两者，rate 同时乘两者。这也是本模块与 `Timing` 的接缝所在。

**所以 `Pause`/`Resume`/`SetTimeScale` 都不在 channel 里实现：**

| 调用 | 实现 | 依据 |
|---|---|---|
| `Pause()` | `_bus.Pause()`，前置守卫 `!_isRunning || _bus.IsPaused` | `LoopChannel.Pause` |
| `Resume()` | `_bus.Resume()`，同一守卫的镜像 | `LoopChannel.Resume` |
| `SetTimeScale(x)` | `_bus.SetRate(x)` **逐字转发**（`=>` 表达式体） | `LoopChannel.SetTimeScale` |
| `TogglePause()` | 看 `_bus.IsPaused` 选边 | `LoopChannel.TogglePause` |

**帧驱动（同一 channel 只有一个活跃驱动）：**

| 驱动 | 何时活跃 | 依据 |
|---|---|---|
| 内置定时泵（同步 `Pump` / 异步 `PumpAsync`） | 未挂接宿主驱动且未绑定宿主上下文；同步/异步由 `EffectiveUseAsyncLoop` 选 | `LoopChannel.Start` / `SetFrameDriver` |
| Owner 内置泵（`OwnerPumpAsync`） | 未挂接宿主驱动但已绑定宿主上下文；`PreciseTimerWait` 等下一次等待，再把一次迭代经缓存的 `SendOrPostCallback` 与泵级 `PostedIterationState` 投递到捕获的上下文，等完成信号后才装下一次等待 | `OwnerPumpAsync`、`PostedIterationState`、`RunPostedIteration` |
| 宿主驱动（`ITickFrameDriver`） | `SetFrameDriver(driver)` 配置后；`Start` 或运行中热插拔调用 `Attach(Action)`，回调每帧调用一次 `OnHostFrame` | `StartHostDriverLocked`、`OnHostFrame` |

- **热插拔替换式**：`TickManager.SetFrameDriver(driver, channel)` 在运行中切换时先递增 `_generation`、取消上一会话令牌并 `InvalidatePendingIteration`，再对被替换驱动 `Detach`，随后按当前配置挂上新驱动或启动内置泵；总线暂停/倍率、采样器（含固定步累加器）、`_nextFrameDeadline`、已注册行为、统计都保留。回调捕获所处会话代数，被替换驱动摘除后的调用一律在 `IsSessionRunnable` 处被丢弃。
- **作废未执行迭代**：切换/停止取消会话令牌，并把状态 1（已投递未执行）的 owner 迭代直接作废并取消其完成信号（`PostedIterationState.Cancel`）；状态 2（执行中）的迭代靠令牌在行为循环之间尽快退出，迭代串行门 `_iterationGate` 保证并发迭代不重叠。宿主回调重叠或重入时 `TryBeginInlineIteration` / `TryBeginPostedIteration` 失败即丢弃该帧。
- **重锚**：切换后首次迭代若 `_nextFrameDeadline` 已落后超过一个目标周期，`PumpOnce` 把它重锚到当前时刻（随后 `AdvanceFrameDeadline` 从该帧起新网格），避免补帧爆发；未落后的截止点原样保留；固定步欠账无上限保留，Step 模式按 `MaxStepsPerCall` 切片辅以 `FIXED_CATCHUP_YIELD_MS` 让出间隔，Batch 模式整批交付。`_nextFrameDeadline` 是 channel 字段，跨驱动保留；首次 `Start` 清零。
- **停止/拆卸**：`TryStopAsync` 对当前活跃驱动生效（宿主驱动 `Detach`，内置泵取消并等待退出），配置的 `_hostDriver` 保留供下一次 `Start` 重挂；`RemoveChannel` 清配置并在已挂接时 `Detach`。

**泵的形状（同步 `Pump`、异步 `PumpAsync`、`OwnerPumpAsync` 与 `OnHostFrame` 共用 `PumpOnce`）：**

| | 单泵 |
|---|---|
| 停摆时 | `WaitWhileStalledAsync(token)` 后 `continue`（同步 `GetAwaiter().GetResult()`，异步 `await`）；清空更新截止点。宿主回调在 `!_bus.IsAdvancing` 时直接返回，不跑迭代 |
| 唤醒时刻 | `min(下一个 Update 截止点, 下一个 FixedUpdate 步边界)`，墙钟量；固定边界由 `ComputeFixedWait` 把 `_fixedSampler.TimeToNextStep` 按 `_bus.Rate` 折算成墙钟并扣掉已耗时；`PendingSteps > 0` 时返回 `FIXED_CATCHUP_YIELD_MS = 1` ms 协作让出。宿主驱动由宿主帧触发，`PumpOnce` 返回的等待只用于内置泵睡眠，宿主驱动忽略它 |
| 同一次唤醒的次序 | 固定步先跑：Step 模式 `Advance(out sample)` 最多交付 `MaxStepsPerCall` 步，其余欠步无上限保留给下一迭代；Batch 模式 `AdvanceAll(out sample)` 忽略该上限一次交付全部欠步，单个 `FixedBatchEventArgs` 调每个行为的 `InvokeFixedBatch` 一次。随后才轮到到期的 Update + LateUpdate；两阶段在同一线程串行，不并发 |
| 每步的 `TotalTime` | Step 固定步 `currentStep * stepTicks`——**每步各自的步序号乘步长**；Batch `TotalTime = FixedStepIndex * stepTicks`、`DeltaTime = Steps * stepTicks`；Update 用 `_updateSampler.Sample()` 给的读数 |
| 参数对象 | Update/LateUpdate 共用一个 `frameArgs`；Step 固定步每步一个，`ExecuteBehaviorsFixedUpdateSync` 后**立刻**还池；Batch 每次唤醒一个 `FixedBatchEventArgs`（独立池 `_fixedBatchEventArgsPool`），全体批行为共享，`ExecuteBehaviorsFixedBatchSync` 后还池。Update 参数带的 `FixedInterpolationAlpha` 在固定步之后算，Step 固定步参数固定 0，Batch 取 `FixedAccumulatorFraction` |
| 尾睡 | Update 用绝对截止网格 `AdvanceFrameDeadline`（墙钟量）：首拍 `frameStart + target`，之后每拍在上一拍截止点加一个周期，迟到超过一个周期才重锚；`Sample().Delta == Zero` 时清网格并退让 `MIN_SLEEP_MS`。固定步用 `ComputeFixedWait`，实际等待取两者较小值 |
| 欠账偿还 | Step 模式 `PendingSteps > 0` 时每次唤醒按 `MaxStepsPerCall` 推进且尾部至少让出 1 ms，欠账保留直到还完或显式跳过；Batch 模式每次唤醒清空欠账 |
| 宿主驱动限速 | 每帧回调最多做一次 `PumpOnce`；Update 仍受 `_nextFrameDeadline` 门控，宿主回调比目标 FPS 快不增加产出帧，慢则产出迟到帧 |

**停摆时 park 而不是轮询**：专用线程不能 `await`，同步版直接 `GetAwaiter().GetResult()` 阻塞一条自有线程，换零唤醒；取消能穿透这个等待，因为总线会观察令牌（`Pump` 里 `if (!_bus.IsAdvancing)` 上方的注释原文）。`Sleep` 按 `MAX_SLEEP_CHUNK_MS = 50` 分块睡（`TickManager.Sleep` 的分块循环）：一次停止在 50ms 内被察觉，而不是等完整个间隔 —— 最低目标帧率下一帧预算有一秒长。

**睡眠原语分平台**：Windows 同步循环用 `PreciseWaitableTimer`（每泵一个高分辨率可等待定时器，不调 `timeBeginPeriod`）；Unix 回退 `PreciseSleep.Sleep`（libc `nanosleep`，因为 `Thread.Sleep(TimeSpan)` 会截成整毫秒）；异步循环两边都用 `PreciseTimerWait`（`Timing` 的共享调度器；宿主注册了 `TimerCore.RegisterTimerWaitScheduler` 后端时按后端完成，如浏览器 WASM 的 `VeloxDev.Core.WebAssembly`（`WebAssemblyCore.AttachAsync` / `AttachHeadless`，`BrowserFrames` 转调）→ `BrowserTimerWait`，见 [VeloxDev.Core.WebAssembly/architecture.md](../VeloxDev.Core.WebAssembly/architecture.md)），等待为零时 `Task.Yield()`。Owner 内置泵同样用 `PreciseTimerWait`。精度由 `TickManagerPrecisionTests` 钉住：60/30 FPS 的均值与 p95、16ms 固定步的 p99 不能出现跨两个 OS tick 的尖刺。

**线程模式（`TickThreadMode`，`[Tickable]` 默认 `Owner`）：**

- **Owner**：注册入队时捕获 `TickThreadMode` 与非空 `ownerContext`（生成器传 `SynchronizationContext.Current`；手写注册入口已关闭，注册只走生成的 `InitializeTickable()`，`TickManager.RegisterBehaviour(...)` 是 internal 供内部与 `VeloxDev.Core.Test` 调用）。第一条带非空上下文的 Owner 注册把 channel 绑定到该上下文与线程（`BindOwnerContextLocked`）；内置泵切到 `OwnerPumpAsync`，把整次迭代投递到该上下文；宿主驱动回调已在宿主线程（`IsOnOwnerThread`：线程 id 或 `SynchronizationContext.Current` 相等）则内联，否则经 `owner.Post` 投递一次。`ownerContext == null` 时回落 Background，不报错。
- **Background**：`[Tickable(ThreadMode = TickThreadMode.Background)]`，或内部两参注册入口默认；有绑定上下文时经线程池分派（`RunOnBackgroundThread`）并在调用线程保持顺序等待。
- **混合模式策略**：channel 只有一个绑定宿主上下文（第一条非空 Owner 决定，直到通道被移除）。Owner 行为要求上下文引用相等；冲突的非空 Owner 注册在结算时通过 `OnBehaviorError` 报 `Stage = "ThreadMode"` 并回退后台路径；Background 在已绑定 channel 上走后台路径。所有行为仍按 `(Order, 注册序号)` 串行分派；未绑定上下文时全部在驱动线程内联。
- **分派快慢路径**：`_ownerContext == null` 或绑定后全部行为都匹配且迭代在 owner 上下文上时，`ExecuteBehaviors*Sync` 走直通循环；否则逐行为经 `InvokeFrameStage` / `InvokeHook` 路由。生命周期钩子同样按包装的快照路由；`CompleteRemoval` 的 Owner 钩子在调用线程不是宿主线程时同步投递到上下文并等待（200ms 预算，超时兜底当前线程），Background 钩子在宿主线程上走后台路径。

**注册与生命周期全走队列，在泵迭代里结算**（顺序即 `PumpOnce` 里的 `ProcessMainThreadOperations` 与随后的固定步/更新步）：

```
iterationStart = GetTimestamp()
ProcessMainThreadOperations()
  ├ ≤64 个 _mainThreadQueue 动作
  ├ ProcessConfigChanges()          目标帧率：_targetFPS 与缓存时长同时改
  └ ProcessBehaviorOperations()     按 FIFO 结算：Add（去重 → wrapper → Awake → 入存储）
                                               Remove（Exit → 出存储 → wrapper.Clear → 还池）
取走 _pendingFixedIntervalMs/_pendingFixedMaxSteps 并落到 _fixedSampler
取走 _pendingFrameBudgetTicks（≥0 时落到 _frameBudgetTicks）
GetCachedWrappers()（仅 _wrappersNeedSort 时 RebuildCachedWrappers）
InvokePendingStarts()（新注册攒下的 Start 按派发顺序补跑，先于固定步/更新帧）
读 _fixedMode：Step → RunFixedStepsStage()：Advance() → 发布统计 → ConsumePendingSkip()
  → 每步 CreateFrameEventArgs(alpha = 0) + FillFixedMetadata → ExecuteBehaviorsFixedUpdateSync → 还池 → ConsumePendingSkip()
  Batch → RunFixedBatchStage()：AdvanceAll() → 发布统计 → ConsumePendingSkip()
  → CreateFixedBatchEventArgs（共享池化）→ ExecuteBehaviorsFixedBatchSync → 还池
若更新到期：_updateSampler.Sample() → CreateFrameEventArgs(..., ComputeFixedInterpolationAlpha()) + FillFixedMetadata
            → ExecuteBehaviorsUpdateSync → ExecuteBehaviorsLateUpdateSync
            → UpdatePerformanceStats（写环形间隔窗口与 LongFrameCount）
```

由此得到三条不变量：

- **注册只入队**（`LoopChannel.RegisterBehaviour`，经生成入口或内部/测试入口），调用顺序与生命周期顺序无关；注册结算 `Awake` 在第一帧体之前（在 `Advance()`/`Sample()` 的上游）；`Start` 延后到首次帧阶段前由 `InvokePendingStarts` 按派发顺序补跑（先于本轮 FixedUpdate/Update），首次帧前被移除则 `Start` 不跑。钩子跑在**泵线程**上（同步泵为 `VeloxDev.Tick[{Name}]` 线程，异步泵为同一个 `Task`），Owner 模式按上文编组。
- **`Awake`/`Start`/`Update`/`LateUpdate`/`FixedUpdate`/`Exit` 各自的异常被 `InvokeHook`/`ExecuteStage` 捕获后上报**（`TickManager.ReportBehaviorError`）：写 `Debug.WriteLine` 并触发静态事件 `TickManager.OnBehaviorError`，循环继续跑，后续钩子与移除不被跳过。**没人订阅时仍是静默半死**（Release 下 `Debug.WriteLine` 不存在）。
- **配置队列由泵排空**，而固定步的步长与单次上限**不走配置队列**（`_pendingFixedIntervalMs` / `_pendingFixedMaxSteps`：静态 setter 写入，泵线程在 `Advance` 前用 `Interlocked.Exchange` 取走）：两个采样器都归泵线程所有，从外部直接写 `Step`/上限会与 `Advance` 争它读写的步长与累加器。通道模式（`_fixedMode`/`_fixedModeBound`）首次 `SetFixedUpdateMode` 绑定后不可改，泵在 `PumpOnce` 读 `Volatile.Read(ref _fixedMode)`；跳过请求 `_pendingSkipFixedSteps` 在 `LoopChannel.SkipFixedSteps` 里跨线程原子累加，泵在 `Advance`/`AdvanceAll` 后与 Step 每步之后用 `ConsumePendingSkip` 取走落到 `_fixedSampler.SkipPendingSteps`。

**常量：**

| 常量 | 值 |
|---|---|
| `DEFAULT_CHANNEL` | `"default"` |
| `MIN_FPS` / `MAX_FPS` / `DEFAULT_TARGET_FPS` | `1` / `1000` / `60` |
| `DEFAULT_FIXED_UPDATE_INTERVAL_MS` | `16` |
| `MIN_UPDATE_INTERVAL_MS` / `MAX_UPDATE_INTERVAL_MS` | `1` / `1000` |
| `MIN_SLEEP_MS` | `1` |
| `MAX_SLEEP_CHUNK_MS` | `50` |
| `RESTART_SHUTDOWN_TIMEOUT_MS` | `1000` |
| `RESTART_QUEUE_CLEAR_TIMEOUT_MS` | `500` |
| `DEFAULT_RESTART_CHECK_INTERVAL_MS` | `5` |
| `THREAD_INACTIVITY_TIMEOUT_MS` | `2000` |
| `DEFAULT_OBJECT_POOL_SIZE`（三个池共用） | `50` |
| 每帧主线程动作上限（`ProcessMainThreadOperations`） | `64`（字面量，非具名常量） |

**线程约定：** 内置泵的同步线程名为 `VeloxDev.Tick[{Name}]`，`IsBackground = true`，`Priority = AboveNormal`（`StartSyncPumpLocked`）。**没有任何 Owner 注册/宿主驱动时，它是一条专起的后台线程，不是线程池、不是 UI 线程、也不是 `SynchronizationContext` 上的；Update 与 FixedUpdate 在这条线程上串行执行。** 异步版（`UseAsyncLoop`）把「线程」换成单个 `Task`，其余语义不变（`Pump` / `PumpAsync` 共用 `PumpOnce`）。`IsUpdateThreadAlive` / `IsFixedUpdateThreadAlive` 读的是活跃标志与最近活动时间戳，反映当前驱动会话的存活/停摆规则。默认 `Owner` 模式把整次迭代或逐行为钩子送到注册时捕获的宿主上下文；只有显式 `Background`（`[Tickable(ThreadMode = ...)]`，内部两参注册入口默认）才在泵线程/回调线程上执行。`TreeHelper` 显式标 `ThreadMode = TickThreadMode.Background`，保留自身「tick 线程判脏、虚拟化趟合并后投回宿主上下文」的背压模型，见 [`WorkflowSystem` 记忆 §3.5](../WorkflowSystem/architecture.md) 与 `TreeHelperTickTests`。

---

## 五、边界：这不是 GUI 适配器的东西

**`Src/Adapters/VeloxDev.*/` 的代码不引用 `TickManager`**；注释中有两类指路：虚拟化相关注释点明节点属性可能由 `BroadcastVisibleItemLayout` 从 tick 线程送达（Avalonia/WPF/Jalium 的小地图浮层等），四家新的宿主帧驱动 XML 注释指向 `TickManager.SetFrameDriver(ITickFrameDriver?, string)` 作为公共入口。各家的帧循环各自由 `TransitionInterpreter.CreateFramePacer` 建立，宿主驱动与 pacer 共用 `ITickFrameDriver`。

它给的是 **Unity 式宿主** —— 游戏循环、Unity 的 MonoBehaviour 集成、或任何想跑一条**独立于 UI 的帧循环**的非 UI 代码：需要「与渲染无关、能自己调速、暂停时不占 CPU 的帧泵」就用它；需要「让动画在 UI 线程上出帧」用 `TransitionSystem` + 适配器。

**Core 内部有一个消费者：**

`Src/Core/VeloxDev.Core/WorkflowSystem/Templates/Helpers/TreeHelper.Generic.cs` 的 `[Tickable(channel: nameof(TreeHelper), fps: 10, Weak = true, ThreadMode = TickThreadMode.Background)]`（弱注册 → 生成器调 `RegisterGeneratedBehaviourWeak(..., ThreadMode.Background, SynchronizationContext.Current)`），channel 在带 `cellSize` 的构造里 `TickManager.Start`，`Install` 里 `InitializeTickable()`，`Uninstall` 里 `CloseTickable()`，`partial void Update` 判脏后执行 `Virtualize` + `BroadcastVisibleItemLayout`。

- `WorkflowInput.EnsureOverflowTicker`（`GUI/Events/WorkflowInput.cs`）在 channel `"SurfaceOverflow"` 上设置 16ms FixedUpdate 间隔并 `RegisterBehaviourWeak(new SurfaceOverflowTicker(input))`，`InvokeFixedUpdate` 驱动 `TickOverflowFromFixedUpdate`；`ClearOverflowRequest` 注销。

**tick 线程只判脏，不碰可见集。** 装了虚拟化的 helper 在 `Install` 时记下 `SynchronizationContext.Current`（或宿主显式设的上下文），`Update` 把 `Virtualize` + `BroadcastVisibleItemLayout` 整趟 post 回该上下文（`TreeHelper.Generic.cs` 的 `partial void Update`），UI 忙时用 `uiPassQueued` 合并，安装版本 `installVersion` 丢弃非当前安装版本的回投；没有上下文时退回同线程执行。`ThreadMode = Background` 是刻意选择：若改用 Owner，宿主上下文忙时整条 tick 会被背压停住，`TreeHelperTickTests` 的合并语义也会改变。在 `VeloxDev.Tick[TreeHelper]` 上改 UI 绑定集合会与 Core 的 `ViewPool` 并发。`[Tickable]` 只装在泛型类 `TreeHelper<T>` 上，`nameof(TreeHelper)` 在泛型内解析为不带参数个数的 `"TreeHelper"`。

---

## 六、不变量

**A. 顺序类**

1. **`InitializeTickable()` 必须由用户代码自己调。** 生成器只**实现**它，不调它（`Src/Generators/VeloxDev.Core.Generator/Writers/TickWriter.cs` 的 `GenerateBody`）。只贴 `[Tickable]` 而不调 = 什么都没发生，且不报错。参照 `TreeHelper` 的 `Install` 与 `Examples/Tickable/WPF/Demo/MainWindow.xaml.cs` 的 `Loaded` 处理器。手写注册入口已关闭：`TickManager.RegisterBehaviour*`/`UnregisterBehaviour` 是 internal，公开的 `RegisterGeneratedBehaviour[Weak]`/`UnregisterGeneratedBehaviour` 带 `[Experimental("VELOXTICK001")]` + `[EditorBrowsable(Never)]`，手写直接调编译失败；生成文件用 `#pragma warning disable VELOXTICK001` 包裹这两个调用。
2. **`Awake` → `Start` → 第一帧体**：注册结算（`ProcessBehaviorOperations`）只跑 `Awake`；`InvokePendingStarts` 在首次帧阶段前把本轮攒下的 `Start` 按派发顺序一次性补跑，先于 `FixedUpdate`/`Update`。首次帧前被移除则 `Start` 不跑，`Exit` 仍跑。不需要用户排序。
3. **`Update` 一定早于 `LateUpdate`**，两者在同一次泵迭代里连续调用（`PumpOnce` 里连续两次 `ExecuteBehaviors*Sync`）。demo 用一个必须为 0 的计数器守这条（`MainWindow.Hooks.cs` 的 `LateUpdate` 里 `OrderViolations` 计数）。
4. **`SetUseAsyncLoop` / `ClearUseAsyncLoopOverride` 只能在 channel 未运行时调**，运行中抛 `InvalidOperationException`（两者的 `if (_isRunning) throw`）。
5. **`CreateFrameEventArgs` 每次必须把 `Handled` 清回 false 并重写 `FixedInterpolationAlpha` 与全部固定步元数据**（`CreateFrameEventArgs` 里 `Handled = false`、`FixedInterpolationAlpha` 与 `FixedStepIndex`/`FixedEarnedSteps`/`FixedPendingSteps`/`FixedStep`/`FixedAccumulatorFraction`/`FixedEpoch`/`FixedSkippedSteps` 清零，随后由 `FillFixedMetadata` 按阶段补齐）。池化对象带着上一帧的值，漏清就是「每帧都被 Handled」或插值系数/元数据沿用上一帧/上一个用途（固定步传 0）。`FixedBatchEventArgs` 用独立池 `_fixedBatchEventArgsPool`，由 `RunFixedBatchStage` 写满所有字段（含继承的固定步元数据与 `FirstStepIndex`/`Steps`）。

**B. 成对类**

6. `InitializeTickable()` ↔ `CloseTickable()`。`TreeHelper` 在 `Install`/`Uninstall` 里成对调，demo 用一对按钮演示（`MainWindow.xaml.cs` 的重新注册/停止重启一对）。
7. `_frameEventArgsPool.Get()` ↔ `Return`，**两条路径都要还**：Update 帧一处、FixedUpdate 每一步一处，都在 `PumpOnce` 内（同步/异步泵共用）。`_fixedBatchEventArgsPool.Get()` ↔ `Return` 在 `RunFixedBatchStage` 内成对。漏还只是少一个复用对象，不报错。
8. `_isUpdateThreadActive` / `_isFixedUpdateThreadActive` 都在泵首行置 true、`Pump`/`PumpAsync` 的 `finally` 里置 false，且只在当前 `_generation` 才清；两个标志成对翻转，分别喂给 `IsUpdateThreadAlive` / `IsFixedUpdateThreadAlive`。
9. **`Start()` 与 `TryStopAsync()` 各自调 `_bus.Resume()`**（两个方法里的 `_bus.Resume()`）：启动要清掉上一个生命周期留下的暂停，否则「暂停中被停掉的 channel 重启后会立刻 park，再也跑不起来」（`Start` 里的注释）；停止也不把暂停状态留给下一个生命周期（`TryStopAsync` 里的注释）。**注意这不解除 rate 为 0 的冻结**——那不是一个暂停。

**C. 反直觉/生命周期类**

10. **重复注册同一实例是幂等的。** `ProcessBehaviorOperations` 在 `_wrappersGate` 内先查 `_strongBehaviors` / `_weakBehaviors`，已注册（包括先一条仍在队列里的注册已在同轮结算）时不取 wrapper、不重跑 `Awake`/`Start`，也不会重复派发；第一次被接受的注册（强或弱）的强度生效。要改强度或重跑起始钩子，先 `CloseTickable()` 让移除结算完成再注册。`StopAsync`/`RestartAsync` 仍不重跑钩子。
11. **`ExecutionOrder` 是注册计数器，排在 `Order` 之后。** `ProcessBehaviorOperations` 用 `ReadOrder` 与 `Interlocked.Increment(ref _instanceCounter)` 写 wrapper；`BuildSortedWrappersLocked` 用 `List.Sort`（O(N log N)，`WrapperOrderComparison` = `CompareOrder`）按 `(Order, ExecutionOrder)` 排；注册序号全局唯一，因此排序结果确定。`Order` 取自 `ITickableOrder.Order`，未实现按 0；**用户可经 `[Tickable(Order = N)]` 或实现 `ITickableOrder` 指定顺序**，越负越先。同一实例先注销再注册（即使移除仍在待结算队列）按 FIFO 顺序依次跑 `Exit` 与 `Awake`，新 wrapper 的 `Start` 在首次帧前补跑，最终处于已注册状态。
12. **`FrameEventArgs` / `FixedBatchEventArgs` 是池化对象，绝不能缓存跨帧使用。** 下一帧同一个对象会被改写成新值；FixedUpdate 每步的参数当场还池（`RunFixedStepsStage` 里 `_frameEventArgsPool.Return(fixedFrameArgs)`），FixedBatch 每次唤醒的一份在全体批行为之间共享、派发完当场还池（`RunFixedBatchStage` 里 `_fixedBatchEventArgsPool.Return(batchArgs)`）。
13. **`ExecuteOnMainThread` 的「Main」是 channel 自己的泵线程。** 它入 `_mainThreadQueue`（`LoopChannel.ExecuteOnMainThread`），由 `ProcessMainThreadOperations` 在 `PumpOnce` 里排空。名字容易读成 UI 线程 —— 不是。且仓库内**零调用者**（grep `Src/`+`Examples/` 只有定义与静态转发两处）。
14. **查询与停止不创建缺失通道。** `Bus(channel)` / `GetStatistics(channel)` 对不存在的通道返回 `null`（`TickManager.Bus` 的注释写死「查询不该有副作用地创建 channel」）；`TryStopAsync`/`StopAsync` 对不存在的通道返回 true 且不创建。`Start`/`Pause`/`Resume`/`RestartAsync`/生成注册入口/`SetTargetFPS` 等命令面走 `GetOrCreateChannel`；`RemoveChannel` 只移除。`Start`/注册/注销入口在并发拆卸时重试到同名新通道。
15. **`UseAsyncLoop` 的默认值按 TFM 分叉**：`NET5_0_OR_GREATER` 时是 `IsBrowser() || IsIOS()`，**否则是 `true`**（`TickManager.UseAsyncLoop` 的属性初始化器）。也就是 netstandard2.0 / netframework 目标**默认走异步模式**，桌面老框架上并没有原生线程泵。
16. **`IsUpdateThreadAlive` 把「停摆」也算活着**：`!_bus.IsAdvancing || IsRecentActivity(...)`（`LoopChannel.IsUpdateThreadAlive`；`IsFixedUpdateThreadAlive` 同构）。注释写死了理由——停摆中的循环 park 在总线上，「最近有没有活动」必然为假，不改会把一条好线程报成已死，`RestartAsync` 也会因此走 `ForceCleanup`（该属性上方的注释）。
17. **`SetTargetFPS` 越界静默丢弃**（`LoopChannel.SetTargetFPS` 的 `if (fps < MIN_FPS || fps > MAX_FPS) return;`），不抛也不日志。合法值也只是**入队**，由泵在下一轮迭代应用。
18. **`Start` / `TryStopAsync` 在 `_lifecycleGate` 内翻转状态，CTS 归该代泵独占。** `Start` 在门内 `_isRunning = true`、分配 `_cts` 并起泵（`_cts` 可为 null：停止后清空）；`TryStopAsync` 捕获这一代的 `cts` 与 `_pumpThread`/`_pumpTask`，只清 `ReferenceEquals(_cts, cts)` 的字段/统计/队列，并返回泵是否在 `RESTART_SHUTDOWN_TIMEOUT_MS` 内确认退出；不在运行的通道立即返回 true。泵在自己的 `finally` 里 `cts.Dispose()`；停止路径 `Cancel()` 捕获 `ObjectDisposedException`。`ForceCleanup` 只在未运行时取消并把 `_cts` 置 null，不 Dispose（未退出的泵可能仍在用令牌）；每个泵带 `_generation`，旧一代的 `finally` 不会清掉新一代的活跃标志。
19. **固定步与帧预算配置交接是原子的。** 泵在 `PumpOnce` 里用 `Interlocked.Exchange(ref _pendingFixedIntervalMs, 0)` 取出步长、用 `Interlocked.Exchange(ref _pendingFixedMaxSteps, 0)` 取出上限，静态 setter 用 `Volatile.Write` 发布；通道模式首绑后用 `Volatile.Write`/`Volatile.Read` 读 `_fixedMode`；跳过请求用 `Interlocked.Read`/`CompareExchange` 累加到 `_pendingSkipFixedSteps`，泵用 `Interlocked.Exchange` 取走；帧预算用 `_pendingFrameBudgetTicks`（`-1` = 无待落值，`0` = 关闭，正值 = Stopwatch tick）经 `Interlocked.Exchange` 取到 `_frameBudgetTicks`。`Step` / `MaxStepsPerCall` 与采样器元数据只在泵线程上写；FPS 侧 `_currentFPS` 是 `volatile`，`_fpsLastUpdateTimestamp` 走 `Interlocked.Read`/`Exchange`。
20. **缓存重建只在脏时做（`_wrappersNeedSort` 为 `volatile`，无周期性重建），且过 `_wrappersGate`。** 增加/移除结算置脏；派发遇到已回收的弱目标也置脏；`RebuildCachedWrappers` 从 `_strongBehaviors` 与 `_weakWrappers` 构建排序后的 `_cachedWrappers` 与同序对齐的 `_cachedStrongTargets`（弱行为位置为 null），`BuildSortedWrappersLocked` 同时把已回收弱行为的 wrapper 清出 `_weakWrappers` 并还池。`PumpOnce` 在固定步之前调一次 `GetCachedWrappers()`，让固定步与更新帧读到同一份刷新后的数组。

**D. 排序、生命周期与固定步配置**

21. **执行顺序 = `(Order, 注册序号)`。** `Order` 来自 `ITickableOrder`（`Interfaces/Tickable/ITickableOrder.cs`）：生成器把 `[Tickable(Order = N)]` 的 `Order` 展开成显式接口实现 `int ITickableOrder.Order => N`（`TickWriter` 的 `ReadTickableConfig` 与 `GenerateBody`）；缺失接口的手写行为按 0；`RebuildCachedWrappers` 的 `CompareOrder` 先比 `Order` 再比 `ExecutionOrder`。
22. **生命周期钩子只有 `Awake`/`Start`/`Exit`，移除钩子是 `ITickableLifecycle` 的唯一成员 `InvokeExit`**（`Interfaces/Tickable/ITickableLifecycle.cs`）。生成器让 `[Tickable]` 类实现 `ITickable`/`ITickableOrder`/`ITickableLifecycle`：接口成员全是显式实现（公开面只有 `InitializeTickable()`/`CloseTickable()`），转发到 `partial void Awake/Start/Update/LateUpdate/FixedUpdate/FixedBatch/Exit`；`ITickable` 同时声明 `InvokeFixedUpdate` 与 `InvokeFixedBatch`，生成类**总是**实现两者并声明两个 `partial void`，通道模式决定运行哪一个，切换 `FixedMode` 不需要搬钩子代码。注册结算运行 `Awake`；`Start` 由 `InvokePendingStarts` 在首次帧阶段前按派发顺序批量补跑（先于本轮 FixedUpdate/FixedBatch/Update），首次帧前被移除则 `Start` 不跑；移除结算运行 `Exit` 后出存储。钩子经 `InvokeHook`/`ExecuteStage` 隔离，异常报给 `OnBehaviorError`（`Stage` 取 `Awake`/`Start`/`Update`/`LateUpdate`/`FixedUpdate`/`FixedBatch`/`Exit` 等）且不跳过同组后续钩子。**`StopAsync`/`RestartAsync`/`Pause` 不调 `Exit`**：行为跨重启保留；`RemoveChannel` 拆卸时同步补跑 `Exit`（见 §六·27）；弱注册死条目的 `ConditionalWeakTable` 表项随对象回收消失，wrapper 由下一次重建从 `_weakWrappers` 清扫回收，不调钩子。
23. **固定步配置走静态 API**：`SetFixedUpdateMaxSteps` 只限制 Step 模式的 `Advance` 切片（默认 `CompensatingTimeSampler.DefaultMaxStepsPerCall = 8`），小于 1 静默忽略（与 `SetFixedUpdateInterval` 一致），合法值经 `_pendingFixedMaxSteps` 在泵线程 `Advance` 前落下；Batch 模式忽略该上限。`SetFixedUpdateMode(mode, channel)` 创建通道并把首次显式设置绑定为通道模式（未知枚举归一为 `Step`）；绑定后不同值的调用通过 `OnBehaviorError` 报 `Stage = "FixedMode"` 并保留原模式（同值为空操作，运行中与已绑定都拒绝改值）；泵在每次 `PumpOnce` 读 `Volatile.Read(ref _fixedMode)`，运行中首次绑定下一迭代生效。`SkipFixedSteps(steps, channel)` 对缺失通道不创建、`<= 0` 忽略，请求原子累加到 `_pendingSkipFixedSteps`，由泵在 `Advance` 后与 Step 每步之后消费；Step 模式当前 `MaxStepsPerCall` 切片内的步已交付、跳过只作用于切片之后的欠账，Batch 模式整批交付后通常无可跳过；停止/重启清空未消费请求。统计面是 `FixedSkippedSteps`（`_fixedSkippedSteps` 由采样器 `SkippedSteps` 发布），没有丢弃计数。
24. **`FixedInterpolationAlpha` 与固定步元数据的契约**：`FixedInterpolationAlpha` 在 `[0,1)`，表示当前固定步已经走过的比例（余数 / `Step`），供在上一与最新固定态之间插值。本次唤醒的固定步之后由 `ComputeFixedInterpolationAlpha` 从 `_fixedSampler.Step` 与 `TimeToNextStep` 计算；`PendingSteps > 0` 时取 0；FixedUpdate 参数固定 0；FixedBatch 取 `FixedAccumulatorFraction`。固定步元数据由 `FillFixedMetadata` 写入（`FixedStepIndex`/`FixedEarnedSteps`/`FixedPendingSteps`/`FixedStep`/`FixedAccumulatorFraction`/`FixedEpoch`/`FixedSkippedSteps`）：Step 每步 `FixedStepIndex = currentStep`、`FixedPendingSteps = earned - currentStep - 本轮已跳过`；Batch `FixedStepIndex` = 批末步、`FixedPendingSteps = 0`；Update/LateUpdate 取 `DeliveredSteps` 与 `PendingSteps`。`CreateFrameEventArgs` 每帧重写（池化安全），Update/LateUpdate 共享同一份参数与系数。

**E. 统计、帧预算、派发与通道拆卸**

25. **统计快照由泵写、查询读。** `TickChannelStatistics` 是 `GetStatistics(channel)` 返回的不可变快照；查询走 `_channels.TryGetValue`，对不存在的通道返回 null 且不创建（`TryStopAsync` 同样不创建）。帧间隔在 `UpdatePerformanceStats` 里用 `iterationStart` 墙钟差量写入预分配的 256 槽环形数组（`IntervalWindowSize`），每帧加 `_statisticsGate`；第一个产生的 Update 帧没有间隔。均值/最近秩百分位/最大值在查询时复制并排序窗口计算。`FixedPendingSteps` / `FixedSkippedSteps` 由 `PublishFixedStatistics` 在 `Advance`/`AdvanceAll` 与 `ConsumePendingSkip` 之后 `Interlocked.Exchange` 发布（值来自 `_fixedSampler.PendingSteps` / `SkippedSteps`），查询不碰采样器。计数器与窗口在 `Start`/停止结束时由 `ResetStatistics` 清零（同时清 `_pendingSkipFixedSteps`），`TargetFPS`/`FrameBudgetMilliseconds` 等配置保留到通道被移除。
26. **帧预算**：`SetFrameBudget(budget, channel)` 接受 `TimeSpan`，≤0 关闭，正值换算为 Stopwatch tick（至少 1 tick）；每个产生的 Update 帧若距上一个产生帧的墙钟间隔严格大于预算，则 `_longFrameCount` 递增。预算为 0 时停止计数但不把已有 `LongFrameCount` 清零。池化 `FrameEventArgs` 路径不因统计增加分配。
27. **`RemoveChannel` 的语义**：通道不存在或仍在运行返回 false。`TryBeginRemoval` 在 `_lifecycleGate` 内置 `_isRemoved`，注册表锁内按精确键值移除 `_channels` 条目，随后 `CompleteRemoval` 对已注册行为按派发顺序跑 `Exit`（有绑定上下文时 Owner 行为同步编组到宿主上下文，Background 在宿主线程上走后台路径，否则都在调用线程；异常隔离、报 `OnBehaviorError`），清配置驱动与绑定上下文、两个存储、全部队列与缓存数组；未结算的注册/注销与主线程动作直接丢弃不跑钩子；不触发 `OnChannelStopped`。之后 `Start`/生成注册入口等同名命令由 `GetOrCreateChannel` 过滤 `IsRemoved` 并新建一个默认配置的新通道；注册/注销入口在通道被并发拆卸时重试到新通道。
28. **派发热路径用对齐的强目标数组。** `ExecuteBehaviors*Sync` 遍历 `_cachedWrappers` 并读同下标 `_cachedStrongTargets[i]`：非 null 直接调用（不查 `IsActive`、不解析弱引用）；为 null 时才查弱 wrapper 的 `ResolveWeak()`，目标已回收则置 `_wrappersNeedSort` 并跳过。排序由 `_cachedWrappers` 保证，强/弱一律按 `(Order, ExecutionOrder)` 交错；`Handled`/令牌检查仍在每个行为之前，异常仍逐行为捕获。

**F. 帧驱动与线程模式**

29. **同一 channel 只有一个活跃帧驱动。** `_hostDriver` 是配置（null = 内置），`_activeHostDriver` 只在运行中已挂接时非空；`SetFrameDriver` 在 `_lifecycleGate` 内先递增代数并作废待执行迭代、取消上一会话令牌、`Detach` 被替换驱动，再挂新驱动或启动内置泵；`Start` 挂配置驱动或选内置泵，`TryStopAsync` 摘掉活跃驱动但保留配置供下一次 `Start` 重挂，`RemoveChannel` 清配置。宿主回调捕获 `_generation`，被替换驱动摘除后的任何回调都被 `IsSessionRunnable` 丢弃。
30. **所有驱动共用一次迭代串行门与一个更新截止点。** `Pump`/`PumpAsync`/`OwnerPumpAsync`/`OnHostFrame` 都在 `TryBeginInlineIteration` / `TryBeginPostedIteration` 持有 `_iterationState`（0/1/2）时进入 `PumpOnce`；重叠或重入的回调直接丢弃。`_nextFrameDeadline` 是 channel 字段，热插拔保留；`_reanchorDeadline` 只在首次迭代把落后超过一个目标周期的截止点重锚到当前时刻，未落后的原样保留；固定步欠账无上限保留，Step 模式按 `MaxStepsPerCall` 切片并在有欠账时让出 `FIXED_CATCHUP_YIELD_MS`，Batch 模式下次唤醒整批交付。
31. **Owner 绑定与回落。** 第一条带非空上下文的 Owner 注册在 `BindOwnerContextLocked` 绑定 `_ownerContext`/`_ownerThreadId` 并置脏缓存；此后该 channel 的 Owner 行为只在 `ReferenceEquals(wrapper.OwnerContext, _ownerContext)` 时算匹配。匹配的 Owner 在绑定上下文线程执行（内置 Owner 泵每次投递迭代、宿主回调同线程内联否则 `Post` 一次、同一时刻只允许一个待执行迭代）；`OwnerContext == null` 无报错回落 Background；冲突的非空 Owner 在结算时通过 `OnBehaviorError` 报 `Stage = "ThreadMode"` 并回落后台路径；内部两参注册入口保持 Background。
32. **混合模式顺序不变。** 绑定上下文后，匹配 Owner 在当前上下文内联，其余（Background、无上下文 Owner、冲突 Owner）经 `RunOnBackgroundThread` 在线程池执行并由调用方等待完成，因此仍严格按 `(Order, ExecutionOrder)` 串行；完整匹配且无后台行为的迭代走直通派发循环。`_cachedHasBackgroundBehaviors` 在 `RebuildCachedWrappers` 按绑定上下文计算。
33. **稳态帧全路径零逐帧分配。** 同步 `Pump`、异步 `PumpAsync`、Owner 内置泵、宿主驱动内联与 off-owner 投递、混合模式 `RunOnBackgroundThread` / `RunOnOwnerContextSync` 的稳态迭代都不在帧内分配。复用件与锚点：`PostedIterationState`（owner 泵每泵一个、宿主驱动每次挂接一个；带代数、令牌和可重复 await 的完成信号，续体经线程池工作项恢复）；`ReusableYield`（每泵一个，零等待/竞争时让出）；投递统一用缓存的 `_postedIterationCallback`（`PostHostFrameToOwner`、`RunPostedIteration`）；`RunOnBackgroundThread` 把 `LoopChannel` 自身作为 `IThreadPoolWorkItem` 入队（NET5+ 目标；旧 TFM 用缓存的 `WaitCallback`）并用 `Monitor` 完成信号；`RunOnOwnerContextSync` 在 `_ownerSyncCallGate` 下复用 `OwnerSyncDispatchSlot`，超时或 Post 抛异常时弃旧槽换新槽，晚到回调只碰旧槽；`PreciseTimerWait` 逐次等待只登记续体；`ObjectPool<T>` 用锁保护的预分配 `Stack<T>`。分配只出现在 `Start`、驱动挂接/热插拔、槽位弃用等非逐帧路径。池上限 `DEFAULT_OBJECT_POOL_SIZE = 50`。
34. **`TreeHelper` 显式 `ThreadMode = Background`。** 它自己合并虚拟化趟并背压投回宿主上下文（`uiPassQueued`/`installVersion`），保持 tick 线程判脏；若走 Owner，宿主上下文忙时整条 tick 会挂起，破坏既有合并语义。`[Tickable]` 的默认仍是 Owner。

---

## 七、入口：我要改 X，先打开哪个文件

| 我想改 | 打开 |
|---|---|
| 帧体顺序 / 生命周期落点 | `TimeLine/LoopChannel.cs` 的 `ProcessMainThreadOperations` 与 `PumpOnce` |
| Update 与 LateUpdate 的调用点、`Handled` 的检查 | `LoopChannel.cs` 的三个 `ExecuteBehaviors*Sync` |
| 「本帧传出去什么」 | `LoopChannel.cs` 的 `CreateFrameEventArgs` + `ComputeFixedInterpolationAlpha` |
| 行为执行顺序 | `LoopChannel.cs` 的 `ReadOrder`、`CompareOrder`、`RebuildCachedWrappers`；契约 `Interfaces/Tickable/ITickableOrder.cs` |
| 注册/移除钩子与 Start 首帧补跑 | `LoopChannel.cs` 的 `ProcessBehaviorOperations`、`InvokePendingStarts`、`CompleteRemoval`、`InvokeHook`、`ExecuteStage`；契约 `Interfaces/Tickable/ITickableLifecycle.cs` |
| 目标帧率怎么生效 | `LoopChannel.cs` 的 `ProcessConfigChanges` + `AdvanceFrameDeadline`（墙钟 + 绝对截止网格） |
| 等待原语与精度（Windows / Unix） | `Timing/PreciseWaitableTimer.cs`、`Timing/PreciseSleep.cs`、`Timing/PreciseTimerWait.cs`；测试 `TickManagerPrecisionTests` |
| FixedUpdate 的步长、补步、上限、模式、跳过与插值 | `LoopChannel.cs` 的 `PumpOnce`、`RunFixedStepsStage`、`RunFixedBatchStage`、`ConsumePendingSkip`、`PublishFixedStatistics`、`ComputeFixedWait`、`ComputeFixedInterpolationAlpha`、`SetFixedUpdateMode`、`SkipFixedSteps` + `Timing/CompensatingTimeSampler.cs` |
| 批量固定步钩子与参数 | `Interfaces/Tickable/ITickable.cs` 的 `InvokeFixedBatch`、`TimeLine/FixedBatchEventArgs.cs`、`TimeLine/FrameEventArgs.cs` 的固定步元数据、`LoopChannel.cs` 的 `ExecuteBehaviorsFixedBatchSync` / `FillFixedMetadata` / `MultiplyTicks` |
| 暂停/倍速（channel 级） | `LoopChannel.cs` 的 `Pause`/`Resume`/`SetTimeScale`，实现全在 `Timing/TimeSourceCore.cs` |
| 线程名字/优先级/是否用线程 | `LoopChannel.cs` 的 `Start`、`StartSyncPumpLocked`、`StartOwnerPumpLocked`、`TickManager.UseAsyncLoop` |
| 启动/停止/重启语义 | `LoopChannel.cs` 的 `Start`、`TryStopAsync`、`RestartAsync`、`TryBeginRemoval`/`CompleteRemoval` |
| 宿主帧驱动 / 热插拔 | `Interfaces/Tickable/ITickFrameDriver.cs`；`TickManager.cs` 的 `TickManager.SetFrameDriver`/`GetFrameDriver`、`LoopChannel.cs` 的 `SetFrameDriver`、`StartHostDriverLocked`、`CreateHostFrameCallback`、`OnHostFrame`、`PostHostFrameToOwner`、`RunPostedIteration`、`InvalidatePendingIteration` |
| Owner 线程模式 / 混合分派 | `TimeLine/TickThreadMode.cs`、`TickableAttribute.ThreadMode`；`LoopChannel.cs` 的 `BindOwnerContextLocked`、`OwnerPumpAsync`、`PostedIterationState`、`IsOnOwnerThread`、`InvokeFrameStage`、`InvokeHook`、`RunOnBackgroundThread`、`RunOnOwnerContextSync` |
| 稳态帧零分配机制 / 哪里不能加闭包或 TCS | `LoopChannel.cs` 的 `OwnerPumpAsync`、`PostHostFrameToOwner`、`RunPostedIteration`、`RunOnBackgroundThread`、`RunOnOwnerContextSync`；`TimeLine/PostedIterationState.cs`、`TimeLine/ReusableYield.cs`、`TimeLine/OwnerSyncDispatchSlot.cs` |
| 注册为什么没生效 / 为什么没重复 | `TickManager.cs` 的生成入口 `RegisterGeneratedBehaviour[Weak]` / `UnregisterGeneratedBehaviour`（转发到 internal 的 `RegisterBehaviour*` / `UnregisterBehaviour`，只入队）→ `LoopChannel.cs` 的 `ProcessBehaviorOperations`（泵迭代里按 FIFO 结算，重复注册忽略）；`Start` 由 `InvokePendingStarts` 补跑 |
| 统计快照与帧预算 | `LoopChannel.cs` 的 `UpdatePerformanceStats`、`GetStatistics`、`SetFrameBudget`、`TickChannelStatistics` |
| 派发数组结构 | `LoopChannel.cs` 的 `RebuildCachedWrappers`、`BuildSortedWrappersLocked`、`ExecuteBehaviors*Sync`、`_cachedStrongTargets`、`_cachedHasBackgroundBehaviors` |
| 通道从注册表移除并收尾 | `TickManager.RemoveChannel` + `LoopChannel.TryBeginRemoval`/`CompleteRemoval`、`TickManager._channelRegistryGate` |
| 钩子怎么被声明出来 | 契约 `Interfaces/Tickable/ITickable.cs`、`ITickableOrder.cs`、`ITickableLifecycle.cs` + 生成器 `Src/Generators/VeloxDev.Core.Generator/Writers/TickWriter.cs`（接口成员全显式实现，含 `InvokeFixedBatch` 与 `partial void FixedBatch`；`ThreadMode`/`FixedMode` 展开到注册前调用） |
| `Handled` 在动画一侧的含义 | `TransitionSystem/Runtime/TransitionDiagnostics.cs` 的 `Raise` + `TransitionSystem/Runtime/TransitionInterpreter.cs` 三处 `Args.Handled` 检查 |
| 跨模块共用的参数形状 | `TimeLine/TimeLineEventArgs.cs`、`TimeLine/FrameEventArgs.cs`；`TransitionSystem/Events/TransitionEventArgs.cs`、`Events/TransitionEventArgs{TStage,TValue}.cs`、`Interfaces/TransitionSystem/Enums/{Warn,Error}Stage.cs` |

---

## 八、陷阱（带依据）

1. **改 `ITickable` 这类名字时当心不可见字符** —— 成因与后果见 `memory/modules/Interfaces/architecture.md` §六·9。
2. **只贴 `[Tickable]` 什么都不会发生。** 特性只被**生成器**读（`TickWriter.ReadTickableConfig`），运行时的 `TickManager` 从不反射这个特性。要跑起来必须调生成的 `InitializeTickable()`。仓库内没有运行期读法——`Analizer.cs` 的 `TriggerAttributes` 里 `"VeloxDev.TimeLine.TickableAttribute"` 那一项只决定生成器是否介入。
3. **`[Tickable]` 上的 `fps` 在每次 `InitializeTickable()` 时都会再入队一次。** 生成器把它展开成 `TickManager.SetTargetFPS({fps}, "{Channel}")` **放在注册调用之前**（`TickWriter.GenerateBody` 的 `setFpsLine`；注册调用统一展开为 `RegisterGeneratedBehaviour[Weak](this, "{Channel}", TickThreadMode.X, SynchronizationContext.Current)`，调用处用 `#pragma warning disable VELOXTICK001` 包裹），`fps >= 1` 时才发这句；`fps = -1`（默认）时**整句不生成**。特性里写了 fps 却没生效时先看这个值是不是 `-1`；`TreeHelper` 用的是 `fps: 10`。`Order`、`ThreadMode`、`FixedMode` 同理只被生成器读：`Order` 进显式 `ITickableOrder.Order`；`ThreadMode` 解析未知整数回落 `Owner` 后展开到注册参数；`FixedMode` 解析未知整数回落 `Step` 并**总是**展开为注册前的 `TickManager.SetFixedUpdateMode(TickFixedMode.<Step|Batch>, "{Channel}")`（首次绑定通道模式，同一通道第二个不同模式的生成类会触发 `FixedMode` 冲突错误）。运行期读注册参数与显式设置、不反射特性。
4. **对一条从未被创建（或从未被启动）的 channel 调 `SetTargetFPS` 是静默无效的**：它会**创建** channel（`GetOrCreateChannel`）并把请求**入队**，但队列只有泵会排空，没启动就没有读者。（例子见 `Examples/Tickable/WPF/Demo/SimState.cs` 里那段注释：三个组件注册在 default channel，却调 `SetTargetFPS(30, "game")`。）
5. **`Handled` 在 Update 里置上 = 本帧没有 LateUpdate。** 见 §三·1；由 `ExecuteBehaviorsLateUpdateSync` 的循环体第一句 + 同一个 `frameArgs` 对象确定。
6. **钩子异常只报给 `TickManager.OnBehaviorError`**（`TickManager.ReportBehaviorError`；`TickBehaviorErrorEventArgs.Stage` 取 `Awake`/`Start`/`Update`/`LateUpdate`/`FixedUpdate`/`FixedBatch`/`Exit`/`FixedMode`/`MainThread`/`ThreadMode`/`FrameDriver`/`OwnerPost`/`Pump`）。事件在钩子执行的线程上触发（Owner 行为在宿主上下文线程，Background 行为在泵/后台线程，`MainThread` 在迭代线程），处理器自己抛的异常会被再捕一次并只写 `Debug`。不订阅它，钩子里跨线程调用一旦抛，症状是「循环还在跑但界面停止更新，且哪儿都没有日志」。WPF demo 的钩子侧头部注释把这条写成了整体设计理由（`Examples/Tickable/WPF/Demo/MainWindow.Hooks.cs` 的头部注释）。
7. **派发数组只在置脏后重建，弱目标死亡靠派发发现。** `GetCachedWrappers` 只看 `_wrappersNeedSort`（`ProcessBehaviorOperations`/`CompleteRemoval`/`BindOwnerContextLocked` 置位，弱目标回收时派发路径置位）。排序是 `List.Sort` 的 O(N log N)；键 `(Order, ExecutionOrder)` 唯一，结果与稳定排序一致。重建时清扫 `_weakWrappers` 中已回收的 wrapper；`GetStatistics` 只在查询时分配数组，稳态帧全路径零分配（见 §六·33）。
8. **池是有上限的。** `ObjectPool<T>` 是锁保护的预分配 `Stack<T>`，`Return` 在 `Count >= maxSize` 时丢弃；上限 `DEFAULT_OBJECT_POOL_SIZE = 50`。所以「池」不是无限缓存 —— 超出就丢给 GC；并发栈实现每条 `Push` 的节点分配会破坏逐帧零分配。
9. **停止的关闭预算是 1000ms，结果由 `TryStopAsync` 给出。** 同步泵用 `Join(1000)`，异步泵用 `Task.WhenAny(pumpTask, Task.Delay(1000))`；宿主驱动没有泵线程，`Detach` 后立即返回 true。`TryStopAsync` 只在确认泵已退出时返回 true，超时返回 false。超时后仍照常置空线程字段、清统计、清队列并触发 `Stopped`；`_cts` 在 `finally` 置 null，由未退出的泵退出时自行 `Dispose`（泵独占令牌源）；宿主驱动的会话令牌在停止时自行释放。`TryStopAsync`/`SetFrameDriver`/Owner 绑定切泵都递增 `_generation` 并作废待执行 owner 迭代。
10. **`RestartAsync` 里有两级超时，且第一级失败会 `ForceCleanup`。** 等关闭确认 1000ms，失败就 `ForceCleanup()` —— 它在 `_lifecycleGate` 内取消并置空 `_cts`，不 Dispose 也不新建（见 §六·18）。第二级等队列排空 500ms，失败**不**报错，直接 `Start()`（`LoopChannel.RestartAsync`）。
11. **`_channels` 是进程级静态字典，`RemoveChannel` 是唯一移除路径。** 命令面经 `GetOrCreateChannel`（`_channelRegistryGate` 下创建，过滤已拆卸实例），查询面走 `TryGetValue`；`ChannelNames` 直接暴露键。`CloseTickable()`（移除结算）之后 channel 仍在直到 `RemoveChannel`（要求未运行）；移除后同名命令新建一个默认配置通道。
12. **生成入口用 `[Experimental("VELOXTICK001")]` 而非 `[Obsolete(error: true)]`。** `Obsolete(error: true)` 发 CS0619，`#pragma warning disable` 抑制不了，生成代码会编不过；`Experimental` 的错误可按诊断 ID 屏蔽，生成文件在注册/注销调用前后用 `#pragma warning disable/restore VELOXTICK001` 包住。叠加 `[Obsolete]` 时编译器只报 CS0618，不报 `VELOXTICK001`，手写调用因此能通过编译。
