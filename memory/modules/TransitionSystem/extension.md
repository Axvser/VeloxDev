# TransitionSystem — 扩展

> 代码：`Src/Core/VeloxDev.Core/TransitionSystem/`，契约在 `Src/Core/VeloxDev.Core/Interfaces/TransitionSystem/`，
> 时钟在 `Src/Core/VeloxDev.Core/Timing/`，编组在 `Src/Core/VeloxDev.Core/Threading/`。
> 七家平台实现在 `Src/Adapters/VeloxDev.<GUI>/TransitionSystem/`。

---

## 一、扩展点地图

| 我要扩展… | 扩展点 | 具体成员 / 位置 |
|---|---|---|
| 让某个类型可以动画 | `ISampler` | `Src/Core/VeloxDev.Core/Interfaces/TransitionSystem/ISampler.cs` 的 `ISampler` + `InterpolatorCore.RegisterInterpolator`（`TransitionSystem/Sampling/Interpolator.cs`） |
| 让一个**值类型**整体动画（不写新采样器） | `ISampleable` | `Interfaces/TransitionSystem/ISampleable.cs` 的 `ISampleable`；由 `StructAssembler.Create` 在 `Sampling/Interpolator.cs` 的 `InterpolatorCore.Prepare` 里装配 |
| 让全员 `double` 的 `ISampleable` 走不装箱通路 | `IDoubleSampleable` | `Interfaces/TransitionSystem/IDoubleSampleable.cs` 的 `IDoubleSampleable`（`DoubleMemberCount` + `WriteDoubleFrame`）；`Sampling/StructAssembler.cs` 的 `StructAssemblerSampler` 在成员全为 `double` 时走 typed lane |
| 只给某条路径换采样器（不动全局注册表） | `State.SetInterpolator` | `TransitionSystem/State/State.cs` 的 `StateCore.SetInterpolator`；`Prepare` 里 override 优先于注册表（`Sampling/Interpolator.cs` 的 `InterpolatorCore.Prepare`） |
| 缓动曲线 | `IEaseCalculator` | `Interfaces/TransitionSystem/IEaseCalculator.cs` 的 `IEaseCalculator`（`double Ease(double t)`）+ `TransitionSystem/Effects/Eases.cs` 的静态成员 + `TransitionEffect.Ease` |
| 帧的等待方式（宿主定时器/中央帧循环） | `TransitionInterpreterCore.CreateFramePacer` | `TransitionSystem/Runtime/TransitionInterpreter.cs` 的 `CreateFramePacer` + `FramePacerCore` 的 `Arm`/`Disarm`（`TransitionSystem/Runtime/FramePacerCore.cs`） + `HostFramePacer`（`TransitionSystem/Runtime/HostFramePacer.cs`） |
| 平台渲染帧源（供动画与 Tick 共用） | `ITickFrameDriver` + 各家 `*HostFrameDriver` | `Src/Core/VeloxDev.Core/Interfaces/Tick/ITickFrameDriver.cs`；`Src/Adapters/VeloxDev.<GUI>/TransitionSystem/<平台>HostFrameDriver.cs`；公开驱动可直接交给 `TickManager.SetFrameDriver` |
| 帧唤醒的兜底路径（不用 pacer） | `TransitionInterpreterCore.ArmNextFrame` | `Runtime/TransitionInterpreter.cs` 的 `ArmNextFrame` |
| 线程归属 / 编组 / 存活 | `TransitionHostBase<TPriorityCore>` | `TransitionSystem/Runtime/TransitionHostBase.cs`；成员见 §三·C |
| 平台接缝：给一个只有 `object` 的 target 找到 scheduler | `InterpolatorCore.CreateScheduler` | `Sampling/Interpolator.cs` 的 `InterpolatorCore.CreateScheduler` |
| 时钟（宿主拥有时间） | `TimerCore.RegisterTimeSource<TContract>` | `Timing/TimerCore.cs` 的 `RegisterTimeSource`；`TimeSourceCore` 的 protected 构造（`Timing/TimeSourceCore.cs`） + `SetHostFeeding` |
| 链式动词（`Then`/`Await`/`Repeat`/…） | `StateSnapshotCore.Core*` + `TransitionCoreEx` | `TransitionSystem/State/StateSnapshot.cs` 的 `StateSnapshotCore` 里那组 `internal abstract Core*` 成员、`TransitionSystem/Effects/TransitionEx.cs` 的 `TransitionCoreEx` |
| 效果事件 | 一组 `WeakDelegate` 事件（无载荷的 `EventHandler<TransitionEventArgs>` + 带载荷泛型 `Warn`/`Error`） | `Effects/TransitionEffect.cs` 里那些 `WeakDelegate` 字段；参数 `TransitionSystem/Events/TransitionEventArgs.cs` 的 `TransitionEventArgs` 与 `Events/TransitionEventArgs{TStage,TValue}.cs` 的 `TransitionEventArgs<TStage, TValue>` |
| 索引实参的求值时机 | `PathIndex.Frozen<T>` | `TransitionSystem/Binding/PathIndex.cs` 的 `Frozen<T>`；身份在 `Binding/PathSegment.cs` 的 `identity`（`frozen|{key}` / `live|{key}`） |
| 新平台适配器 | 见 §三·C | 要写的类 + 联动清单 §四 |

**本模块的枚举**：`RotationDirection`（跨 Core 与适配器都被消费，详见 §4.6）、`WarnStage` 与 `ErrorStage`（效果 `Warn`/`Error` 事件的 stage，定义在 `Interfaces/TransitionSystem/Enums/`）。stage 只能取枚举成员，写一个不存在的 stage 名**编译不过**；新增一个 stage = 给对应枚举加一个成员（`Interfaces/TransitionSystem/Enums/WarnStage.cs` / `Interfaces/TransitionSystem/Enums/ErrorStage.cs`）并在某个 `diagnostics.Warn/Error` 调用点用它（调用点逐个列在 `memory/modules/TimeLine/architecture.md` §二）。联动见 §4.7。

---

## 二、官方做法 vs 看着能编译、但错的捷径

### 1. `ISampler` 注册与实现

