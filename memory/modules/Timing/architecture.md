# Timing 架构

> 代码：`Src/Core/VeloxDev.Core/Timing/`、契约在 `Src/Core/VeloxDev.Core/Interfaces/Timing/`。
> 这是**全仓库唯一的时间权威**。任何「现在几点、走了多远、还走不走」的问题，答案只在这里。
> 帧节奏（每次唤醒隔多久、下一个续体怎么排队）归 `TransitionSystem`，见 `Src/Core/VeloxDev.Core/TransitionSystem/Runtime/FramePacerCore.cs`；本模块只回答「时间轴在哪」，另带一组**内部**等待原语（`PreciseTimerScheduler` / `PreciseSleep` / `PreciseWaitableTimer` / `PreciseTimerWait`）给 TimeLine 与 TransitionSystem 用。

---

## 一、这个模块是什么，不解决什么

**是什么。** 一条**绝对、从不重启**的虚拟时间轴，外加把它包成帧增量的采样器。

三件事各自独立地定义它：

| 维度 | 由谁决定 | 依据 |
|---|---|---|
| 现在在哪 | `_anchorVirtual` + (真实时钟 − `_anchorReal`) × `_speed` | `TimeSourceCore.cs` 的 `Advance` |
| 走不走 | `_hostFeeding && !_paused && _rate > 0` | `TimeSourceCore.cs` 的 `Advances` |
| 停在哪 | `_parkGate` 非空 ⟺ `!IsAdvancing` | `TimeSourceCore.cs` 的 `RefreshParkGate` |

**不解决什么：**

| 你以为在这里 | 其实在哪 |
|---|---|
| 「下一帧什么时候来」/ 帧栅格 / FPS 上限 | `TransitionSystem/Runtime/FramePacerCore.cs` + 各适配器的 `TransitionInterpreter.CreateFramePacer`（`TimerCore` 的类 remarks 划了这条界） |
| 暂停时要不要记欠账、恢复后补不补帧 | `CompensatingTimeSampler.Advance` 里的 **epoch 丢弃**：暂停期间一步不欠，是构造性的 |
| 睡眠/等待/续体调度 | 消费者自己的循环（`TransitionSystem/Runtime/TransitionInterpreter.cs` 采样循环里的 `EmitFrame`-then-`WaitWhileStalledAsync`）；实际等待走本模块的内部原语，见 §九 |
| 定时器（「N 毫秒后叫我」） | 没有公开 API。本模块**只报位置，不报事件**；内部 `PreciseTimerWait` 只服务框架的采样循环（见 §九） |
| 反向播放 | 不成立。时间只向前，`SetRate` 拒绝负数（`SetRate` 的 `rate < 0d` 守卫） |
| 真实墙钟的单调性保证 | 靠 `Stopwatch.GetTimestamp()`（`TimeSourceCore.MachineStamp`）。注入源自己负责单调 |
| GUI 线程安全 | 不保证、也不需要：读无锁、写串行，控制调用可从任意线程发（`SetHostFeeding` 的 remarks 明说 `callable from any thread`） |

---

## 二、一份状态，两套协议：写者串行、读者无锁

`TimeSourceCore` 的状态是一组 `long`（`_version`/`_epoch`/`_anchorReal`/`_anchorVirtual`/`_speed`/`_rate`，见 `TimeSourceCore` 的这些字段）+ 一组 `bool`/`TaskCompletionSource`（`_paused`/`_hostFeeding`/`_parkGate`）。两套协议分开管：

- **写**：`lock (_writeGate)`（`TimeSourceCore._writeGate`）。所有控制调用都在里面改状态。
- **读**：`Rebase` 每次在 `_writeGate` 内更新字段后一次性发布不可变 `Snapshot` 引用；`Now`、`Epoch`、`Rate` 和 `ICoherentTimeSource.ReadCoherentSample` 只读该快照，无锁、不自旋、不重试。

