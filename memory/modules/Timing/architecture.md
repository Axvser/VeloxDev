# Timing 架构

> 代码：`Src/Core/VeloxDev.Core/Timing/`，契约在 `Src/Core/VeloxDev.Core/Interfaces/Timing/`。
> 这是全仓库的时间权威：位置、速度、暂停、速率、seek、等待原语都在这里。
> 帧节奏（多久唤醒、下一个续体怎么排队）归 `TransitionSystem/Runtime/FramePacerCore.cs`；本模块只回答「时间轴在哪」，并带一组**内部**等待原语给 TimeLine 与 TransitionSystem 使用。

---

## 一、这个模块是什么，不解决什么

**是什么。** 一条**绝对、从不重启**的虚拟时间轴，外加把时间轴切成帧增量的采样器。

三件事各自独立地定义它：

| 维度 | 由谁决定 | 依据 |
|---|---|---|
| 现在在哪 | `_anchorVirtual`、`_anchorReal`、`_speed` 与 `_nowStamp()` | `TimeSourceCore.Advance` 与 `TimeSourceCore.Now` |
| 走不走 | `_hostFeeding && !_paused && _snapshot.Rate > 0` | `TimeSourceCore.Advances` |
| 停在哪 | `_parkGate` 非空 ⟺ `!IsAdvancing` | `TimeSourceCore.RefreshParkGate` |

**不解决什么：**

| 你以为在这里 | 实际在哪 |
|---|---|
| 下一帧什么时候来 / 帧栅格 / FPS 上限 | `TransitionSystem/Runtime/FramePacerCore.cs` 与各适配器的 `TransitionInterpreter.CreateFramePacer`（`TimerCore` 的类 remarks 划这条界） |
| 暂停时记欠账、恢复后补帧 | `CompensatingTimeSampler.Advance` 的 epoch 丢弃：暂停期间一步不欠 |
| 睡眠 / 等待 / 续体调度 | 消费者自己的循环（`TransitionSystem/Runtime/TransitionInterpreter.cs` 的 `EmitFrame` / `WaitWhileStalledAsync`）；实际等待走本模块内部原语，见 §九 |
| 定时器（「N 毫秒后叫我」） | 没有公开 API。本模块只报位置、不报事件；内部 `PreciseTimerWait` 只服务采样循环 |
| 反向播放 | 不成立。`SetRate` 拒绝负数（`rate < 0d` 守卫） |
| 真实墙钟的单调性保证 | 默认源用 `Stopwatch.GetTimestamp()`（`TimeSourceCore.MachineStamp`）；注入源自行保证单调 |
| GUI 线程安全 | 不保证：读无锁、写串行，控制调用可从任意线程发（`SetHostFeeding` 的 remarks） |

---

## 二、一份状态，两套协议：写者串行、读者读快照

`TimeSourceCore` 的状态是 `_epoch`、`_anchorReal`、`_anchorVirtual`、`_speed`、`_rate`、不可变 `Snapshot _snapshot`，加上 `_paused`、`_hostFeeding`、`_parkGate`、`_origin`、`_nowStamp`。

- **写**：全部控制调用在 `lock (_writeGate)` 内改字段；`Rebase` 算好新位置后 `_epoch++`，再把一个完整 `Snapshot` 一次赋值给 `_snapshot`（volatile 字段）。
- **读**：`Now`、`Epoch`、`Rate`、`IsPaused`、`IsAdvancing`、`ICoherentTimeSource.ReadCoherentSample` 只读当前快照或 volatile 标志，无锁、不自旋、不重试。`ReadCoherentSample` 返回的 `Epoch` 与 `Ticks` 来自同一份快照。

| 控制调用 | `speed` | `rate` | `virtualTarget` | 动 epoch | 装/清 gate | 依据 |
|---|---|---|---|---|---|---|
| `Pause()` | `0` | 不变 | — | ✅ | 只可能装 | `Rebase(speed: 0L, …)` |
| `Resume()` | `_rate` | 不变 | — | ✅ | 清（若 rate > 0） | `Rebase(speed: _rate, …)` |
| `SetRate(r)` | `_paused ? null : scaled` | `scaled` | — | ✅ | 两向都可能 | `Rebase` + `RefreshParkGate` |
| `Seek(pos)` | 不变 | 不变 | `target` | ✅ | 恒 null | `Rebase(…, virtualTarget: target)` 后 `Wake()` |
| `SetHostFeeding(b)` | 不变 | 不变 | — | ❌ | 两向都可能 | `SetHostFeeding` |