**官方**：采样器是**无状态单例**；每动画的临时值只能放在 `ref object? working` 里，由采样器在第一个中间帧惰性创建、之后复用。

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 把「本次动画」的状态放进采样器字段 | 注册表是**进程级**的（`ConcurrentDictionary<Type, ISampler>`，`Sampling/Interpolator.cs` 的 `Interpolators`），同一个实例服务所有 target、所有动画，直接串台 | `ISampler.cs` 的 `InsertFrame` 文档明写「per-animation reusable scratch」 |
| `InsertFrame` 里就地改 `start`/`end`（例如拿 start 当 scratch） | 它们与快照**共享**，改了污染快照，下一次迭代/另一个目标读到被改过的端点 | `ISampler.cs` 的 `ISampler` 类型注释明写（「never mutate the `start` / `end`」） |
| `t <= 0` / `t >= 1` 返回 scratch，而不是调用方给的 start/end 本身 | 嵌套路径（`((TranslateTransform)x.RenderTransform).X`）依赖端点声明时的**运行时类型**，scratch 会把类型换掉 | `skills/veloxdev-create-animation/references/practices/control-and-samplers.md`「When the product feeds a nested path…」 |
| 只注册具体类型，却希望基类型属性也走它 | 查找**只向上走**：精确 → 基类由近及远 → 接口按名字序。注册 `SolidColorBrush` 不会命中 `LinearGradientBrush`；**声明类型本身就是抽象基类**时更彻底 —— 一条键都没有，引用类型路径在 `Execute` 被 `RejectUnsampleablePaths` 拒绝（直接驱动 `Prepare` 时 `Unsampled` 跳过该属性）。WPF 的 `UIElement.Effect` DP 声明成 `Effect`，所以注册 `typeof(Effect)`（见 `adapters/wpf.md` 坑 5） | `Sampling/Interpolator.cs` 的 `TryGetInterpolator`、`Effects/Transition.cs` 的 `RejectUnsampleablePaths`、`Sampling/Interpolator.cs` 的 `Prepare` 里 `sampler == null` 分支 |
| 注册了基类型却只处理具体类型 | 注册 `Brush` 就承诺处理整个家族，梯度也会进来；注册 `Effect` 后，兜底分支必须如实交出端点（凭空造一个 `DropShadowEffect` 顶替会让 `BlurEffect` 被静默画成阴影） | `skills/veloxdev-create-animation/references/practices/adapter.md` §4「A more general registration must handle the whole family」、`Src/Adapters/VeloxDev.WPF/TransitionSystem/Samplers/DropShadowEffectSampler.cs` 的 `InsertFrame`（非 `DropShadowEffect` 端点走 `t >= 0.5d ? end : start`） |
| 用 `UnregisterInterpolator` 做「临时替换，用完恢复」 | 安装是 **last-writer-wins 的原子 AddOrUpdate**（`Sampling/Interpolator.cs` 的 `RegisterInterpolator`），并发下先后顺序不由你定，恢复可能盖掉别人的注册 | `Sampling/Interpolator.cs` 的 `RegisterInterpolator` |
| 在 `Prepare` 之后才注册，以为能生效 | 采样器**每个 property 每趟动画只解析一次**，且在首趟的 `Prepare` 里 | `Sampling/Interpolator.cs` 的 `InterpolatorCore.Prepare` |

### 2. `ISampleable`（值类型整体动画）

**官方**：`readonly struct` + `GetAnimatableMembers()` 用 `TransitionProperty.ReadableMembers<T>(...)` 声明 + `CreateFrameValue` 按同一顺序在**构造函数**里重建（零反射）。全员 `double` 的 struct 可再实现 `IDoubleSampleable`（`DoubleMemberCount` 与成员个数一致 + `WriteDoubleFrame` 经 `property.WriteTyped` 写回），走不装箱的 typed lane；不实现或数量/类型不符时退回装箱路径（`Sampling/StructAssembler.cs` 的 `StructAssemblerSampler`）。

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 用 `Members<T>(...)` 而不是 `ReadableMembers<T>(...)` | `Members<T>` **要求成员可写**，值类型的只读属性会抛；`ReadableMembers<T>` 不要求 | `Binding/TransitionProperty.cs` 的 `Members<TSource>`（要求 `CanWrite`） / `ReadableMembers<TSource>`（只要求 `CanRead`） |
| 以为引用类型也能走这条路 | 引用类型**不**装配；整个对象路径必须逐成员表达或注册专用 `ISampler` | `ISampleable.cs` 的 remarks、`Binding/TransitionPathUnsampleableException.cs` 的 remarks（「A reference type is never assembled from its members」） |
| 成员里有一个没有采样器的类型 | `StructAssembler.Create` 返回 null，整个属性**静默跳过**（只报一次 `Warn(WarnStage.Unsampled, …)`），不抛 | `Sampling/StructAssembler.cs` 的 `StructAssembler.Create` 里成员采样器查找、`Sampling/Interpolator.cs` 的 `Prepare` 里 `sampler == null` 分支 |
| 想给**成员**配自定义插座（`State.SetInterpolator`） | 装配器解析成员**只查注册表**，不查 per-path override —— 成员的自定义插座无效 | `Sampling/StructAssembler.cs` 的 `StructAssembler.Create`（只调 `InterpolatorCore.TryGetInterpolator`） |
| `CreateFrameValue` 顺序与 `GetAnimatableMembers` 不一致 | 值会装到别的成员上，且**不报错** | `ISampleable.cs` 的 `CreateFrameValue` 文档（顺序是契约） |
| 让 `GetAnimatableMembers()` 返回空 | 同样静默跳过 | `Sampling/StructAssembler.cs` 的 `StructAssembler.Create`（`members.Count == 0`） |
| 实现 `IDoubleSampleable` 但 `DoubleMemberCount` / 成员类型与 `GetAnimatableMembers` 不符 | 退回装箱路径，功能不变但没有 typed lane；`WriteDoubleFrame` 也不会被调用 | `Sampling/StructAssembler.cs` 的 `StructAssemblerSampler` 构造函数（`_typed` 校验） |

### 2b. 值类型没有采样器时：`RejectUnsampleablePaths` **不会拦住你**

**官方**：让一个值类型可动画，只有两条路 —— 注册一个 `ISampler`，或让这个 struct 实现 `ISampleable`。**两条都不走时，这条路径是静默失效的**，不是编译错误、不是异常。