读发生在每一帧、每个消费者上，写只发生在控制调用。`_version` 每次 publish **被撞两次**（奇数 → 偶数，`Rebase` 里的两次 `Interlocked.Increment(ref _version)`），不能当身份标识；`_epoch` 每次 rebase 只 +1，在括号**内**自增（`Rebase` 里 `Interlocked.Increment(ref _epoch)`）——消费者不会看到「新 epoch + 旧字段」（`_epoch` 字段的注释）。

| 控制调用 | `speed` | `rate` | `virtualTarget` | 动 epoch | 装/清 gate | 依据 |
|---|---|---|---|---|---|---|
| `Pause()` | `0` | 不变 | — | ✅ | 只可能装 | `Rebase(speed: 0L, …)` |
| `Resume()` | `_rate` | 不变 | — | ✅ | 清（若 rate>0） | `Rebase(speed: _rate, …)` |
| `SetRate(r)` | `_paused ? null : r` | `r` | — | ✅ | 两向都可能 | `Rebase(speed: _paused ? null : scaled, …)` |
| `Seek(pos)` | 不变 | 不变 | `target` | ✅ | 实际恒 null | `Rebase(…, virtualTarget: target)` |
| `SetHostFeeding(b)` | 不变 | 不变 | — | ❌ | 两向都可能 | `SetHostFeeding` |

**三条规矩：**

- **`SetRate` 在暂停中只记住、不启动。** `speed: _paused ? null : scaled`（`SetRate` 的 `Rebase(speed: _paused ? null : scaled, …)`）：暂停中设一个非零 rate，`_rate` 变了但 `_speed` 留 0，于是 `IsPaused` 为真、`IsAdvancing` 仍为假，等 `Resume` 才走。
- **`SetHostFeeding` 不是 rebase。** 它**不动 epoch、不动锚点**（`SetHostFeeding` 的 remarks 明说 `Not a rebase`）：位置原样接上，累加器的基准仍然有效。宿主自己的钟在 feed 静默期间还在走，那是「跳变」不是「停摆」，该用 `Seek` 表达。
- **`Wake()` 是替换 gate，不是就地 complete。** `_parkGate = NewGate()` 之后才 `TrySetResult` 旧的那个（`Wake`）。就地 complete 会让停着的消费者下一次 `await` 立刻返回，一帧帧空转。

**「暂停期间不记账」是怎么实现的：不是判 `_paused`，而是 `speed = 0`。** 读者 `Now` 从来不读 `_paused`/`_rate`，只读 `_anchorVirtual`/`_anchorReal`/`_speed`（`Now` 里读取 `_anchorVirtual`/`_anchorReal`/`_speed`）。暂停语义完全落在 `Pause` 把那组字段写成什么上（`Advances` 的注释把 `RefreshParkGate` 与 `Advances` 绑在同一个表达式上）。

**续体在锁外完成。** `Pause`/`Resume`/`SetRate`/`Seek`/`SetHostFeeding` 这些调用都是「锁内改状态 + 拿回待完成的 gate，锁外 `TrySetResult`」（`Pause`/`Resume`/`SetRate`/`Seek`/`SetHostFeeding` 末尾的 `woken?.TrySetResult(true)`）。完成 gate 会**同步**跑续体，续体若重入控制调用就死在不可重入的锁上（`Resume` 的锁外注释）。

---

## 三、状态机：`IsAdvancing` 是不变量，不是公式

`IsAdvancing` 有三个独立来源能让它为假，且**互不蕴含**：

| 变假的路径 | 字段 | 谁改 |
|---|---|---|
| 被暂停 | `_paused` | `Pause`/`Resume` |
| rate 为 0 | `_rate`（经 `_speed`） | `SetRate(0)` |
| 宿主停止喂 | `_hostFeeding` | `SetHostFeeding(false)` |

