# Threading — 扩展

> 代码：`Src/Core/VeloxDev.Core/Threading/`（契约在 `IThreadDispatcher.cs`，基类在 `ThreadDispatcherBase.cs`）。
> 各适配器的总清单与其余契约（pacer、采样器、`CreateScheduler`…）在 `memory/modules/TransitionSystem/extension.md` §三·C —— 那里是入口，本文只补线程这条轴。

---

## 一、扩展点地图

| 我要扩展… | 扩展点 | 位置 | 必须吗 |
|---|---|---|---|
| 某家「线程」怎么命名 | `ThreadFor(object) → ThreadRef` | `ThreadDispatcherBase.cs` 的 `ThreadFor`（public abstract） | 必须 |
| 「调用方在这条线程上吗」 | `IsCurrentThread(ThreadRef) → bool` | `ThreadDispatcherBase.cs` 的 `IsCurrentThread`（protected abstract） | 必须 —— 基类给不出（`ThreadRef` 是不透明句柄） |
| 怎么把动作送到那条线程 | `PostCore(target, thread, action, priority) → bool` | `ThreadDispatcherBase.cs` 的 `PostCore`（protected abstract） | 必须 |
| 更精确的「在不在 target 的线程上」 | `IsCurrentFor(target, thread)` | `ThreadDispatcherBase.cs` 的 `IsCurrentFor`（protected virtual，默认 `IsCurrentThread(thread)`） | 可选 —— 覆写它 = 决定 UI 线程上的写要不要走消息泵（`Src/Adapters/VeloxDev.WinForms/TransitionSystem/UIThreadInspector.cs` 的 `IsCurrentFor` 是树内唯一的例子） |
| 阻塞读用的优先级 | `InternalPriority` | `ThreadDispatcherBase.cs` 的 `InternalPriority`（protected virtual，默认 `default!`） | 有优先级的宿主必须覆写 |
| 「宿主还活着吗」 | `Src/Core/VeloxDev.Core/Lifetime/IApplicationState.cs`；宿主侧入口 `TransitionHostBase.IsAlive` / `Lifetime`（`Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionHostBase.cs`） | | 可选，见 `memory/modules/Lifetime/extension.md` |

**不要在适配器里实现 `IThreadDispatcher<TPriorityCore>`**：派生 `ThreadDispatcherBase<TPriorityCore>`（实用上再派生 `TransitionHostBase<TPriorityCore>`）。基类注释（`ThreadDispatcherBase.cs` 的「implemented once so no host can derive it differently from another」）写明理由；直接实现接口 = 自己重写 `PostAsync` 的「只在被接受时才等」规则（同文件 `PostAsync` 的 `if (!accepted) return false;`）与 `Run<T>` 的失败语义（同文件 `Run<T>` 的 `return default!;`）。

---

## 二、官方做法 vs 看着能编译、但错的捷径

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| `PostCore` 在拿不到句柄/队列已关时乐观返回 `true` | `PostAsync` 的消费者会等永不完成的 TCS；`Awake` 持 scheduler `_gate` 等待 ⇒ `_gate` 永不释放，该 target 之后每次动画永久排队 | `ThreadDispatcherBase.cs` 的 `PostAsync`、`TransitionScheduler.cs` 的 `PostAsync`；机制见 `architecture.md` §六.2 |
| `ThreadFor` 里为调用方造一个句柄 | 消费者被钉在没人驱动的消息泵上，且无处上报 | `IThreadDispatcher.cs` 中 `ThreadFor` 的注释「Never mint one for the caller」 |
| 把 `IsCurrentFor` 覆写成「我是 UI 线程就 true」之类的通用判断 | 判据是 target 相对的；谎报 true 会让 inline 分支在错的线程上直写 target，静默通过 | `ThreadDispatcherBase.cs` 的 `Post` 与 `RunInline`、`IThreadDispatcher.cs` 的 `IThreadAffinity` 注释「Every member is target-relative」 |
| 有优先级的宿主不覆写 `InternalPriority` | 它决定 `Run<T>` 那次阻塞读排在哪个优先级。默认 `default!`，而 Core 注释（`default(DispatcherPriority)` 是 `Inactive`）只在 WPF 的枚举上成立 —— Avalonia 的 `default` 是 `Default`（0），实测与差别见 `memory/modules/TransitionSystem/adapters/avalonia.md` §二.1 | `ThreadDispatcherBase.cs` 的 `InternalPriority` 与 `Run<T>`；`Interpolator.cs` 的 `host.Run<object?>` |
| 往 `ThreadFor` 加 `catch { return null; }` 之外的语义 | 「没有线程拥有它」已是 `ThreadRef.None` 这个答案，不是异常；返 None 的后果确定：pacer 得到 `null`、`PostCore` 该丢帧 | `ThreadRef.cs` 的 `None`；各家 `TransitionInterpreter.CreateFramePacer` 的 `TryGet<T>` 失败返回 `null` |
| 用三参 `Post(target, action, priority)` 做写路径 | 它每次自己解析线程（`ThreadDispatcherBase.Post` 的 `Post(target, ThreadFor(target), ...)`），在「答案随调用者变化」的宿主上必然解析错；写路径必须用钉好的那条 | `SamplerSet.Apply`、`TransitionScheduler.cs` 的 `host.ThreadFor(target)` |
| 以为 `Post` 的 `true` 意味着「跑完了」 | 它只意味着「入队了」。要等就得用 `PostAsync`，而 `PostAsync` 也只在真入队时才等 | `IThreadDispatcher.cs` 中 `Post` 与 `PostAsync` 的注释 |
| 把 `ThreadRef` 存起来当「UI 线程身份」跨进程/跨 circuit 复用 | 它是不透明句柄、相等即引用相等；Razor 上句柄随 circuit 变，缓存第一个就会把所有 circuit 的帧投进第一个 | `ThreadRef.cs` 的 `TryGet` 与 `Equals`；`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/TransitionSystem/TransitionRunThreadAffinityTests.cs` 的 `EachRunPostsToTheCircuitItWasStartedOn` |