`RejectUnsampleablePaths`（`Effects/Transition.cs`）只拒绝**引用类型**：`if (property.PropertyType.IsValueType) continue;`。它豁免值类型的理由是 `ISampleable` 那条路 —— 但那条路只有 `ISampleable` 的实现者走得通。于是**「是值类型」但「既没注册采样器、又没实现 `ISampleable`」的类型从这道门底下漏了过去**，落到 `Prepare` 的 `sampler == null` 分支：`Warn(WarnStage.Unsampled, …)` + `continue`（`Sampling/Interpolator.cs` 的 `InterpolatorCore.Prepare` 里 `sampler == null` 分支）。

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 用 `Property(x => x.SomeDecimal, 1.5m)` 期望它动起来 | **六家的 `decimal` 重载都是空头支票**：全仓库没有任何 `DecimalSampler`，Core 也不注册 `decimal`（`Sampling/Interpolator.cs` 的静态构造）⇒ 该属性每趟只报一次 `Warn(WarnStage.Unsampled, …)` 然后被跳过，**什么都不动**。`decimal` 是值类型，所以连声明期的 `TransitionPathUnsampleableException` 都不会抛 | `Sampling/Interpolator.cs` 的 `Prepare`（`sampler == null` 分支）、`Effects/Transition.cs` 的 `RejectUnsampleablePaths`；`decimal` 重载位置：六家 `Src/Adapters/VeloxDev.<GUI>/TransitionSystem/Transition.cs` 的 `Property(Expression<Func<T, decimal>>, …)`（**Jalium 没有 `decimal` 重载**，在它那里是编译错误） |
| 以为「用了平台自带的值类型就没问题」 | 平台类型同样受这条支配：Avalonia 有 `Avalonia.Rect` / `Avalonia.Vector` 却没注册，于是这两个类型的属性动画一律静默跳过（WPF/WinUI/MAUI 三家都注册了 `Rect`，所以这是 Avalonia 的缺口而非平台限制） | `Src/Adapters/VeloxDev.Avalonia/TransitionSystem/Interpolator.cs` 的静态构造；见 `adapters/avalonia.md` |
| 想靠「值类型成员可写」绕过去 | 值类型的中间态是**装箱副本**，逐成员写回不到原属性 —— 这正是 `StructAssembler` 要用 `CaptureProperty` 假路径收集成员的原因（`Sampling/StructAssembler.cs` 的 `CaptureProperty`）。没实现 `ISampleable` 就没有这个装配器可用 | `Sampling/StructAssembler.cs` 的 `CaptureProperty` |

**样本的判据是「这条路径动了没有」，不是「有没有报错」** —— 排查「某条路径不生效」时，先确认它的类型在不在该家 `Interpolator` 静态构造的注册表里。各家适配器自带的采样器只补该框架自有（或 Core 未注册）的类型，Core 的静态构造已覆盖基元、`System.Drawing` 几何/颜色与 `System.Numerics` 向量/四元数（`Sampling/Interpolator.cs` 的静态构造）。

### 3. `CreateScheduler`（平台接缝）

**官方**：`effect is ITransitionEffect<MyPriority> ? (TransitionSchedulerCore)TransitionSchedulerCore<Host, Interpreter, MyPriority>.FindOrCreate(target) : null`。

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 直接 `new TransitionSchedulerCore<...>()` | **编译通过、动画正常跑、永远不可控**：只有 `FindOrCreate` 会把它登记到 target 名下，而登记正是 `Transition.Pause`/`Seek`/`Exit` 查找的依据 | `Sampling/Interpolator.cs` 的 `CreateScheduler` remarks 明写；`Runtime/TransitionScheduler.cs` 的 `FindOrCreate` |
| 不按 effect 类型做判断，无脑返回一个 scheduler | 拿到一个跑起来**画不出任何东西**的 scheduler（scheduler 自己开头就会做同一个 cast 并静默 return） | `Sampling/Interpolator.cs` 的 `CreateScheduler` remarks、`Runtime/TransitionScheduler.cs` 的 `Execute`（`effect is not ITransitionEffect<TPriorityCore>` 就 return） |
| 干脆不写 `CreateScheduler`（基类默认返回 null） | 主题切换**仍然发生，但是瞬时的，什么都不记录** —— 与缺一个采样器同样的静默降级 | `Sampling/Interpolator.cs` 的 `InterpolatorCore.CreateScheduler`；`ThemeManager.cs` 的 `RunSwitch` 里的 `ApplyImmediately` 回退 |

### 4. 覆写 `InterpolatorCore.Prepare`

**官方**：必须**调用基类**。

- 捷径：覆写 `Prepare` 却不调 base → **冻结索引静默失效**：未绑定的属性自己也会解析实参，行为在含 `PathIndex.Frozen<T>` 的属性出现之前完全一样（`Binding/TransitionProperty.cs` 的 `BindTo` remarks 明写）。
- 观察所得（不是注释说明的有意行为）：`Prepare` 里自己 new 的 `TransitionDiagnostics` **没有传 run**（`Sampling/Interpolator.cs` 的 `Prepare` 里 `new TransitionDiagnostics(effect, target)`），而 `TransitionDiagnostics.Raise` 只在 `run is not null` 时才把 `args.Handled` 落到 run 上（`Runtime/TransitionDiagnostics.cs` 的 `Raise`）。所以**逐属性的 `Warn(WarnStage.Unsampled/WarnStage.Unreadable, …)` 里置 `Handled` 不会终止动画**；调度器创建的那份传了 `newInterpreter.Args`，其 `Awake`/`Prepare`/`Dropped` 事件里置 `Handled` 会落到 `Args`，而 `ExecuteCore` 在 `Prepare` 之后读 `Args.Handled`。想在 `Prepare` 阶段否决，走调度器那条路。

### 5. 帧 pacer

**官方**：按平台可用能力二选一。

