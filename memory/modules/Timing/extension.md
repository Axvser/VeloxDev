# Timing 扩展

> 契约：`Src/Core/VeloxDev.Core/Interfaces/Timing/`。实现与注册表：`Src/Core/VeloxDev.Core/Timing/`。
> 架构与不变量见同目录 `architecture.md`。

本模块的扩展点分两类：

| 你想扩展的 | 官方做法 | 走哪条路 |
|---|---|---|
| 换「时间从哪来」 | 继承 `TimeSourceCore`，用 protected 构造注入宿主钟 + `SetHostFeeding` | §三 A / §三 B |
| 换「时间怎么切成帧」 | 实现 `ITimeSampler` 的一个派生契约并在 `TimerCore` 注册 | §三 C |
| 换掉整条时间轴的状态机 | 不提供实现接口的扩展点 | §二 1 |

---

## 一、扩展点地图

| 扩展点 | 在哪 | 什么时候用 |
|---|---|---|
| `protected TimeSourceCore(Func<long> nowStamp, long ticksPerSecond)` | `Timing/TimeSourceCore.cs` 的 protected 构造 | 宿主能回答「现在几点」——拉模式 |
| `protected SetHostFeeding(bool)` | `Timing/TimeSourceCore.cs` 的 `SetHostFeeding` | 宿主位置在回调里到达、喂一段停一段——推模式（与上一条同用） |
| `TimerCore.RegisterTimeSource<TContract>(Func<TContract>)` | `Timing/TimerCore.cs` 的 `RegisterTimeSource` | 把某契约的时钟换成自己的 |
| `TimerCore.RegisterTimeSampler<TSampler>(Func<ITimeSource, TSampler>)` | `Timing/TimerCore.cs` 的 `RegisterTimeSampler` | 换「时间怎么被切成帧增量」 |
| `TimerCore.RegisterTimerWaitScheduler(ITimerWaitScheduler)` | `Timing/TimerCore.cs` 的 `RegisterTimerWaitScheduler`；契约 `Interfaces/Timing/ITimerWaitScheduler.cs` 的 `ITimerWaitScheduler` 与 `Interfaces/Timing/ITimerWait.cs` 的 `ITimerWait` | 宿主自有帧源接管内部 `PreciseTimerWait` 的完成时机（只定何时到期；取消、重装表、放行续体仍归 `PreciseTimerWait`，实现不收 token，`Cancel`/`Dispose` 后不得再调回调） |
| `TimerCore.UnregisterTimeSource/TimeSampler<T>()` | `Timing/TimerCore.cs` 的 `UnregisterTimeSource` / `UnregisterTimeSampler` | 卸载自己的注册（主要给测试） |
| `ITimeSampler` 及两个派生契约 | `Interfaces/Timing/ITimeSampler.cs`、`ICompensatingTimeSampler.cs`、`IUncompensatedTimeSampler.cs` | 新采样模式挂哪个名下 |
| `TimeConversion` | `Timing/TimeSourceCore.cs` 的 `TimeConversion` | tick ↔ TimeSpan 换算；住在 `TimeSourceCore.cs`，没有独立文件 |

不需要扩展的：`ITimeSource`（读面）、`ITimeSourceControl`（控制面 `Pause`/`Resume`/`SetRate`/`Seek`/`Wake`）—— 由 `TimeSourceCore` 实现，宿主不要自己从头实现（§二 1）。

---

## 二、官方做法 vs 看着能编译、但错的捷径

### 1. 宿主自有钟：继承，不是实现 `ITimeSourceControl`

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | `class GameLoopSource : TimeSourceCore { public GameLoopSource() : base(() => GameLoop.Now, GameLoop.TicksPerSecond) { } }`，feed 起停时 `SetHostFeeding(...)` | 锚点算术、epoch 协议、溢出守卫、park 信号全部继承 |
| ❌ 捷径 | `class GameLoopSource : ITimeSourceControl { ... }` 从头实现 | 要自己重造 `_parkGate` 成对语义、`Wake` 替换、epoch 自增、`Advance` 先除后乘、`Rebase` 快照发布；漏任一条都不报错，症状分别是热转、掉帧、消费者永久卡死、seek 后凭空补步 |
| ❌ 捷径 | 继承 `TimeSourceCore` 后重写 `Ticks` / `IsAdvancing` | 两者不是虚属性（`TimeSourceCore.cs`），编译不过；读面只能由状态导出 |

依据：`TimeSourceCore` 的 protected 构造 XML 注释与 `TimerCore` 的类 remarks。