`IsAdvancing` 与 `_parkGate` 都从 `Advances` 派生。**消费者必须 park 在 `IsAdvancing` 上，不能 park 在 `IsPaused` 上** —— host 停止 feed 会让位置冻结但 `IsPaused` 仍为假；若 `IsAdvancing` 报真，消费者永远不会 park，而这个失败**在宿主侧完全看不见**（`TimeSourceCore` 的 `_hostFeeding` 注释、`Interfaces/Timing/ITimeSource.cs` 的 `IsAdvancing` 说明）。

**`_parkGate` 的生命周期规矩（一个「必须成对」的不变量）：**

- 装：`RefreshParkGate` 里 `if (_parkGate is null) _parkGate = NewGate();`（`RefreshParkGate` 的 `_parkGate is null` 分支）。**绝不允许「装着一个已完成的 gate」**，否则 `while (!IsAdvancing) await WaitWhileStalledAsync()` 立刻返回、立刻重进，把一个核心热转（`RefreshParkGate` 里的原注释）。
- 清：`Advances` 为真时置 null 并把它交出去让调用方 complete（`RefreshParkGate` 的 `Advances` 分支）。
- 重装（`Wake`）：替换（见 §二）。
- **`WaitOnGateAsync` 在取消时是 `ThrowIfCancellationRequested`，不是 return**：一旦被取消就永久空转，因为没人会替它 resume 时间轴。
- `WaitWhileStalledAsync` 只在停摆时才建取消注册（`WaitWhileStalledAsync` 的 `CanBeCanceled` 分支）。

**epoch 与 ticks 是两次独立读。** `CompensatingTimeSampler.Advance` 先读 `Source.Epoch` 再读 `Source.Ticks`（`Advance` 里的两次读），中间没有原子性保证。所以「这两个值属于同一个 epoch」不能用它们配对来推断——采样器只在 epoch **变了**时才丢弃基准，读到的是「略早的 epoch + 略晚的 ticks」，表现是极偶然地多结算一小段。

---

## 四、采样器：一个记账，一个不记

| | `UncompensatedTimeSampler` | `CompensatingTimeSampler` |
|---|---|---|
| 输出 | 距上次采样的**实测间隔** | **固定步数** + 每步时长 |
| 状态 | 若干 `long`（`_lastTicks`/`_originTicks`） | 若干 `long`（`_stepTicks`/`_acc`/`_earned`/`_delivered`/`_dropped`/`_lastTicks`/`_epoch`） |
| 欠账 | 没有「欠」的概念 | 有，且**可被宽恕**（`_dropped`） |
| 暂停后首帧 | 天然干净：源不前进，下次采样只覆盖 resume 之后的帧（`UncompensatedTimeSampler` 的 `<remarks>`） | epoch 变了 → 基准归零（`CompensatingTimeSampler.Advance` 的 `epoch != _epoch` 分支） |
| 适用 | **帧循环**：一帧一个增量，不关心帧率 | **固定步物理/积分**：步数必须与时间成严格函数 |
| 缺省注册为 | `IUncompensatedTimeSampler` | `ICompensatingTimeSampler`，步长 16ms（`TimerCore.DefaultFixedStepMilliseconds` 与静态构造） |

**`CompensatingTimeSampler` 的三个量必须分开（`CompensatingTimeSampler` 的 `<remarks>`）：**

- `_acc` —— 还不够一整步的时间。**永远携带、永不四舍五入**。这是「不漂移」的全部内容。
- `_earned` —— 时间已经付过账的步数。有上限时它会跑在交付前面。
- `_delivered` —— 实际报出去的步数。**虚拟钟 = `_delivered × Step`**，所以它永远是整数计数、永远不是实测时间（`Advance` 里 `TimeSample(..., _delivered * _step.Ticks, ...)`）。

配套的数字与边界：