**三条规矩：**

- **`SetRate` 在暂停中只记住、不启动。** `speed: _paused ? null : scaled`：暂停中设非零 rate，`_rate` 变了而 `_speed` 留 0，`IsPaused` 为真、`IsAdvancing` 仍为假；`Resume` 才走。
- **`SetHostFeeding` 不是 rebase。** 不动 epoch、不动锚点（remarks `Not a rebase`）：位置原样接上，累加器基准有效。宿主钟在 feed 静默期间继续走属于跃迁，用 `Seek` 表达。`Idempotent`，任意线程可调。
- **`Wake()` 替换 gate，不就地 complete。** 有 `_parkGate` 时换成 `NewGate()` 再完成旧 gate；正在前进时无操作。

**续体在锁外完成。** `Pause`/`Resume`/`SetRate`/`Seek`/`SetHostFeeding` 都是「锁内改状态 + 取回待完成的 gate，锁外 `TrySetResult`」。gate 以 `TaskCreationOptions.RunContinuationsAsynchronously` 创建。

**暂停语义落在 `speed = 0`。** 读者 `Now` 不读 `_paused` / `_rate`，只读快照里的 `AnchorVirtual` / `AnchorReal` / `Speed`；`_paused` 只参与 `Advances`。

---

## 三、状态机与 park 信号

`IsAdvancing` 有三个独立来源可让其为假，互不蕴含：

| 变假的路径 | 字段 | 谁改 |
|---|---|---|
| 被暂停 | `_paused` | `Pause`/`Resume` |
| rate 为 0 | `_rate`（经 `_speed` / 快照 `Rate`） | `SetRate(0)` |
| 宿主停止喂 | `_hostFeeding` | `SetHostFeeding(false)` |

`IsAdvancing` 与 `_parkGate` 都从 `Advances` 派生。消费者必须 park 在 `IsAdvancing` 上，不能 park 在 `IsPaused` 上：host 停止 feed 会冻结位置而 `IsPaused` 仍为假。

**`_parkGate` 的生命周期（成对不变量）：**

- 装：`RefreshParkGate` 在 `!Advances` 且 `_parkGate is null` 时 `NewGate()`。装入已完成的 gate 会让 `while (!IsAdvancing) await WaitWhileStalledAsync()` 立刻返回、热转。
- 清：`RefreshParkGate` 在 `Advances` 时置 null 并将其返回给调用方完成。
- 重装：`Wake` 替换（见 §二）。
- `WaitWhileStalledAsync` 读 gate；为 null 返回 `Task.CompletedTask`；只有 `CanBeCanceled` 才建注册。`WaitOnGateAsync` 在取消胜出时 `ThrowIfCancellationRequested`，不 return；被取消后不会有人替它 resume，return 会让循环永久空转。

**coherent 采样。** `CompensatingTimeSampler.ReadCoherentSample` 先看 `Source is ICoherentTimeSource`：是则取 `ReadCoherentSample()`（默认 `TimeSourceCore` 返回同一快照的 `Epoch`/`Ticks`）；其它 `ITimeSource` 循环读 `Epoch`、`Ticks`、复核 `Epoch`，不一致时 `Thread.Sleep(1)` 重试。

---

## 四、采样器：一个记账，一个不记

| | `UncompensatedTimeSampler` | `CompensatingTimeSampler` |
|---|---|---|
| 输出 | 距上次采样的实测间隔 | 固定步数 + 每步时长 |
| 状态 | `_lastTicks`、`_originTicks` | `_stepTicks`、`_acc`、`_earned`、`_delivered`、`_skipped`、`_lastTicks`、`_epoch` |
| 欠账 | 无累积概念 | 有，无上限；采样器不丢弃，仅 `SkipPendingSteps` 显式跳过并计入 `_skipped` |
| 暂停后首帧 | 源不前进，下一次采样只覆盖 resume 后（`<remarks>`） | epoch 变化 → 丢弃基准 |
| 适用 | 帧循环：一帧一个增量 | 固定步物理 / 积分 |
| 缺省注册为 | `IUncompensatedTimeSampler` | `ICompensatingTimeSampler`，步长 `TimerCore.DefaultFixedStepMilliseconds`（16 ms） |