### 2. 推模式宿主：`SetHostFeeding` 不可省

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | stamp 返回上一次收到的位置，feed 开始/停止时调 `SetHostFeeding(true/false)` | `IsAdvancing` 在 feed 静默时为假，消费者 park 住 |
| ❌ 捷径 | 只给构造，不调 `SetHostFeeding` | 冻结 stamp 背后是一个仍报 `true` 的 `IsAdvancing`；消费者永不 park，按采样间隔空转（`TimeSourceCore` protected 构造的 `nowStamp` 参数文档） |

不要用 `Pause` 代替 `SetHostFeeding`：`Pause` 是 rebase（动 epoch、动锚点），feed 静默不动这些（`SetHostFeeding` remarks `Not a rebase`）。

### 3. 注册：按契约注册，不按实现类型

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | `TimerCore.RegisterTimeSource<ITimeSourceControl>(static () => new GameLoopSource());` | 消费者 `CreateTimeSource<ITimeSourceControl>()` 拿到你的 |
| ❌ 捷径 | `TimerCore.RegisterTimeSource<GameLoopSource>(...)` | 注册成功返回 `true`，消费者查契约键查不到（`RegisterTimeSource` remarks、`CreateTimeSource<TContract>`）；`TimerCoreRegistryTests.RegisteringUnderAnImplementationTypeIsNotWhatAContractLookupFinds` 固化该行为 |

查找按精确契约，没有回退（`CreateTimeSource` remarks）。

### 4. 单例：注册的是「每次新建」的工厂

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | `static () => new Wrapper(OneSharedFeed)` | 每个消费者有自己的 pause / rate |
| ❌ 捷径 | `static () => singleton` | 暂停一个 channel 暂停所有 channel，与 `TickManager` 每 channel 一条总线的形状相反（`TimerCore` remarks `Every lookup builds a new instance`） |

### 5. 负数 rate：让它抛，不要 clamp

`SetRate` 对 `rate < 0d` 抛 `ArgumentOutOfRangeException`（`SetRate` 的 remarks）；消费者侧 `Math.Max(0, rate)` 会把调用错误变成静默暂停。要回退用 `Seek`。

### 6. 换采样模式：实现契约并在 `TimerCore` 注册

| | 做法 | 结果 |
|---|---|---|
| ✅ 官方 | 实现 `ICustomSampler : ITimeSampler`，`RegisterTimeSampler<ICustomSampler>(...)` | 按契约解析得到 |
| ❌ 捷径 | 在消费者里直接 `new MySampler(source)` | 绕过替换缝（`TimerCore` 的类 remarks） |
| ❌ 捷径 | 继承 `TimeSamplerCore` 后在基类构造里调自己的 `Reset()` | 基类构造先于派生字段初始化器，会读到未初始化字段；基类刻意不提供 `Reset`（`TimeSamplerCore` `<remarks>`），每个采样器在自己的构造里 prime 自己 |

### 7. 采样器状态放在自己身上

`TimeSamplerCore` 只有 `Source` 与换算助手（`ToTimeSpan` / `ToTicks` / `TicksPerSecond`）。新采样模式的状态（epoch 基准、累计量、上次读数）放在自己身上；epoch 判断不要搬进基类，不记账的采样器不需要它。

---

## 三、步骤清单

### A. 接一个「拉模式」宿主

1. `class <Host>TimeSource : TimeSourceCore`，构造调用 `: base(<host>.Now, <host>.TicksPerSecond)`。
2. 确认 `TicksPerSecond` 就是 stamp 的单位，不是 `Stopwatch.Frequency`；写错会让消费者每次换算差一个比值且无提示（`ticksPerSecond` 参数文档）。
3. 确认宿主时钟单调。`Advance` 只在单次调用内防倒走（`elapsedTicks <= 0L`），跨调用倒走的钟会把位置往回拉。
4. 注册：`TimerCore.RegisterTimeSource<ITimeSourceControl>(static () => new <Host>TimeSource());`。
5. 不要把它用作渲染循环的时钟；`TimerCore` 的类 remarks 把这条缝写给拥有时间的宿主（player loop、媒体位置、音频回调）。

### B. 接一个「推模式」宿主