| 数字 | 值 | 含义 |
|---|---|---|
| `DefaultMaxStepsPerCall` | `8`（`CompensatingTimeSampler.DefaultMaxStepsPerCall`） | 一次调用最多补几步 |
| `DefaultMaxPendingSteps` | `64`（`CompensatingTimeSampler.DefaultMaxPendingSteps`） | 允许积的欠账，≈ 16ms 步长下一秒 |
| 超上限怎么办 | **宽恕超出部分并计入 `_dropped`**（`Advance` 的 `pending > _maxPendingSteps` 分支）。理由原文：不宽恕的话被挂起过的机器欠几百万步，限速偿还期间消费者比直接宽恕还落后得久 |
| `Step` 赋值 | 抛 `ArgumentOutOfRangeException` 当 `<= 0`（`Step` setter 的 `value <= TimeSpan.Zero` 守卫），并**清空 `_acc`**（同 setter 的 `_acc = 0`）：余数是「旧步长的分数」，对新步长不成立。已交付步数不动 |
| `_stepTicks <= 0` 兜底 | 置 1（`Step` setter 的 `_stepTicks <= 0` 兜底）：总线单位比 TimeSpan 的 100ns 还粗时，一步至少占一个 tick |
| `Total` 的算法 | `_delivered * _step.Ticks`（`Advance` 的 `_delivered * _step.Ticks`），**不吃余数** |

`TimeSamplerCore`（基类）**不持有采样状态、也不声明 `Reset`**：每个采样器在自己的构造里 prime 自己（`TimeSamplerCore` 的 `<remarks>`）。

---

## 五、`TimerCore`：按契约注册，不按实现注册

`TimerCore` 是静态注册表 + 工厂，用 `ConcurrentDictionary<Type, Func<...>>` 管源与采样器（`TimerCore.SourceFactories`/`SamplerFactories`），静态构造装上 Core 默认，所以**对内置契约（`ITimeSourceControl` / `IUncompensatedTimeSampler` / `ICompensatingTimeSampler`），查找永远解析得到**，除非平台在同一契约上覆盖过。

四条规矩：

1. **键是契约类型，不是实现类型。** 注册 `RegisterTimeSource<ITimeSourceControl>(...)`，不是写具体源的类型（`TimerCore` 的类 remarks、`RegisterTimeSource` 的 remarks）。注册到实现类型上会存到一个没人查的地方。
2. **查找按精确契约，没有回退。** 不回退到「更宽或更窄」的注册：回退得在多个可赋值键里挑一个，而字典顺序未定义 → 同一查找在不同运行里返回不同实现（`CreateTimeSource` 的 remarks）。找不到就抛 `InvalidOperationException`（`CreateTimeSource` 的抛错分支）。
3. **每次查找都新建实例。** 有唯一时钟的宿主也保持这个形状：**每次调用返回一个「包着同一份 feed 的新 wrapper」，不是共享单例**（`TimerCore` 的 remarks `Every lookup builds a new instance`）。单例会让暂停一个通道暂停所有通道。
4. **`AddOrUpdate` 后写者胜**，与 `InterpolatorCore.RegisterInterpolator` 同一规矩（`TimerCore` 的 remarks `Installation is last-writer-wins`）。

**「定时器不是时间权威」这条边界的落点。** `TimerCore` 的类注释把这条缝写给「**拥有时间的宿主**」——player loop、媒体位置、音频回调，不给框架的渲染循环。`Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionInterpreter.cs` 的 remarks 那句「`Task.Delay` is never a timing source」是同一件事的另一面。

**「谁在用 Timing」——仓库内的消费者清单（全在 Core 内）：**

| 调用 | 位置 |
|---|---|
| `TimerCore.CreateTimeSource<ITimeSourceControl>()` | `TransitionSystem/Effects/Transition.cs`（默认时间轴）、`TransitionSystem/Sampling/SamplerSet.Run`（没人控制得住的私有时间轴）、`DynamicTheme/ThemeManager.cs`（整场共享一条轴）、`TimeLine/TickManager.cs` 的 channel `_bus`（每个 channel 一条总线） |
| `TimerCore.CreateTimeSampler<...>` | `TimeLine/TickManager.cs` 的 channel 构造（`_updateSampler`/`_fixedSampler`，显式 16ms 步长） |