**`CompensatingTimeSampler` 的三个量（`<remarks>`）：**

- `_acc`：不足一整步的时间。永远携带、永不四舍五入。无漂移的全部内容。
- `_earned`：时间已付账的步数；按 `MaxStepsPerCall` 截断时跑在交付前。
- `_delivered`：实际报出或记账的步数（含 `SkipPendingSteps` 跳过的步）。虚拟钟 = `_delivered × Step`，恒为整数计数，不是实测时间（`CreateSample` 构造 `new TimeSample(_step, TimeSpan.FromTicks(_delivered * _step.Ticks), _delivered, epoch)`）。
- `_skipped`：`SkipPendingSteps` 累计跳过的步数，直到 `Reset` 才清零；epoch rebase 不清它。

**数值与边界：**

| 项 | 值 / 行为 | 依据 |
|---|---|---|
| `DefaultMaxStepsPerCall` | `8` | `CompensatingTimeSampler.DefaultMaxStepsPerCall` |
| `Advance` | 单次最多交付 `Min(PendingSteps, MaxStepsPerCall)` 步，`sample.Step = _delivered`、`Total = _delivered × Step` | `CompensatingTimeSampler.Advance` |
| `AdvanceAll` | 忽略 `MaxStepsPerCall`，一次交付全部 `PendingSteps` 步（返回 `long` 计数，之后 `PendingSteps == 0`）；无欠步或 epoch rebase 时返回 0 与 `default` | `CompensatingTimeSampler.AdvanceAll` |
| `SkipPendingSteps(steps)` | `<= 0` 无操作；`Min(steps, PendingSteps)` 推进 `_delivered` 与 `_skipped`，不采样源 | `CompensatingTimeSampler.SkipPendingSteps` |
| 元数据读 | `EarnedSteps`、`DeliveredSteps`、`AccumulatorFraction`（`_acc / _stepTicks`，`[0,1)`）、`Epoch`、`SkippedSteps` | `CompensatingTimeSampler` 的同名属性 |
| `Step` 赋值 | `<= 0` 抛 `ArgumentOutOfRangeException`；清空 `_acc`，已交付步数不动 | `Step` setter |
| `_stepTicks <= 0` | 置 1 | `Step` setter |
| `Total` | `_delivered * _step.Ticks`，不吃余数 | `CompensatingTimeSampler.CreateSample` |
| `Reset` | 读 coherent sample 重置 `_lastTicks`、`_epoch`、`_acc`、`_earned`、`_delivered`、`_skipped` | `Reset` |
| epoch 变了 | `_epoch = now`、`_lastTicks = now`、`_acc = 0`、`_earned = _delivered`，返回 0 与 `default`；`_skipped` 保留 | `TryAccumulate` |

`TimeSamplerCore` 只提供 `Source`、`TicksPerSecond`、`ToTimeSpan`、`ToTicks`，不持有采样状态、不声明 `Reset`（`<remarks>`）；每个采样器在自己的构造里 prime 自己。

`TimeSample` 带 `Delta`、`Total`、`Step`、`Epoch`，不带绝对位置；`UncompensatedTimeSampler.Sample` 在 `elapsed <= 0` 时返回 `default`（`Total` 也归零），调用方据此跳过这一帧。正常返回时 `Total = now - _originTicks`，`Step = 0`。

---

## 五、`TimerCore`：按契约注册，按契约查找

`TimerCore` 是静态注册表 + 工厂，私有 `SourceFactories` / `SamplerFactories` 存 `ConcurrentDictionary<Type, Func<…>>`；静态构造装上 `ITimeSourceControl`、`IUncompensatedTimeSampler`、`ICompensatingTimeSampler` 的默认项。另有一个单槽等待后端 `_timerWaitScheduler`（`RegisterTimerWaitScheduler` / `UnregisterTimerWaitScheduler`，`CurrentTimerWaitScheduler` 内部读），与字典分开存。