- **有渲染/组合帧事件**：写公开的 `<平台>HostFrameDriver : ITickFrameDriver`，`Attach` 缓存帧源处理器或委托并按需订阅或逐帧续订（Avalonia 用 `TopLevel.RequestAnimationFrame`），`Detach` 幂等、先清回调再退订或停止续订，UI 线程亲和与生命周期异常写进 XML 文档；`CreateFramePacer` 只在渲染宿主可用时（WPF/WinUI/Jalium 的 `IsRenderHostActive`；Avalonia 的 `AvaloniaHostFrameDriver.TryCreate` 解析到 `TopLevel`）返回 `new HostFramePacer(driver)`，否则返回 `DispatchedFramePacer`。`HostFramePacer` 在宿主帧线程同步 `Fire`，按观测到的宿主帧间隔把采样循环的绝对截止网格量化到最近的宿主帧，稳态帧零分配。公开驱动可直接交给 `TickManager.SetFrameDriver`。
- **只有 UI dispatcher 投递**：继承 `Runtime/DispatchedFramePacer.cs`，只实现 `TryPost(Action)` 把续体投回 `affinity.ThreadFor(target)` 得到的 dispatcher；共享高分辨率等待、截止点比较与过期投递过滤都在基类里。队列拒绝时续体就地放行。
- **两者都不适用**才直接继承 `FramePacerCore`：`Arm` 必须保证恰好一次 `Fire`，`Dispose` 释放宿主资源、`Disarm` 并**放行**续体。平台 `DispatcherTimer`/`DispatcherQueueTimer`/`IDispatcherTimer` 受 OS 定时器粒度限制（Windows 默认约 15.6ms，会把 60 FPS 量化到约 32/38 FPS）。

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 用 `IsRepeating = false` 的定时器 | 只 tick 一次 → **动画恒为两帧**：值冻在起点、闭式解那半仍然通过、不抛任何异常 | `skills/veloxdev-create-animation/references/practices/adapter.md` §1「The frame pacer」 |
| `Arm` 不挂定时器 / 永不 `Fire` | loop **永久停车**：无异常、无帧，宿主侧看不到任何迹象 | `Runtime/FramePacerCore.cs` 的 `FramePacerCore` remarks（「one that never invoked it would park the loop for good」） |
| 一次 `Arm` 里 `Fire` 两次 | 双采样（同一帧写两次，FPS 上限失效） | 同上 |
| 无渲染宿主时也返回 `HostFramePacer` | 驱动等不到宿主帧，loop 永久停车；headless 测试/普通对象必须退回 `DispatchedFramePacer` | 各家 `TransitionInterpreter.CreateFramePacer`、`*HostFrameDriver.IsRenderHostActive` |
| 每次 `Attach` 新建事件处理器，或 `Detach` 后不清回调 | 前者每帧一次分配，后者迟到帧进入已结束的循环；处理器按 attach 缓存、Detach 先清回调 | 各家 `*HostFrameDriver` |
| 因平台帧 API 单次请求或内部有共享分配就放弃宿主帧驱动 | Avalonia 11.1 的 `TopLevel.RequestAnimationFrame` 单次请求、每帧由 MediaContext 复用一个共享 `DispatcherOperation`；驱动缓存委托逐帧续订即可做到本方零分配，12.x 的宿主调度不捕获该帧的 `ExecutionContext` | `memory/modules/TransitionSystem/adapters/avalonia.md` §2.3 |
| 从**平台**而不是 `affinity.ThreadFor(target)` 派生等待线程 | pacer 与写路径不一致 → **每帧一次 dispatch**，正是采样路径要避免的那件事 | `Runtime/TransitionInterpreter.cs` 的 `CreateFramePacer` 里 `affinity` 参数文档 |
| 覆写 `Dispose` 不调 `base.Dispose()` | 挂着的续体被搁死（loop 停在半路）；宿主定时器资源也不释放 | `Runtime/FramePacerCore.cs` 的 `Dispose` |
| 覆写 `ArmNextFrame` 时在取消后不调用续体 | loop 永久停车；默认实现特意在已取消时**立即放行**，不等一个间隔 | `Runtime/TransitionInterpreter.cs` 的 `ArmNextFrame` |

### 6. 宿主（`TransitionHostBase` / `IThreadDispatcher`）

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| `PostCore` 在队列已消失时乐观返回 `true` | `PostAsync` **只在动作被接受时才等**完成源 → 消费者挂到进程结束 | `skills/veloxdev-create-animation/references/practices/adapter.md` §1「`PostCore` reports acceptance」、`ThreadDispatcherBase.cs` 的 `PostAsync` |
| `ThreadFor` 里为调用方**造**一个 dispatcher | 宿主契约明令不许：这会把「不知道」变成「假装知道」，让写落到错的线程 | `Threading/IThreadDispatcher.cs` 的 `ThreadFor` remarks |
| 在写路径再加一层 `catch { }` | 失败已被 `SamplerSet.ApplyCore` 收口并终止这一趟；第二层吞掉只会掩盖是哪一层看到的失败 | `skills/veloxdev-create-animation/references/practices/adapter.md` §1「Run-time exception behaviour is uniform」、`Sampling/SamplerSet.cs` 的 `ApplyCore` 里 `catch` |
| `IsCurrentThread` 用「当前线程 == 我记的那个」之外的花招 | 基类握的是不透明句柄、无法与调用线程比较，所以这是**基类无法提供**的那个谓词；默认从 target 推（任何 GUI 都成立：视图只能在 UI 线程创建） | `skills/veloxdev-create-animation/references/practices/adapter.md` §1「`IsCurrentThread` is the one predicate the base cannot supply」 |
| **有优先级的宿主不覆写 `InternalPriority`**（默认 `default!`） | `Prepare` 读起点用的是**阻塞读** `Run<T>`（`Sampling/Interpolator.cs` 的 `Prepare` 里 `host.Run<object?>`），跨线程时它按 `InternalPriority` 排队；`default(DispatcherPriority)` 是 `Inactive`，这条读要等消息泵**完全空闲**才跑 —— 表现为动画启动前的一次停顿，而读阻塞的是发起动画的那个线程 | `ThreadDispatcherBase.cs` 的 `InternalPriority` remarks、`ThreadDispatcherBase.cs` 的 `Run<T>` |

### 7. 写路径

**官方**：任何属性写入只能经 `SamplerSet.Apply`（`TransitionSystem/Sampling/SamplerSet.cs` 的 `Apply`）。

- 捷径：自己 `Post` 或直写 target → 绕过**两道** stale-frame 守卫（排队前 `Apply` 开头、落地后 `ApplyCore` 开头）与 `CanSetValue()`（宿主已死）：一个在动画被取消前就已排队的帧会覆盖 reset 的结果。
- 这条对**采样器**也成立：采样器通过 `InsertFrame` 收到的 `property` 写入，不要去拿 `property` 的 `SetValue` 之外的路径。