也就是说 **Timing 只服务 `TransitionSystem`、`DynamicTheme` 与 `TimeLine` 这几个模块**（都与本模块同在 `Src/Core/VeloxDev.Core/` 内）。`Src/Adapters/` 下 GUI 适配器**一家都不直接引用 Timing**（它们经 `Transition<T>`/`TransitionHostBase` 间接用）。

**`Src/` 里的注册者全是测试。** `RegisterTimeSource`/`RegisterTimeSampler` 的调用者只有 `TimerCore` 的静态构造和测试（`Src/Test/Unit/Core/VeloxDev.Core.Test/Timing/TimerCoreRegistryTests.cs`）。宿主自有钟那条缝（`protected TimeSourceCore(Func<long>, long)` + `SetHostFeeding`）在生产代码里**没有任何实现**——仓库内只有测试走过它（`Src/Test/Unit/Core/VeloxDev.Core.Test/Timing/HostTimeSourceTests.cs` 的 `PullHostSource`/`PushHostSource`）；`FakeTimeSource` 则是直接实现 `ITimeSourceControl`，不走这条缝。所以那条缝是「给未来的宿主预留的、已建好但没人走的路」。

---

## 六、不变量

**A. 顺序/成对类**

1. **`_version` 必须成对撞。** 每次 publish 撞两次（奇数 → 偶数，`Rebase` 里的两次 `Interlocked.Increment(ref _version)`），且 `_epoch` 在两次之间（`Rebase` 里 `_epoch` 自增）。漏撞一次，读者会永久看到奇数 version 而热转。
2. **控制调用改状态必须在 `_writeGate` 内。** 锁串行化写者，并在 `Rebase` 结尾原子替换 `_snapshot`；读者只读快照，因此不会看到新旧字段混搭。
3. **gate 只能由「清掉它的那次调用」complete。** 统一形式：`RefreshParkGate` 返回被清的那个，调用方在**锁外**完成。这条规矩四次控制调用完全一致，`Pause`/`Seek` 里 `woken` 恒为 null 也照写（`Pause` 与 `Seek` 里 `woken` 的注释）。
4. **`Wake` 必须替换而非就地完成**（`Wake` 的 remarks）。
5. **`Advance` 必须先取整再相乘**（`Advance` 的取整分支）。

**B. 值语义/边界类**

6. **`Scale = 10_000L` 决定 rate 的分辨率是 1e-4。** `SetRate` 里 `scaled = (long)(rate * Scale)`（`SetRate` 的 `scaled` 计算），小于 1e-4 的非零 rate 会**截断为 0** → 时钟静默冻结，**不抛异常**。`SetRate` 只拒绝负数（它的 `rate < 0d` 守卫），不拒绝「小到变成 0」。
7. **`-0.0` 不抛。** `rate < 0d` 对 `-0.0` 为假，`(long)(-0.0 * Scale) == 0`，落到「冻住」这一支。是「负数的边界含 -0.0」还是「不含」，代码只给你这一个答案。
8. **极大 rate / `double.PositiveInfinity` 落到 `long` 饱和**，不是异常（`(long)` 转换语义）。会被 `Advances` 判为在走，位置按饱和后的大 speed 前进。
9. **`Advance` 对 `elapsedTicks <= 0` 返回原位置**（`Advance` 的 `elapsedTicks <= 0L`）：单调钟不该倒走，真出现负值时保持不动，好过把往回跳的位置交给采样循环。
10. **`DefaultTicksPerSecond = Stopwatch.Frequency`，不可移植**（`TimeConversion.DefaultTicksPerSecond`）。宿主在别处计时必须自报单位，否则消费者做的每次换算都静默差一个比值（`ticksPerSecond` 参数文档）。`TimeConversion` 的每个成员都**收单位做参数**而不是假设一个（`TimeConversion` 的 `<remarks>`）。

**C. 反直觉类**