1. stamp 返回上一次喂进来的位置：`private long _last; ... : base(() => _last, unit)`。
2. 每次收到位置回调时 `SetHostFeeding(true)` + 更新 `_last`。先喂后报还是先报后喂要选一个并自洽：报 `true` 后、`_last` 更新前会有读者看到「在走但位置没变」的窗口。
3. feed 停止时 `SetHostFeeding(false)`（任意线程可调，含宿主线程，`SetHostFeeding` remarks）。
4. 静默期间宿主钟继续走、恢复时想直接跳到新位置：用 `Seek`，不要靠 `SetHostFeeding`（`SetHostFeeding` remarks `Not a rebase`）。
5. 注册同 A·4。

### C. 新增一种采样模式

1. 在 `Interfaces/Timing/` 加契约 `IXxxSampler : ITimeSampler`（继承而非改 `ITimeSampler`，契约是查表键）。
2. 在 `Timing/` 实现它，继承 `TimeSamplerCore`，在自己的构造里 prime 自己，`Reset()` 只重置自己的字段。
3. 在 `TimerCore` 的静态构造里 `RegisterTimeSampler<IXxxSampler>(...)`。
4. 决定 rebase 后行为：跟随 `Source.Epoch` 丢弃基准，还是照常结算。默认丢弃（`CompensatingTimeSampler.Advance` 的 `epoch != _epoch` 分支）；不丢弃会在向后 seek 时还出负账、向前 seek 时补出未发生的步。
5. 若实现 `ICoherentTimeSource`，`CompensatingTimeSampler` 会优先取一次快照的 `(Epoch, Ticks)`；只实现 `ITimeSource` 时它退回复核 Epoch 的重试循环（`CompensatingTimeSampler.ReadCoherentSample`）。`Advance` / `Sample` 是每帧热路径，不在里面做重活。

---

## 四、联动清单

改 Timing 时必须同步检查：

| 改动 | 联动 |
|---|---|
| 加/改 `Timing/TimeSourceCore` 的控制调用语义 | `Src/Core/VeloxDev.Core/TimeLine/LoopChannel.cs`（`SetTimeScale` = `_bus.SetRate`；`Pause`/`Resume` 受 `_isRunning` 门控）、`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/SamplerSet.cs` 的 `Run` |
| 加/改采样器契约 | `Interfaces/Timing/` + `Timing/TimerCore.cs` 静态构造 + `TimerCoreRegistryTests.cs` |
| 改 `Scale` 或 `DefaultTicksPerSecond` | 消费者侧的 `TimeConversion` 调用会静默改变量纲（`TimeSourceCore.cs` 里 `TimeConversion` 的 remarks）；消费点如 `TimeLine/LoopChannel.cs` 的 `PumpOnce` / `GetCachedWrappers` / `ComputeFixedWait` / `IsRecentActivity`、`TransitionSystem/Effects/Transition.cs` 的 `SeekRun` / `PositionOf` / `DelayWhilePausedAsync` |
| 改 `Advance` 的溢出守卫 | `TimeSourceContractTests.cs` / `HostTimeSourceTests.cs` |
| 让某契约注册变可选 | `CreateTimeSource` 无回退，去掉默认注册会让所有消费者在运行时抛 |
| 加/改 `PreciseTimerWait` 或调度器 | `TransitionSystem/Runtime/DispatchedFramePacer.cs`、`TimeLine/LoopChannel.cs`、`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/Timing/TimingPrecisionTests.cs`、`TimingFallbackTests.cs`、`TimerWaitBackendTests.cs`、`Src/Test/Functional/Compatibility/Shared/TimingFallbackTests.cs`；注册了等待后端的宿主实现（`VeloxDev.Core.WebAssembly` 的 `BrowserFrameDriver` / `BrowserTimerWait`） |

**测试登记契约时用私有标记契约**（`TimerCoreRegistryTests.cs` 的 `IMarkerSource` / `IMarkerSampler`），并在 `finally` 里 `Unregister`；该类已标 `[DoNotParallelize]`。直接 `RegisterTimeSource<ITimeSourceControl>(...)` 会换掉进程级 Core 默认，影响同进程其它测试。

---

## 五、死扩展点与未被调用的钩子

| 扩展点 | 当前状态 | 依据 |
|---|---|---|
| `UnregisterTimeSource` / `UnregisterTimeSampler` | 只有测试调用 | `TimerCoreRegistryTests.cs` |
| `TimeSamplerCore.ToTicks` | 只有 `CompensatingTimeSampler.Step` 用 | `CompensatingTimeSampler.Step` setter |
| 「定时器」能力（延迟触发、超时） | 不存在公开 API | `TimeSample` 刻意不带绝对位置；`TimerCore` 类注释把时间与循环分开 |
