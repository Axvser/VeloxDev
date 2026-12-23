# Lifetime — 架构

> 代码：`Src/Core/VeloxDev.Core/Lifetime/`，一个文件：`IApplicationState.cs`（命名空间 `VeloxDev.Lifetime`）。
> 消费者是 TransitionSystem 的宿主接缝：`Src/Core/VeloxDev.Core/Interfaces/TransitionSystem/ITransitionHost.cs` 把它与 `Src/Core/VeloxDev.Core/Threading/IThreadDispatcher.cs` 合成一个接口；实现通过 `Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionHostBase.cs` 拿到它。
> 七家平台在这条轴上的差异在 `memory/modules/TransitionSystem/adapters/<平台>.md`（总表在 `adapters/avalonia.md` §三.1）。

---

## 一、这个模块是什么，不解决什么

**是什么。** 一个 bool 的读/写分离：宿主往里报「我还活着」，消费者问它。这个 bool 的作用地点只有动画还能不能写值。

**不解决什么：**

| 你以为在这里 | 实际在哪 |
|---|---|
| 「宿主死了」怎么被观察到 | 各家 `Src/Adapters/VeloxDev.<GUI>/TransitionSystem/UIThreadInspector.cs`；本模块只提供存这个结论的地方 |
| 宿主死了要不要结束动画 | 不是这里，也不是任何地方。见 §三 |
| 通知机制（事件/回调） | 不存在。接口只有一个 getter（`IApplicationState.IsAlive`），消费者只能轮询 |
| 「线程还能用吗」 | `Src/Core/VeloxDev.Core/Threading/IThreadDispatcher.cs` 的 `Post` 返回值（关停后投递被拒是那条轴的报告方式）。两条轴各报各的 |

---

## 二、流向

| 角色 | 位置 |
|---|---|
| 谁持有 | `TransitionHostBase<TPriorityCore>.Lifetime`（`protected`，`Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionHostBase.cs`）—— 每家适配器的宿主都持有一份；但六家从不把它变成 false：MAUI/WinForms/Razor 覆写了 `IsAlive`（连读都不经过它），WPF/Jalium/Avalonia 走它的默认读路径却从不写。只有 WinUI 真的写 |
| 默认怎么读 | `TransitionHostBase.IsAlive => Lifetime.IsAlive`（`virtual`） |
| 谁读（消费者） | `SamplerSet.CanSetValue() => _host.IsAlive`（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/SamplerSet.cs`） |
| 读到之后 | `SamplerSet.Apply` 排队之前与 `SamplerSet.ApplyCore` 逐条属性写之前各拦一次 |
| 谁写 | `ApplicationState.SetAlive(bool)` —— 树内调用点只有 `Src/Adapters/VeloxDev.WinUI/TransitionSystem/UIThreadInspector.cs` 的 `PostCore` |
| 还有谁引用 `IApplicationState` | 定义（`IApplicationState.cs`）、合成（`ITransitionHost.cs`）、默认实现（`TransitionHostBase.cs` 的 `Lifetime` / `IsAlive`）、读（`SamplerSet.CanSetValue`） |

整个模块的消费者集合 = 一个 bool 喂给一处 `CanSetValue()`。

---

## 三、语义边界

1. **初值是「活着」**（`ApplicationState._isAlive = true`）。不接线就恒为 alive，且没有任何地方会因「声明了却从不写」报错。
2. **它是 hint，不是真相**（`IApplicationState.IsAlive` 的注释：「a hint, never a reason to throw」）。`IsAlive == false` 不要求抛异常，也不结束动画。
3. **`CanSetValue() == false` 的精确后果**：帧不入队（`SamplerSet.Apply` 直接 return）＋ 已排队的帧落地后也不写（`SamplerSet.ApplyCore` 在 `foreach` 里面逐条检查）＋ 循环本身照跑 —— `Update`/`LateUpdate`/`Completed` 继续触发，时间照走，直到有人 `Exit`。表现为动画还在跑但一个值都写不出去。
4. **刻意双向**（`ApplicationState.SetAlive` 的 remarks）：`SetAlive(false)` 之后还能 `SetAlive(true)`。WinUI 的信号来自单次 `TryEnqueue` 的返回值，单向会把一次瞬时拒绝变成永久判死且无日志。
5. **`IsAlive` 会被每帧每属性读一次**：`SamplerSet.ApplyCore` 的检查在 `foreach (var entry in _entries)` 内。实现必须廉价且不得抛；MAUI 的 `IsAlive` 读 `Application.Current?.Windows?.Count > 0`，并用 16 ms 缓存（`AliveCacheMilliseconds = 16`）；同一文件的 try/catch 在 `ApplicationDispatcher`（应用存在但 dispatcher 未建）而不在 `IsAlive`。
6. **只有一个实现**：`ApplicationState`（`sealed`），全树没有别的 `IApplicationState` 实现；没有哪家适配器自己实现接口，都通过 `TransitionHostBase` 拿到。

---

## 四、七家怎么满足这条轴

| 满足方式 | 家 | 代码锚点 |
|---|---|---|
| 覆写 `IsAlive`（能问就问） | MAUI / WinForms / Razor | `Src/Adapters/VeloxDev.MAUI/TransitionSystem/UIThreadInspector.cs` 的 `IsAlive`（窗口数 + 16 ms 缓存）；`Src/Adapters/VeloxDev.WinForms/TransitionSystem/UIThreadInspector.cs` 的 `_isAppAlive`（初值 `true`，只在捕获成功那支挂 `ApplicationExit`）；`Src/Adapters/VeloxDev.Razor/TransitionSystem/UIThreadInspector.cs` 的 `_isAppRunning`（靠外部调 `NotifyShutdown()`） |
| 报进 `Lifetime.SetAlive`（能观测就报） | WinUI | `Src/Adapters/VeloxDev.WinUI/TransitionSystem/UIThreadInspector.cs` 的 `PostCore`：`accepted = queue.TryEnqueue(priority, …)` 后 `Lifetime.SetAlive(accepted)`，双向 |
| 不覆写，在 `PostCore` 里问平台并丢弃 | WPF / Jalium | `Src/Adapters/VeloxDev.WPF/TransitionSystem/UIThreadInspector.cs`、`Src/Adapters/VeloxDev.Jalium/TransitionSystem/UIThreadInspector.cs` 的 `dispatcher.HasShutdownStarted` ⇒ 返 `false` |
| 一个存活信号都没有 | Avalonia | `Src/Adapters/VeloxDev.Avalonia/TransitionSystem/UIThreadInspector.cs` 既无 `HasShutdownStarted` 也无 `IsAlive` 覆写 ⇒ 基类默认恒 `true`（这家 `Dispatcher` 只有 `ShutdownStarted`/`ShutdownFinished` 事件、没有可查询属性，见 `memory/modules/TransitionSystem/adapters/avalonia.md` §三.1） |

只有上表前两行能让 `CanSetValue()` 变 false。WPF/Jalium 的 `IsAlive` 永远为 true，它们的存活只走 Threading 那条轴（`Post` 返 false → `SamplerSet.Apply` 报一次 `Warn(WarnStage.Dropped, …)`）。各家理由与代价见 `memory/modules/TransitionSystem/adapters/<平台>.md`。