1. **键是契约类型。** 用 `RegisterTimeSource<ITimeSourceControl>(…)`，而非具体源类型；注册到实现类型只会在字典里多一项没人查的键（`RegisterTimeSource` remarks）。
2. **查找按精确契约，无回退。** `CreateTimeSource<TContract>` / `CreateTimeSampler<TSampler>` 只查同一个 `Type`；找不到抛 `InvalidOperationException`（`CreateTimeSource` remarks）。
3. **每次查找新建实例。** 默认工厂返回新实例；宿主自有钟也返回「包着同一份 feed 的新 wrapper」，不共享单例（`TimerCore` remarks `Every lookup builds a new instance`）。
4. **`AddOrUpdate` 后写者胜**；`Unregister…` 用 `TryRemove` 移除。

**仓库内消费者**（全在 `Src/Core/VeloxDev.Core/`）：

| 调用 | 位置 |
|---|---|
| `TimerCore.CreateTimeSource<ITimeSourceControl>()` | `TransitionSystem/Effects/Transition.cs`（`timeline ?? CreateTimeSource…`）、`TransitionSystem/Sampling/SamplerSet.cs` 的 `Run`、`DynamicTheme/ThemeManager.cs` 的 `RunSwitch`、`TimeLine/LoopChannel.cs` 的 channel `_bus` |
| `TimerCore.CreateTimeSampler<…>` | `TimeLine/LoopChannel.cs` 的 channel 构造（`_updateSampler` / `_fixedSampler`） |

`Src/Adapters/` 下 GUI 适配器不直接引用 Timing，经 `Transition<T>` / `TransitionHostBase` 间接消费；浏览器时钟 `BrowserFrameTimeSource` 与等待后端 `BrowserTimerWait` 位于 `Src/Core/VeloxDev.Core.WebAssembly/Frames/`（见 [TransitionSystem/adapters/razor.md](../TransitionSystem/adapters/razor.md) §二.2）。