### 8. 时间源

**官方**：按**契约**注册 —— `TimerCore.RegisterTimeSource<ITimeSourceControl>(static () => new MySource());`

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 按**实现类型**注册 | 查找按精确契约、**无回退**：注册在别处，`CreateTimeSource` 直接抛 | `TimerCore.cs` 的 remarks（key 是 contract 类型）、`TimerCore.CreateTimeSource<TContract>` |
| 注册一个共享单例 | 一条通道暂停会暂停所有通道；每次查找本就该新建 | `TimerCore.cs` 的 remarks（每次查找新建、别注册单例） |
| 用渲染循环替换时钟 | 明令不是这个用途：帧率会变成时间权威，而采样路径建立在相反的前提上 | `TimerCore.cs` 的 remarks（不是给框架渲染循环用的） |
| 直接实现 `ITimeSourceControl` 从头写时钟 | 官方路径是继承 `TimeSourceCore` 的 protected 构造（`Timing/TimeSourceCore.cs`）只管**喂时间**，用 `SetHostFeeding` 报告是否还在喂；其余（pause/rate/seek/park）由基类负责 | `TimerCore.cs` 的 remarks（宿主拥有时间那条） |

### 9. 效果

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 给平台的 `TransitionEffect` 子类**加字段/状态** | 运行时跑的是每段 `Clone()` 出来的对象，而 `TransitionEffectCore<TPriorityCore>.Clone()` 构造的是**基类型**（且不是 `virtual`，是 `new`）→ 子类的任何额外状态**在运行体里不存在** | `Effects/TransitionEffect.cs` 的 `TransitionEffectCore<TPriorityCore>.Clone`（`new`，构造基类型）、`Effects/Transition.cs` 的 `CoreExecute` 里 `currentNode.effect.Clone()` |
| 往共享 `static readonly` 的 effect 上加 handler / 用 `.Effect(共享实例)` 直接赋值 | 运行体虽克隆，但克隆自同一个实例；声明共享 → 所有使用者共享处理器。第二个后果方向与直觉相反：`WeakDelegate` 的组合委托是 `volatile` **强**字段（`Src/Core/VeloxDev.Core/WeakTypes/WeakDelegate.cs` 的 `_combinedDelegate` 与 `RebuildCache`，类型 remarks 明说 Handlers are kept alive），在共享 owner 上订阅者不会被 GC，而是**反过来被保活**（视图/局部对象回收不掉） | `Effects/Transition.cs` 的 `CoreEffect`；`skills/veloxdev-create-animation/references/practices/segments-and-effects.md` §Frame hooks 与 `skills/veloxdev-create-animation/references/pitfalls/segments.md`「A `static readonly` declaration keeps a view alive」；`memory/modules/WeakTypes/architecture.md` §五·1 |
| 指望 `Start`/`Update`/`LateUpdate` 里置 `Args.Handled` 之外的事件也能否决 | `Handled` 只在循环的两个检查点被读：每趟开头与每帧开头 | `Runtime/TransitionInterpreter.cs` 的 `ExecuteSamplingLoopAsync` 与 `RunPassAsync` 里 `Args.Handled` 检查 |
| 在 `Awake` 之外的 stage 里做「把 target 摆成起点」 | 只有 `Awake` 在 `Prepare` **之前**、且被 `await`；`Prepare` 在那之前不得读 target | `Runtime/TransitionScheduler.cs` 的 `ExecuteCore` 里 `await host.PostAsync(… InvokeAwake …)` |

### 10. 控制面

**官方**：`Transition.Exit/Pause/Resume/SetRate/Seek`，或自己做 `scheduler.Track(run)` → `scheduler.Execute(...)` → `Untrack` → `run.Dispose()`（`ThemeManager.RunSwitch` 里 `scheduler.Track(run)` → `Execute` 那段是范本）。

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 手动 `cts.Cancel()` 而不经 `Exit` | 暂停中的循环停在时间轴的 park gate 上，它**不知道** token；必须同时 `run.Timeline.Wake()` | `Runtime/TransitionScheduler.cs` 的 `CancelDrained`（`run.Timeline.Wake()`） |
| 在 `Track`/`DrainActive` 时把 target 锁跨着动画体持有 | 在 UI 线程 `Exit` 上阻塞 dispatcher；回调重入 `Exit`/`Execute` 会死锁（`SemaphoreSlim` 不可重入） | `Runtime/TransitionScheduler.cs` 的 `GetTargetLock` remarks、`DrainActive` |
| 每段结束后 `Untrack`（而不是整条链结束） | 段间 `Await` 间隙里 `Exit` 找不到它，剩下的段照跑 | `Effects/Transition.cs` 的 `CoreExecute` `finally` 里 `coreScheduler.Untrack(run)` |
| 自己 `new TransitionRun(...)` 却不 `Track` | `Execute` 靠 `_activeRuns[cts]` 找回 run；找不回则帧集拿到一条**没人控制得住的私有时间轴** | `Sampling/SamplerSet.cs` 的 `Run` 属性、`ThemeManager.cs` 的 `RunSwitch` 里 `new TransitionRun(timeline)` + `scheduler.Track(run)` |
| 在动画出口 `run.Cts.Cancel()` | 一个 cts 可以交给好几段（`Transition` 就是这样），在出口取消会让动画在第一段后就结束 | `Runtime/TransitionInterpreter.cs` 的 `ReleaseLoopResources` remarks |

### 11. 链式动词

**官方**：`StateSnapshotCore` 加 `internal abstract CoreXxx`（`State/StateSnapshot.cs` 的 `StateSnapshotCore`）→ `TransitionCore<...>` 覆写（`Effects/Transition.cs` 的 `CoreThen`/`CoreAwaitThen`/`CoreRepeat`/`CoreInterpolator`）→ `TransitionCoreEx` 加扩展方法（`Effects/TransitionEx.cs` 的 `TransitionCoreEx`）。