11. **`TimeConversion` 住在 `TimeSourceCore.cs` 里**（`TimeSourceCore.cs`），没有自己的文件。找「tick 换算」时别去 grep 文件名。
12. **`_nowStamp` 是委托字段，不是虚方法**（`TimeSourceCore._nowStamp` 及其注释）：stamp 在构造函数里读一次；虚方法会在子类自己的构造赋值之前跑 override。
13. **`TimeSourceCore` 的默认构造把 `MachineStamp` 与 `DefaultTicksPerSecond` 一起传下去**（`TimeSourceCore()` 默认构造），所以两个默认值是**绑定的**：换了自定义 stamp 却忘了 ticksPerSecond，就得到上面第 10 条的静默比例错误。
14. **`Advance` 的溢出边界被量化过**（`Advance` 的 remarks）：先乘后除在 `long.MaxValue / speed` 处溢出 —— speed 10000 时 Windows 约 **2.9 年**、Linux 约 **10.7 天**（Linux 上一个 Stopwatch tick 是一纳秒）。C# 算术 unchecked，失败不是异常而是静默回绕成负位置，消费者从此永久卡住。先除后乘的性能代价被量过并写进注释：乘在前 **0.23 ns**、除在前 **0.61 ns**，安全成本 **0.38 ns**；一次动画每帧跑一次，100 个动画 60FPS 下是**每秒 2.3 µs**（`Advance` remarks 里的量测段）。
15. **`protected TimeSourceCore(Func<long>, long)` 的守卫刻意不用 `ThrowIfNull`/`ThrowIfLessThan`**：Core 多目标到 netstandard2.0 与 netframework4.6.1，`ThrowIfNull`/`ThrowIfLessThan` 在这些目标上不存在（`TimeSourceCore` 的 protected 构造里的注释）。
16. **`Ticks` 是绝对虚拟 tick，`Position` 是相对 `_origin` 的 `TimeSpan`**（`TimeSourceCore.Ticks`/`Position`）。`PassAnchor` 这类锚点用 `Ticks`（绝对），人看的用 `Position`（相对）。`_origin` 在构造时一次性记下（`TimeSourceCore._origin` 的赋值），之后没有任何写者。

---

## 七、入口：我要改 X，先打开哪个文件

| 我想改 | 打开 |
|---|---|
| 暂停/恢复/调速/Seek 的语义 | `Timing/TimeSourceCore.cs` 的四个控制调用 + `Rebase` |
| 「停不停」的判据 | `TimeSourceCore.Advances`（**唯一**的合成点） |
| 停摆时消费者怎么被唤醒 | `TimeSourceCore.cs` 的 `RefreshParkGate`、`Wake` |
| 位置的数学（锚点、speed、溢出） | `TimeSourceCore.cs` 的 `Advance` |
| 无锁读协议 | `TimeSourceCore.Now` |
| 固定步长积分 / 补帧上限 / 宽恕 | `Timing/CompensatingTimeSampler.cs` |
| 帧增量（不记账的那种） | `Timing/UncompensatedTimeSampler.cs` |
| 新增一种采样模式 | 契约 `Interfaces/Timing/ITimeSampler.cs` + 在 `TimerCore` 的静态构造注册 |
| 换掉时钟（宿主自有钟） | `TimeSourceCore` 的 protected 构造 + `SetHostFeeding`；注册走 `TimerCore.RegisterTimeSource` |
| tick ↔ TimeSpan 换算 | `TimeConversion`（住在 `TimeSourceCore.cs`） |
| 「定时器」能力 | 不存在公开 API。内部等待看 `Timing/PreciseTimerWait.cs` / `PreciseTimerScheduler.cs`；帧节奏看 `FramePacerCore`（TransitionSystem） |
| 等待精度 / Unix 亚毫秒睡眠 | `Timing/PreciseWaitableTimer.cs`（Windows）、`PreciseSleep.cs`（Unix）、`PreciseTimerScheduler.cs`、`PreciseTimerWait.cs`，见 §九 |

---

## 八、陷阱（带依据）