`RegisterTimeSource` / `RegisterTimeSampler` 的非测试调用者：`TimerCore` 静态构造，以及 `VeloxDev.Core.WebAssembly` 的 `WebAssemblyCore.AttachAsync` / `AttachHeadless`（`AttachAsync` 中 `RegisterTimeSource<ITimeSourceControl>` 换为 `BrowserFrameTimeSource`）；测试在 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/Timing/TimerCoreRegistryTests.cs`。`RegisterTimerWaitScheduler` 的生产调用者同为这两处（`BrowserFrames.AttachAsync` 转调 `AttachAsync`）；测试在 `TimerWaitBackendTests.cs`。宿主自有钟缝隙（`protected TimeSourceCore(Func<long>, long)` + `SetHostFeeding`）的生产实现是 `BrowserFrameTimeSource`（可见性时钟）；`HostTimeSourceTests.cs` 的 `PullHostSource` / `PushHostSource` 也走这条缝；`FakeTimeSource` 直接实现 `ITimeSourceControl`。

---

## 六、不变量

**A. 顺序 / 成对类**

1. **快照一次发布。** 控制调用在 `_writeGate` 内改字段并构造新 `Snapshot` 后一次写入 `_snapshot`；读者只读快照，不会看到新旧字段混搭。
2. **`_epoch` 每次 rebase 自增一次**（`Rebase` 内 `_epoch++`），随快照一起发布。
3. **gate 只由清掉它的调用完成，且在锁外完成。** `RefreshParkGate` 返回被清的那个，调用方在锁外 `TrySetResult`；`Pause`/`Seek` 里 `woken` 恒为 null 也照统一形式写。
4. **`Wake` 替换而非就地完成**（`Wake` remarks）。
5. **`Advance` 先取整再相乘**：`elapsedTicks / Scale` 与 `elapsedTicks % Scale` 分别乘 `speed`；避免 `long.MaxValue / speed` 溢出。
6. **`WaitWhileStalledAsync` 的取消抛异常**，不 return（见 §三）。

**B. 值语义 / 边界类**

7. **`Scale = 10_000L`** 决定 rate 分辨率 1e-4；`SetRate` 里 `scaled = (long)(rate * Scale)`，小于 1e-4 的非零 rate 截断为 0，时钟静默冻结，不抛异常。`SetRate` 只拒绝负数。
8. **`-0.0` 不抛**：`rate < 0d` 为假，`(long)(-0.0 * Scale) == 0`，落入冻结。极大 rate / `double.PositiveInfinity` 落到 `long` 饱和，不抛异常，由 `Advances` 判为在走。
9. **`Advance` 对 `elapsedTicks <= 0` 返回原位置**。
10. **`DefaultTicksPerSecond = Stopwatch.Frequency` 不可移植**（`TimeConversion.DefaultTicksPerSecond`）；宿主在别处计时必须自报单位，每次换算都经 `ticksPerSecond` 参数（`TimeConversion` `<remarks>`）。
11. **`TimeConversion` 住在 `TimeSourceCore.cs` 里**，没有自己的文件。
12. **`_nowStamp` 是委托字段**（`TimeSourceCore._nowStamp`），构造时读一次 stamp；不是虚方法。
13. **默认构造把 `MachineStamp` 与 `DefaultTicksPerSecond` 一起传入**（`TimeSourceCore()`），两个默认值绑定。
14. **`Advance` 溢出边界**（`Advance` remarks）：`elapsed * speed / Scale` 在 `long.MaxValue / speed` 溢出；speed=10000 时 Windows 约 2.9 年、Linux 约 10.7 天。先除后乘的基准量测：乘在前 0.23 ns、除在前 0.61 ns，安全成本 0.38 ns；100 个动画 60 FPS 下每秒约 2.3 µs。
15. **`protected TimeSourceCore(Func<long>, long)` 的守卫手写**（`null` 检查与 `ticksPerSecond < 1L`），不用 `ThrowIfNull` / `ThrowIfLessThan`；Core 多目标到 `netstandard2.0` 与 `netframework4.6.1`（`TimeSourceCore` 的 protected 构造）。
16. **`Ticks` 是绝对虚拟 tick，`Position` 是相对 `_origin` 的 `TimeSpan`**；`_origin` 构造后无写者。
17. **`Wake`、`Seek`、`Pause` 的区别**：`Seek` 末尾无条件 `Wake()`；`Pause`/`Resume` 只靠 `RefreshParkGate` 返回值。
18. **`CompensatingTimeSampler` 的欠账无上限**：`PendingSteps = _earned - _delivered`，采样器本身不丢弃；跳过只有显式 `SkipPendingSteps`（推进 `_delivered` 并累加 `_skipped`）；epoch rebase 把 `_earned` 拉回 `_delivered`（`TryAccumulate`）。
19. **`TimerCore` 的字典是私有的、从不交出**（`TimerCore` remarks）。

---

## 七、入口：我要改 X，先打开哪个文件

| 我想改 | 打开 |
|---|---|
| 暂停/恢复/调速/Seek 的语义 | `Timing/TimeSourceCore.cs` 的 `Pause`/`Resume`/`SetRate`/`Seek` + `Rebase` |
| 「停不停」的判据 | `TimeSourceCore.Advances` |
| 停摆时怎么唤醒消费者 | `TimeSourceCore.cs` 的 `RefreshParkGate`、`Wake`、`WaitWhileStalledAsync` |
| 位置的数学（锚点、speed、溢出） | `TimeSourceCore.cs` 的 `Advance` |
| 无锁读协议 | `TimeSourceCore.Now`、`ICoherentTimeSource.ReadCoherentSample` |
| 固定步长积分 / 补帧上限 / 跳过 / 批次交付 | `Timing/CompensatingTimeSampler.cs` |
| 帧增量（不记账） | `Timing/UncompensatedTimeSampler.cs` |
| 新增采样模式 | 契约 `Interfaces/Timing/ITimeSampler.cs` + `TimerCore` 静态构造注册 |
| 换时钟（宿主自有钟） | `TimeSourceCore` 的 protected 构造 + `SetHostFeeding`；注册走 `TimerCore.RegisterTimeSource` |
| tick ↔ TimeSpan 换算 | `TimeConversion`（在 `TimeSourceCore.cs`） |
| 「定时器」能力 | 无公开 API。内部等待看 `Timing/PreciseTimerWait.cs` / `PreciseTimerScheduler.cs`；帧节奏看 `FramePacerCore` |
| 等待精度 / Unix 亚毫秒睡眠 | `Timing/PreciseWaitableTimer.cs`（Windows）、`PreciseSleep.cs`（Unix）、`PreciseTimerScheduler.cs`、`PreciseTimerWait.cs`，见 §九 |

---

## 八、陷阱（带依据）

1. **`Seek` 会 `Wake()`，`Pause` 不会**（`Seek` 末尾；`Pause`/`Resume` 的 `woken?.TrySetResult`）。暂停中 seek 会顶醒消费者画出新位置再停回去。
2. **`Resume` 在 rate 为 0 时不前进**：`IsPaused` 变假、`IsAdvancing` 仍假（`Resume` remarks）。
3. **`CompensatingTimeSampler` 不丢步**：欠账无上限保留在 `PendingSteps`；`SkipPendingSteps` 只作用于当前已累计的欠账，不采样源（需要先结算新流逝时间就先用 `Advance`/`AdvanceAll`），`AdvanceAll` 忽略 `MaxStepsPerCall`。`SkippedSteps > 0` 时虚拟钟按 `_delivered` 走，跳过步数仍计入虚拟总时间；epoch rebase 清欠账但不清 `SkippedSteps`。
4. **`UncompensatedTimeSampler.Sample()` 在同一次 tick 内重复调用、暂停中或 rate 为 0 时返回 `default`**（`Sample` 的 `elapsed <= 0` 分支）；返回的 `Total` 也归零，不能当总时长。
5. **`TimerCore` 的键是私有的、从不交出**（`TimerCore` remarks）；整体替换字典会丢默认项。
6. **`CreateTimeSource<TContract>` 泛型实参写实现类型**会在运行时抛 `InvalidOperationException`，编译期正常（`CreateTimeSource<TContract>`）。
7. **`CompensatingTimeSampler.ReadCoherentSample` 的默认源走 `ICoherentTimeSource` 单快照**；其它 `ITimeSource` 走 Epoch→Ticks→复核 Epoch 重试，重试窗口由 `ScriptedTimeSource` 的 `OnEpochRead` 测试驱动（`CompensatingTimeSamplerTests.ARebaseBetweenTheEpochAndTicksReadsIsNotPaidAsABurst`、`ResetDoesNotBankARebaseThatLandsBetweenItsReads`）。
8. **`TimerCoreRegistryTests` 用私有标记契约 `IMarkerSource` / `IMarkerSampler` 并标 `[DoNotParallelize]`**；直接注册 `ITimeSourceControl` 会换掉进程级默认（`TimerCoreRegistryTests.cs`）。
9. **`SetHostFeeding` 的推模式**：只提供 protected 构造、不调 `SetHostFeeding`，会得到「冻结 stamp + 仍报 true 的 `IsAdvancing`」（`TimeSourceCore` protected 构造的 `nowStamp` 参数文档）。

---

## 九、等待原语（内部）

- **`PreciseWaitableTimer`**：`CreateWaitableTimerExW(..., CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)` 的 `WaitHandle` 包装；`TryCreate()` 在非 Windows、浏览器 WASM（`NET5+` 用 `OperatingSystem.IsWindows()/IsBrowser()`；老 TFM 用 `PlatformID.Win32NT`）与旧 Windows 上返回 `null`。不调用 `timeBeginPeriod`；创建失败经 `Debug` / `Console.Error` 警告一次（`UnavailableWarning`），由用户自行决定是否调整系统定时器分辨率。`Arm(TimeSpan)` 负责 `SetWaitableTimer`，`Cancel()` 负责取消。
- **`PreciseSleep`**（`#if NET5_0_OR_GREATER`）：非 Windows 且非浏览器时 P/Invoke libc `nanosleep`，遇 `EINTR` 用剩余时间续睡；非 OOM 异常或非 EINTR 错误把 native 状态置 -1 并停止重试。回退顺序是线程级 `PreciseWaitableTimer`（`Arm` + `WaitOne`）→ `Thread.Sleep` 整毫秒（向上取整）；不使用自旋。
- **`PreciseTimerScheduler`**（`#if NET5_0_OR_GREATER`）：进程级单例（`Lazy<PreciseTimerScheduler?>`）。浏览器上 `Create` 返回 `null`（WASM 单线程没有 Thread，`PreciseTimerWait` 退回 `System.Threading.Timer`）。一条后台线程 `VeloxDev.PreciseTimer` + 一个最小堆；Windows 是「高分辨率可等待定时器 + `AutoResetEvent`，`WaitForMultipleObjects`」，其它平台是「`Monitor.Wait` 按整毫秒粗等 + `PreciseSleep` 收尾」。到期 `Entry` 经 `owner.OnSchedulerDue()` 投线程池，调度线程不跑业务回调。`Schedule` / `Cancel` 只在堆顶截止点变化时唤醒。
- **`PreciseTimerWait`**（`#if NET5_0_OR_GREATER`）：默认构造先看 `TimerCore.CurrentTimerWaitScheduler`——注册过就 `CreateWait()` 走宿主的 `ITimerWait` 后端，未注册时解析 `PreciseTimerScheduler.Instance`（后端优先、也不为未使用的后端拉起调度线程）；显式 `internal PreciseTimerWait(PreciseTimerScheduler?)` 构造忽略注册的后端（传 `null` 强制 `System.Threading.Timer` 回退）——`Fire` / `Dispose` 取消装表后用 `Interlocked.Exchange` 放行续体一次；`CancelPending` 丢弃续体不放行；取消走自己的 `CancellationTokenRegistration` → `Fire`，不依赖后端再叫醒。后端路径同样在 `Schedule` 调 `ITimerWait.Schedule`、在 `Fire`/`CancelPending` 调 `Cancel`、在 `Dispose` 调 `Dispose`。调度器路径：`Schedule` 把截止点插进调度器；`OnSchedulerDue` 用 `ThreadPool.UnsafeQueueUserWorkItem` 投递自身 `IThreadPoolWorkItem`。分配量测在 `ReusableTimerWaitTests.CostsLessToWaitThanTaskDelay`（100 次 1 ms 等待、两轮取最小；整进程计数噪声下断言 `reusableBest * 8 <= delayBest`；单跑约 0B/wait）。测试在 `TimingFallbackTests.cs` / `TimerWaitBackendTests.cs`。老 TFM 保留逐实例实现：Windows 高分辨率可等待定时器 + `RegisterWaitForSingleObject`，其它平台 `System.Threading.Timer`。
- **回退测试**：`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/Timing/TimingFallbackTests.cs` 测 `NET5+` 回退；`Src/Test/Functional/Compatibility/Shared/TimingFallbackTests.cs` 链接进 NetStandard/NetCoreApp30/Net5 兼容套件，同一份 `TimingFallbackProbe` 也编进 net461 smoke。
- **消费者**：`TransitionSystem/Runtime/DispatchedFramePacer.cs` 用 `PreciseTimerWait`（`ReusableTimerWait` 是别名子类）；`TimeLine/LoopChannel.cs` 的异步循环用 `PreciseTimerWait`，同步循环用 `PreciseWaitableTimer`，Unix 路径用 `PreciseSleep`。浏览器 WASM 上本模块的等待原语全部跳过 `PreciseTimerScheduler`；未附着 `WebAssemblyCore`（`VeloxDev.Core.WebAssembly`）时 `PreciseTimerWait` 回退 `System.Threading.Timer`，附着后由 `WebAssemblyCore.AttachAsync` / `AttachHeadless` 注册的 rAF 等待后端接管（`BrowserTimerWait`，与 pacer 共用 `requestAnimationFrame` 循环），同时经 `TimerCore.RegisterTimeSource<ITimeSourceControl>` 换上 `BrowserFrameTimeSource` 可见性时钟（[TransitionSystem/adapters/razor.md](../TransitionSystem/adapters/razor.md) §二.2）。
- **精度测试的宿主地板**：`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/Timing/TimingEnvironment.cs` 用 9 次 `Thread.Sleep(1)` 的中位数测 `SleepFloorMs`；`WakeSlackMs = max(0, floor - 1)`；`IsCoarse = !OperatingSystem.IsWindows() && WakeSlackMs > 1.5`。粗粒度宿主上 `TimingPrecisionTests` / `TransitionPrecisionTests` / `TickManagerPrecisionTests` 与 `Src/Test/Functional/Compatibility/Shared/TimingFallbackTests.cs` 按地板放宽帧数与频率下限，均值与分位上界按周期 + 250ms 吸收虚拟化调度停顿，Windows 保持严格界。