- 捷径：只加扩展方法不接 Core 抽象 → 编译不过（抽象成员没有实现）。
- 捷径：只加 Core 覆写不加扩展方法 → 那个动词**根本调不到**（`Transition<T>` 上没有它）。三处都必改。
- 语义约定（照 `CoreRepeat` 写）：声明配的是**它写在其后的那个节点**（`Effects/Transition.cs` 的 `CoreRepeat`），不是链上别的段。

---

## 三、步骤清单

### A. 新增一个采样器（让某个类型可动画）

1. **写采样器类**：`ISampler` 的成员，无状态。
   - 无 GUI 依赖的类型 → `Src/Core/VeloxDev.Core/TransitionSystem/NativeSamplers/`（现有的采样器是范本）。
   - 平台类型 → `Src/Adapters/VeloxDev.<GUI>/TransitionSystem/Samplers/`。
2. **注册**：在该家的 `Interpolator` 静态构造里 `RegisterInterpolator(typeof(X), new XSampler());`
   - Core 类型 → `TransitionSystem/Sampling/Interpolator.cs` 的静态构造。
   - 平台类型 → `Src/Adapters/VeloxDev.<GUI>/TransitionSystem/Interpolator.cs` 的静态构造。
3. **声明入口**（只有 Razor 一定需要）：六家的 `Transition<T>` 有泛型 `Property<TValue>`（Avalonia、WinForms、WinUI、MAUI、WPF、Jalium 各自 `TransitionSystem/Transition.cs` 里的 `Property<TValue>`），**Razor 没有**，它是逐类型手写重载（`Src/Adapters/VeloxDev.Razor/TransitionSystem/Transition.cs` 的逐类型 `Property` 重载）——**Razor 上 Core 有采样器但没重载的类型就是声明不出来**（例如 `long`：`Sampling/Interpolator.cs` 的静态构造注册了 `LongSampler`，Razor 的重载表里没有 `long`）。在 Razor 上加一个类型必须顺手补重载。
4. **测试表**：`Src/Test/Functional/AutoTest/Samplers/` 下该家的 `<平台>Entries.cs` 加一条。
   - 端点值在这个纯数据进程里造不出来时（要真 XAML/MAUI 运行时）→ 改加进 `UnreachableSamplers.cs`，并在 `Src/Test/Functional/AutoTest/Conformance/*Conformance.cs` 里补同名条目（见 §四）。
5. **demo**：`Examples/Transition/<GUI>/Demo` 的 probe/subject 加一行。
6. **跑测试**：`SamplerCoverageTests`（`Src/Test/Functional/AutoTest/Samplers/SamplerCoverageTests.cs`）。

### B. 新增一个 `ISampleable` 值类型

1. 类型声明为 `readonly struct` 并实现 `ISampleable`（`Interfaces/TransitionSystem/ISampleable.cs` 的 `ISampleable`）。
2. `GetAnimatableMembers()` 用 `TransitionProperty.ReadableMembers<T>(...)`（**不要** `Members<T>`），顺序就是 `CreateFrameValue` 的参数顺序。
3. `CreateFrameValue(memberValues)` 用构造函数按该顺序重建（零反射）。
4. **逐个确认成员类型都已经有采样器** —— 缺一个整值静默跳过。
5. 全员 `double` 且想要不装箱时，另实现 `IDoubleSampleable`（`DoubleMemberCount` = 成员个数，`WriteDoubleFrame` 用 `property.WriteTyped` 写回）；不实现也工作，只是走装箱路径。
6. 测试 entry：`Src/Test/Functional/AutoTest/Samplers/CoreSamplerEntries.cs` 的 `SampleablePair` 是最小范本（两个成员类型不同，覆盖「每个成员走自己的采样器」）。
7. 参考实现：`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/GeometryModels/Viewport.cs`（`ISampleable` + `IDoubleSampleable`）。

### C. 新增一个平台适配器

**要写的类**（全部镜像七家现成的；放 `Src/Adapters/VeloxDev.<GUI>/TransitionSystem/`）：

| 类 | 基类 | 必须提供 |
|---|---|---|
| `UIThreadInspector` | `TransitionHostBase<TPriorityCore>` | `ThreadFor(object)`（public abstract）、`IsCurrentThread(ThreadRef)`（protected abstract）、`PostCore(object, ThreadRef, Action, TPriorityCore)`（protected abstract）；有优先级的宿主**必须**覆写 `InternalPriority`，存活用 `Lifetime` 报告或覆写 `IsAlive`（`TransitionSystem/Runtime/TransitionHostBase.cs`、`Threading/ThreadDispatcherBase.cs` 的抽象面） |
| `TransitionInterpreter` | `TransitionInterpreterCore<TEffect[, TPriorityCore]>` | 覆写 `CreateFramePacer`：有渲染帧事件时在渲染宿主激活时返回 `HostFramePacer(new <平台>HostFrameDriver(...))`，其余情况返回 `DispatchedFramePacer` 子类（`CreateFramePacer` 可选覆写） |
| `<平台>HostFrameDriver` | 实现 `ITickFrameDriver` | 公开 sealed；缓存平台帧处理器或委托（Avalonia 按驱动缓存 `Action<TimeSpan>` 并用 `TopLevel.RequestAnimationFrame` 逐帧续订）、`Detach` 幂等且先清回调；UI 线程亲和，`Attach` 在非 UI 线程、重复挂接（平台调度器可查到关闭状态时也包括关闭中）抛 `InvalidOperationException`；同时供本家 `TransitionInterpreter` 与 `TickManager.SetFrameDriver` |
| `TransitionScheduler` | `TransitionSchedulerCore<THost, TInterpreter, TPriorityCore>` | 无（构造即够） |
| `Transition<T>` / `Transition` | `TransitionCore<T, State, TransitionEffect, Interpolator, UIThreadInspector, TransitionInterpreter, TPriorityCore>`（**七型参**） | `Create()`、`Effect(...)`、逐类型或泛型 `Property(...)` |
| `TransitionEffect` | `TransitionEffectCore<TPriorityCore>` 或 `TransitionEffectCore` | 有优先级的宿主给 `Priority` 默认值；`NonPriority` 宿主可为空壳 |
| `State` | `StateCore` | 无 |
| `Interpolator` | `InterpolatorCore` | 静态构造里的采样器注册 + **`CreateScheduler` 覆写** |

**必须遵守的契约（违背即静默出问题，见 §二）：**