`Post`/`PostAsync`/`Run` 三条路径对异常处理不同 —— `Run`/`PostAsync` 把动作异常装进完成源（`Run` 在 `GetResult` 重抛，`PostAsync` 由 `await` 重抛），`Post` 让异常落在泵它的线程上。写路径的异常已被 `SamplerSet.ApplyCore` 收口（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/SamplerSet.cs` 的 `catch (Exception)`），不要在适配器里再加一层 catch。

---

## 三、步骤清单：新接一家平台的 Threading 侧

1. **定句柄类型**：这家拿什么代表「一条线程」？`ThreadRef.From(handle)` 包起来（`ThreadRef.cs` 的 `From`）。各家现状：`Dispatcher`（WPF/Jalium/Avalonia——Avalonia 用全局 `Dispatcher.UIThread`）、`DispatcherQueue`（WinUI）、`SynchronizationContext`（WinForms/Razor）、`IDispatcher`（MAUI）。
2. **定 `ThreadFor`**：能从 target 推就推（`target is DispatcherObject`），推不出再退到应用级（`Application.Current?.Dispatcher`）。不得造句柄。
3. **定 `IsCurrentThread`**：`TryGet<T>` 出自己的类型 → 问它（`CheckAccess()` / `ThreadAccess` / `ReferenceEquals(SynchronizationContext.Current, …)`）。
4. **定 `PostCore`**：返回真实的「入队了吗」。平台没有失败信号时（`SynchronizationContext.Post` 无返回值）只能按已接受记，并在注释写明兜底是谁 —— 现成措辞见 `Src/Adapters/VeloxDev.Razor/TransitionSystem/UIThreadInspector.cs` 的 `PostCore` 注释。
5. **有优先级就覆写 `InternalPriority`**；没有优先级就把第七型参填 `NonPriority`（`NonPriority.cs`），不需要碰它。
6. **存活**：见 `memory/modules/Lifetime/extension.md`，可以先不做。
7. **pacer 必须用 `affinity.ThreadFor(target)`**，不能用平台侧等价调用另推一次 —— 两者不一致 = 每帧一次 dispatch（`Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionInterpreter.cs` 的 `CreateFramePacer` 注释「host should derive the pacer from `affinity.ThreadFor(target)`」）。`CreateFramePacer` 只拿到 `IThreadAffinity`，让这家无法悄悄拿到投递/存活。
8. 跑 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/` 里已有的宿主形状（`TestHosts.cs` 的 `ImmediateHost` 全 inline、`InlinePostHost` 永不在线程上、`DeferredHost` 入队后手动 `Pump()`）—— 覆盖「真投递」「优先级参数」「fire-and-forget 落地」。

---

## 四、联动清单

| # | 位置 | 漏了会怎样 |
|---|---|---|
| 1 | 该家 `UIThreadInspector` 的 `ThreadFor`/`IsCurrentThread`/`PostCore` | 编译不过（抽象成员） |
| 2 | 有优先级时覆写 `InternalPriority` | 编译过、跑得像好的 —— 只在拿不到 target 那条线程时，`Run<T>` 那次读的排队档位不对 |
| 3 | **第七型参 `TPriorityCore` 各处必须一致**：该家 `UIThreadInspector` 的基类型参、`TransitionScheduler`、`Transition`、`Interpolator.CreateScheduler` 里的 `is ITransitionEffect<TPriorityCore>` | `CreateScheduler` 那处写错 ⇒ 主题切换静默降级为瞬切（`Src/Adapters/VeloxDev.MAUI/TransitionSystem/Interpolator.cs` 的 `is ITransitionEffect<NonPriority>` 是正确形状） |
| 4 | `memory/modules/TransitionSystem/adapters/<平台>.md` 记一条本家在存活/线程归属上的差异 | 下一家接平台的人照抄错的默认（`adapters/avalonia.md` §三.1 的比对本就是为这个存在的） |
| 5 | 若该家 `IsAlive`/`PostCore` 是「乐观恒真」：`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/` 里补一条宿主形状，覆盖「关停后投递会怎样」 | 该类缺陷验收套件看不见（单 circuit/单线程跑不出来） |

---

## 五、树内没有验证过的路径

- **三参 `Post(target, action, priority)` 零调用者**（`Src/`、`Examples/`、`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/`）。它是接口上的便利面，没有测试或 demo 走过它。
- **`IThreadAffinity.IsCurrent` 只有一个消费者**：WinForms 的 `Src/Adapters/VeloxDev.WinForms/TransitionSystem/TransitionInterpreter.cs` 的 `CreateFramePacer`。其余各家里「`IsCurrent` 的实现对不对」没有测试压力。
- **`IThreadDispatcher` 在树内只有 `ThreadDispatcherBase` 实现**；测试宿主全部派生自它（`TestHosts.cs` 的 `ImmediateHost` / `InlinePostHost` / `DeferredHost`，以及 `DeferredInspector`、`OffThreadInspector`、`CircuitHost`、`RefusingHost` 等）。覆写 `Run<T>` 把读改 inline 的有 `DeferredHost`、`DeferredInspector`、`OffThreadInspector` 与 `TransitionSchedulerPrepareTests` 的宿主。