1. **`Seek` 会 `Wake()`，`Pause` 不会。** `Seek` 末尾无条件叫 `Wake`（`Seek`），是为了「暂停中的 seek」可见：停着的消费者被顶醒、画出刚被移到的位置、再停回去。`Pause`/`Resume` 只靠 `RefreshParkGate` 的返回值（各自的 `woken?.TrySetResult(true)`）。
2. **`Resume` 在 rate 为 0 时不会让时间前进。** `IsPaused` 变假但 `IsAdvancing` 仍假（`Resume` 的 remarks）。「resume 了为什么还是不动」答案是 rate。
3. **`CompensatingTimeSampler` 的 `PendingSteps` 上限是「宽恕」不是「丢弃」。** 超出的部分进了 `DroppedSteps`（`Advance` 的 `pending > _maxPendingSteps` 分支），`pending` 被压回上限（`Advance` 里的 `pending = _maxPendingSteps`）；`Total` 按 `_delivered` 算（`Advance` 的 `TimeSample` 构造）——所以 `DroppedSteps > 0` 的机器上，虚拟钟**永远落后于真实时间**，这是有意的，不是 bug。
4. **`UncompensatedTimeSampler.Sample()` 在同一次 tick 内重复调用（或暂停中、rate 为 0 时）返回 `default`**（`UncompensatedTimeSampler.Sample` 的 `elapsed <= 0` 分支，注释把三种情形都列了），调用方应据此跳过这一帧。注意它返回的是 `TotalTime` **也一并归零**的 `default`，所以不能拿 `default` 的 `Total` 当「总时长」——它给的是「本次无进展」。正常返回时 `Total = now − _originTicks`（`Sample` 返回的 `TimeSample`），且 `Step` 恒为 `0`（`TimeSample.cs` 的 `Step` 文档：「零表示不补偿的采样器」）。
5. **`TimerCore` 的键是私有的、从不交出**（`TimerCore` 的 remarks `The keys are private and never handed out`）：子类或调用方整体替换字典会丢掉默认项，让所有查找变成不可解析。
6. **`CreateTimeSource<TContract>` 的泛型参数写错**（写实现类型而不是契约）会在**运行时**抛 `InvalidOperationException`，编译期完全正常（`TimerCore.CreateTimeSource<TContract>`）。异常消息里刻意复述了这条。
7. **`CompensatingTimeSampler` 的 `Epoch` 与 `Ticks` 必须一起读**：`ReadCoherentSample` 读 Epoch→Ticks→复核 Epoch，变了重试；分两次读会把夹在中间的 rebase 当作一次真实间隔，向前 seek 变 burst、向后 seek 变负账（`CompensatingTimeSamplerTests.ARebaseBetweenTheEpochAndTicksReadsIsNotPaidAsABurst`、`ResetDoesNotBankARebaseThatLandsBetweenItsReads`）。

---

## 九、等待原语（内部）