- `CreateScheduler` 一定要**走 `FindOrCreate`**，不要 `new`；返回 `null` 是合法答案（「这个 effect 不是我的」）。
- pacer 的等待线程必须与 `affinity.ThreadFor(target)` 一致；有渲染帧事件时优先用公开的 `*HostFrameDriver` + `HostFramePacer` 且只在渲染宿主可用时选它（Avalonia 以 `AvaloniaHostFrameDriver.TryCreate` 解析 `TopLevel`，无则退回 `DispatchedFramePacer`）；其余继承 `DispatchedFramePacer`（`TryPost` 返回队列是否接受，拒绝时基类会就地放行）；直接继承 `FramePacerCore` 时 `Arm` 必须保证恰好一次 `Fire`，`Dispose` 要 `base.Dispose()` 并释放宿主资源。
- `PostCore` 必须诚实报告是否入队。
- `ThreadFor` 不能为调用方造 dispatcher。
- 采样器一律无状态单例，端点不回写。

**`TPriorityCore` 选型**：框架有 dispatcher 优先级就用它，没有就用 `NonPriority`（`Threading/NonPriority.cs`）。当前七家：WPF/Avalonia/Jalium = `DispatcherPriority`，WinUI = `DispatcherQueuePriority`，MAUI/WinForms/Razor = `NonPriority`（各家 `TransitionSystem/TransitionScheduler.cs` 声明；`skills/veloxdev-create-animation/references/practices/adapter.md` §5 的表）。优先级出现在**两处**：`Transition<T>` 的第七个型参，与 `CreateScheduler` 里测试 effect 的那个 cast —— 第二处写错会让主题切换静默降级为瞬切。

**注册位置**：只在自己家注册采样器（`Interpolator` 静态构造）、只在自己家返回 scheduler（`CreateScheduler`）；Core 源码无需改动，联动只在测试与 demo 清单（§4.3）。平台硬限制、刻意背离与该家特有的坑写 `adapters/<平台>.md`。

### D. 新增一个时间源（宿主拥有时间：播放器循环、媒体位置、音频回调）

1. 继承 `TimeSourceCore`，用 protected 构造 `base(nowStamp, ticksPerSecond)`（`Timing/TimeSourceCore.cs` 的 protected 构造）。
2. 报告是否还在喂：`SetHostFeeding(bool)`。
3. 注册：`TimerCore.RegisterTimeSource<ITimeSourceControl>(static () => new MySource());`（`Timing/TimerCore.cs` 的 `RegisterTimeSource`）—— **按契约注册**。
4. 每次查找都要新建（每个消费者自己的 pause/rate）；不要注册单例。
5. **不要**为了框架渲染循环做这件事（`Timing/TimerCore.cs` 的 remarks「不是给框架渲染循环用的」那条）；那种「把 loop 钉在 UI 线程」的需求由 `FramePacerCore` 解决。

### E. 新增一条链式动词

三处都改，顺序即依赖顺序：

1. `State/StateSnapshot.cs` 加 `internal abstract T1 CoreXxx<...>(...)`（`State/StateSnapshot.cs` 的 `StateSnapshotCore` 里那组 `Core*` 是现有形状）。
2. `Effects/Transition.cs` 的 `TransitionCore<T,...>` 里覆写（里面有统一的三段式：类型不匹配就抛 `InvalidOperationException`）。
3. `Effects/TransitionEx.cs` 加 `public static T Xxx<T>(this T snapshot, ...)` 扩展方法 —— 泛型约束写成 `where T : StateSnapshotCore, new()`，七个平台的 `Transition<T>` 都满足。
4. 语义写进 XML 注释：**配的是它写在其后的那个节点**（照 `CoreRepeat` 的措辞，`Effects/Transition.cs`）。

### F. 自定义帧等待（不写完整 pacer）

1. 覆写 `TransitionInterpreterCore.ArmNextFrame`（`Runtime/TransitionInterpreter.cs` 的 `ArmNextFrame`）：不得阻塞调用线程，且**必须恰好调用一次续体，包括被取消时**。
2. `FrameWait` 是 `INotifyCompletion`、**刻意不是** `ICriticalNotifyCompletion`。注意它**不会**把 loop 拉回 UI 线程（还原 `SynchronizationContext` 是 `Task` 的事）——不提供 pacer 的宿主上，loop 在第一帧后就会漂到线程池线程，`Update`/`LateUpdate` 会在那里跑（`FrameWait` 的 remarks 明写）。

---

## 四、联动清单

**读法**：加一件事时，下表每一行都是一处必须同步改的地方。漏掉通常**不报错**，而是静默少一个能力（或绿灯下少验一批）。

### 4.1 加一个**平台**采样器

| # | 位置 | 漏了会怎样 |
|---|---|---|
| 1 | `Src/Adapters/VeloxDev.<GUI>/TransitionSystem/Samplers/XSampler.cs` | —— |
| 2 | 该家 `TransitionSystem/Interpolator.cs` 静态构造里的 `RegisterInterpolator` | 该类型全程不可动画，`Warn(WarnStage.Unsampled, …)` 每趟一次 |
| 3 | 该家 `TransitionSystem/Transition.cs` 的 `Property` 重载 | 只有 Razor 会漏到「声明不出来」（它逐类型手写）；六家泛型 `Property<TValue>` 自动覆盖 |
| 4 | `Src/Test/Functional/AutoTest/Samplers/<平台>Entries.cs` | `SamplerCoverageTests.EveryShippedSampler_IsAccountedFor`（`SamplerCoverageTests.cs`）**红** |
| 5 | `Src/Test/Functional/AutoTest/Samplers/AdapterSamplerEntries.cs` 的 `All` 聚合数组 | 只有新增**平台**时才要；漏了则该家整张表不进注册表 → 同 4 红 |
| 6 | 若端点值造不出来：`Src/Test/Functional/AutoTest/Samplers/UnreachableSamplers.cs` + `Src/Test/Functional/AutoTest/Conformance/<平台>Conformance.cs` | `EveryUnreachableSampler_IsCoveredByTheAcceptanceTables`（`SamplerCoverageTests.cs`）按**名字**对账，两边都漏就红；一边漏也红 |
| 7 | `Examples/Transition/<GUI>/Demo` 的 probe/subject 一行 | 无自动失败；人工验收时这个类型没有被画出来过 |