- **`PreciseWaitableTimer`**：`CreateWaitableTimerExW(..., CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)` 的 `WaitHandle` 包装；`TryCreate()` 在非 Windows、浏览器 WASM（`NET5+` 用 `OperatingSystem.IsWindows()/IsBrowser()` 判；老 TFM 用 `PlatformID.Win32NT`）以及旧 Windows 上返回 `null`，移动端不会碰 kernel32。不调用 `timeBeginPeriod`，不加全局副作用；Windows 创建失败（早于 Windows 10 1803）时经 `Debug` / `Console.Error` 警告一次（`UnavailableWarning`）：本机 VeloxDev 帧循环精度不足，需要时由用户自行用 `timeBeginPeriod(1)` 修改系统定时器分辨率，VeloxDev 永不代为执行。
- **`PreciseSleep`**（`#if NET5_0_OR_GREATER`）：非 Windows 且非浏览器时 P/Invoke libc `nanosleep`；浏览器跳过 P/Invoke，Windows/浏览器/移动端失败回退线程级 `PreciseWaitableTimer`（高分辨率可等待定时器，阻塞等待），再不可用才回退整毫秒 `Thread.Sleep`；不使用自旋。P/Invoke 抛任何非 OOM 异常或返回非 EINTR 错误都会把 native 状态置为不可用，不再重试。**Unix 的 `Thread.Sleep(TimeSpan)` 会截成整毫秒**，所以不能直接拿它睡亚毫秒等待。
- **`PreciseTimerScheduler`**（`#if NET5_0_OR_GREATER`）：进程级单例（`Lazy<PreciseTimerScheduler?>`）。`OperatingSystem.IsBrowser()` 时 `Create` 返回 `null`（WASM 单线程没有 `Thread`，`PreciseTimerWait` 退回 `System.Threading.Timer`）。一条后台线程 + 一个最小堆。Windows 是「一个高分辨率可等待定时器 + 一个 `AutoResetEvent`，`WaitForMultipleObjects`」；其它（Linux/macOS/Android/iOS）是「`Monitor.Wait` 按整毫秒粗等 + `PreciseSleep` 收尾」。到期的 `Entry` 通过 `IThreadPoolWorkItem` 投线程池（零分配），调度线程不跑业务回调。`Schedule` / `Cancel` 只在堆顶截止点变化时唤醒调度线程。
- **`PreciseTimerWait`**（`#if NET5_0_OR_GREATER`）：`Schedule` 把截止点插进调度器；`OnSchedulerDue` 投递自身 `IThreadPoolWorkItem`；取消/释放只做一次 `Interlocked.Exchange` 放行续体。分配实测单独运行 0B/wait（`ReusableTimerWaitTests.CostsLessToWaitThanTaskDelay` 全套并行时噪声下用 `reusableBest * 8 <= delayBest` 量级断言；`TimingPrecisionTests` 钉 120Hz 精度、并发等待与平台守卫）。老 TFM（`< NET5_0_OR_GREATER`）保留逐实例实现：Windows 高分辨率可等待定时器 + `RegisterWaitForSingleObject`，其它平台 `System.Threading.Timer`。
- **回退测试**：`PreciseTimerWait` 的 `NET5+` 类有 `internal PreciseTimerWait(PreciseTimerScheduler?)` 重载，传 `null` 强制走 `System.Threading.Timer` 回退；`Core.Test` 的 `Timing/TimingFallbackTests.cs` 钉它的唤醒区间、取消唤醒与并发。旧 TFM 的逐实例分支由 `Src/Test/Compatibility/Shared/TimingFallbackTests.cs` 链接进 NetStandard/NetCoreApp30/Net5 三个兼容套件（同一份 `TimingFallbackProbe` 也编进 net461 smoke），钉 60/120 FPS 的均值与平台相关尾界、无每帧分配、Exit 后停止推帧；Windows 与 Linux 容器均跑过。
- **消费者**：`TransitionSystem` 的默认 pacer 用 `PreciseTimerWait`（`ReusableTimerWait` 是它的别名子类）；`TimeLine` 的异步循环也用它，同步循环的 Windows 路径用 `PreciseWaitableTimer`（每线程一个 handle）、Unix 路径用 `PreciseSleep`。
- **精度测试的宿主地板**：`Src/Test/Unit/Core/VeloxDev.Core.Test/Timing/TimingEnvironment.cs` 用 `Thread.Sleep(1)` 中位数测宿主唤醒粒度；非 Windows 且超出 1.5ms 时 `IsCoarse` 为真，`TimingPrecisionTests` / `TransitionPrecisionTests` / `TickManagerPrecisionTests` 与 `Src/Test/Compatibility/Shared/TimingFallbackTests.cs` 改用地板推导的帧数、频率与均值界，分位尾界放宽到周期 + 250ms，Windows 保持严格界。GitHub `macos-latest` arm64 runner（3 vCPU）实测 `Thread.Sleep(1)` 均值 6.14ms、`PreciseSleep(1.6ms)` 均值 9.57ms、`sleepNativeState=1`、60fps p95 68.56ms、30fps p95 95.75ms；该宿主上毫秒级精度断言测的是虚拟化定时器的唤醒延迟，不是等待原语的回退路径。