### 4.2 加一个 **Core** 采样器（无 GUI 依赖）

| # | 位置 | 漏了会怎样 |
|---|---|---|
| 1 | `TransitionSystem/NativeSamplers/XSampler.cs` | —— |
| 2 | `TransitionSystem/Sampling/Interpolator.cs` 的静态构造 | 不可动画 |
| 3 | `Src/Test/Functional/AutoTest/Samplers/CoreSamplerEntries.cs` | 同 4.1-4 红 |
| 4 | Razor 的 `Property` 重载（若该类型在 Razor 的重载表里不存在） | Razor 上声明不出来（六家不用） |

### 4.3 加一个**平台适配器**

| # | 位置 | 漏了会怎样 |
|---|---|---|
| 1 | 要写的类（§三·C 的表） | 编译不过或画不出来 |
| 2 | `Src/Test/Functional/AutoTest/Samplers/<平台>Entries.cs` | 覆盖校验少一批 |
| 3 | `Src/Test/Functional/AutoTest/Samplers/AdapterSamplerEntries.cs` 聚合 | 同上 |
| 4 | `Src/Test/Functional/AutoTest/Samplers/SamplerCoverageTests.cs` 的 `ExpectedAdapterAssemblies` | 程序集没被反射到 → 覆盖校验**在少验一批的情况下显示绿色**（该测试就是为此存在的） |
| 5 | `Src/Test/Functional/AutoTest/Samplers/VeloxDev.SamplerTest.csproj` 的引用 | 程序集根本不加载 → 同 4 |
| 6 | `Src/Test/Functional/AutoTest/Drivers/DemoCatalog.cs`（一行） | 该家的 demo 不进验收套件 |
| 7 | `Src/Test/Functional/AutoTest/Suites/PlatformSuites.cs`（一个类，负责开/关 demo） | 同上 |
| 8 | 跑不起来的采样器：`UnreachableSamplers` + `Conformance/<平台>Conformance.cs` | 见 4.1-6 |

（6/7 的操作指南在 `Src/Test/Functional/AutoTest/AGENTS.md`，见 `skills/veloxdev-create-animation/references/practices/adapter.md` 的「Verifying an adapter」小节）。

### 4.4 加一条链式动词

`State/StateSnapshot.cs` 抽象 + `Effects/Transition.cs` 覆写 + `Effects/TransitionEx.cs` 扩展方法 —— **三处，缺一处要么编译不过，要么动词调不到**。

### 4.5 加一条缓动

1. `IEaseCalculator` 实现类（`TransitionSystem/Effects/Eases.cs` 里现有的实现类是范本）。
2. `Eases` 的静态嵌套类加 `In`/`Out`/`InOut` 属性（`Effects/Eases.cs` 里 `Eases.Sine` 的形状）。
3. 注意 `Eases.Xxx.In` 这类 getter **每次访问都 new 一个**（`Effects/Eases.cs` 的 `Eases.Sine.In`）。一条缓动若内部要用另一条，**必须在类里持一个 `static readonly` 实例**而不是走 `Eases.Xxx.Out` —— 否则每帧分配一个对象，而这是采样循环的热路径（`EaseInBounce`/`EaseInOutBounce` 就是这么做的，理由写在 `EaseInBounce` 与 `EaseInOutBounce` 的 `static readonly Out` 注释里）。

### 4.6 加一个 `RotationDirection` 方向值

`RotationDirection` 跨 Core 与适配器都被消费（`Interfaces/TransitionSystem/Enums/RotationDirection.cs` 的 `RotationDirection`，`[Flags]`，作为 `Property(..., interpolationOptions)` 透传）。加一个值要同步的消费者：

| # | 位置 | 说明 |
|---|---|---|
| 1 | `Interfaces/TransitionSystem/Enums/RotationDirection.cs` | 加 `1 << n` 的位值 |
| 2 | `NativeSamplers/DoubleSampler.cs` 的 `InsertFrame` | 2-D/无轴旋转的角度取近方向 |
| 3 | `NativeSamplers/QuaternionSampler.cs` 的 `SlerpDirectional` | 3-D Slerp 的方向选择 |
| 4 | 各家的 transform/projection 采样器（WPF/Avalonia/Jalium 各家 `TransformSampler` 的 `LerpAngle`、WinUI `ProjectionSampler` 的 `LerpAngle`） | 逐轴方向 |

**没有任何地方会因为你漏了一处而报错** —— 未处理的方向会被当成 `Auto` 静默走过。

### 4.7 本模块**不需要**联动的东西（省掉无谓的搜索）

- **事件 stage 是枚举，但加一个 stage 不需要跨模块联动**：给 `WarnStage`/`ErrorStage` 加一个成员（`Interfaces/TransitionSystem/Enums/`）并在某个 `diagnostics.Warn/Error` 调用点用它即可，没有生成器、适配器、模板要同步。消费方 `switch` 该枚举时新增成员会被编译器指出（`switch` 表达式无 `default` 时 CS8509）；引擎侧没有覆盖全部成员的中央 `switch`，所以**不会有编译器提醒你「新成员没有调用点」**。
- **没有生成器**：`VeloxDev.Core.Generator` 不参与 TransitionSystem（对比 `WorkflowSystem` 有生成器联动）。
- **Core 不为新平台改任何一行**：采样器注册与 `CreateScheduler` 都在适配器侧。Core 侧要动的只有测试与 demo 清单（§4.3）。

---

## 五、死扩展点

- **`StateSnapshotCore.CoreRecordState()`（`State/StateSnapshot.cs` 的 `StateSnapshotCore.CoreRecordState`，实现于 `Effects/Transition.cs` 的 `CoreRecordState`）没有任何调用者**：`Src/`、`Examples/` 里搜不到。覆写它不会产生任何效果。
- **`TransitionSchedulerCore` 没有 `RemoveMutualScheduler`。** 判断「还在跑」要读**数组长度**，不要读 `TryGetMutualScheduler` 的 bool（互斥 scheduler 每 target 缓存到 target 被 GC；`Examples/Transition/Avalonia/Demo/Views/MainWindow.axaml.cs` 的 `NoMutualCount()`）。并发那一侧的可移除入口是 `RemoveNoMutualScheduler`（`Runtime/TransitionScheduler.cs` 的 `RemoveNoMutualScheduler`）。
