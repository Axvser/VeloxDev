# WeakTypes — 扩展

> 契约/行为的代码事实在 `architecture.md`。代码：`Src/Core/VeloxDev.Core/WeakTypes/`，测试 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/WeakTypes/`。

---

## 一、先选容器：四条判据

| 你的问题 | 用 | 别用 |
|---|---|---|
| 长期存活的发布者 + 大量短命订阅者 | `WeakDelegate<TDelegate>` —— 但先读 §二·1，它保证不了订阅者可回收 | 普通 `event`（强引用链钉住订阅者） |
| FIFO 处理临时工作项，希望死项自己消失 | `WeakQueue<T>` | `Queue<T>`（钉住项） |
| LIFO 撤销栈，不希望栈钉住项 | `WeakStack<T>` | `Stack<T>` |
| 「每个目标一份附加数据」，目标死了数据跟着走 | `WeakCache<TTargetKey,TCacheKey>`（键弱、值随键活） | `Dictionary<TKey,TValue>`、`ConditionalWeakTable`（后者不可枚举） |

`WeakCache` 与 `ConditionalWeakTable` 的差别在可枚举：`WeakCache` 用 `_targets` 索引换来 `ForeachCache`，代价是索引自己也要清扫（两条清扫路径，见 `architecture.md` §三）。要枚举就用它，不要枚举就直接用 BCL 的 CWT。

---

## 二、官方做法 vs 看着能编译、但是错的捷径

### 1. 「让订阅者可回收」：官方是退订，不是靠类型名

- **官方**：订阅者自己持有一个 delegate 变量，用完 `RemoveHandler(handler)`。类型 remarks 明说：`a subscriber that needs to be collectable keeps its own reference to the delegate and unsubscribes`（`WeakDelegate` 的类 remarks）。
- **错的捷径 A**：以为 `WeakDelegate` 这个名字就意味着"订户随时会被回收"。组合委托是 `volatile` 强字段（`WeakDelegate._combinedDelegate` 与 `RebuildCache` 里的 `Delegate.Combine`），handler 一旦被拼进去就不可回收；测试 `WeakDelegateTests.ASubscriptionKeepsItsHandlerAliveLikeAnOrdinaryEvent` 断言的正是订阅保活。
- **错的捷径 B**：用 `AddHandler(handler, CanUpdateCache: false)` 当"永久可回收开关"。重建一次就失效 —— `RebuildCache` 只区分活/死，不记得当初怎么加的；任何 `CanUpdateCache:true` 的加删、缓存为 null 的 `GetInvocationList()`、`Clone()` 都会把它拼进强缓存。

### 2. 事件挂在哪个实例上，决定订阅者会不会被钉住

`static readonly` 的 owner + 长活订阅者 = 泄漏照旧（强缓存钉住 handler，owner 又永不释放）。官方是每个视图/每次调用一个 owner 实例：`Src/Core/VeloxDev.Core/TransitionSystem/Effects/TransitionEffect.cs` 的 `WeakDelegate` 事件全是实例字段；`skills/veloxdev-create-animation/references/practices/segments-and-effects.md` 写明 `Attach an instance handler to a declaration built per view`。测试里的反例：`WeakDelegateTests` 的 `Holder` 是 `static readonly`，`ASubscriptionKeepsItsHandlerAliveLikeAnOrdinaryEvent` 的保活断言靠它成立。

### 3. 迭代拿的是快照，写入不会被挡住

`WeakQueue`/`WeakStack.GetEnumerator` 在锁内抓存活项快照、锁外 `yield`：遍历中 `Enqueue`/`Push`/`Clear` 不会抛，也不会影响本轮结果；要看到新项得重新枚举（`WeakQueueTests.Enumerator_DoesNotHoldTheLockAcrossYield`、`WeakStackTests` 同名测试）。

`WeakCache.ForeachCache` 同样在锁外回调快照，回调内可以读写本缓存；不要改成锁内回调 —— 那会让回调等待另一线程写入时死锁（`WeakCacheTests.ForeachCache_CallbackWaitingOnAnotherThreadWrite_DoesNotDeadlock`）。

### 4. 清扫阈值不对外

`WeakCache._perceptionThreshold` 是 `private`，按清理后存活数自适应重算（`AddOrUpdate` / `GetNextCleanupThreshold`）。想改初始阈值就改字段初值；不要为此把它公开 —— 外部写入不受 `_lock` 保护，且会在下一次清理后被覆盖。

### 5. 别指望"确定性地回收"

任何容器都没有"已死"通知、没有回调、没有事件。要在确定时刻腾空间，只能显式 `Remove`（`WeakCache.Remove`）/`Clear`（`WeakQueue.Clear`）/`TrimExcess`；清扫只在读取时发生（见 `architecture.md` §一末）。

---

## 三、新增一个容器（`WeakX<T>`）的步骤与联动清单

这些文件是同一套骨架，照抄最近的一个（`WeakQueue.cs` 或 `WeakStack.cs`）：

| 步骤 | 具体做什么 | 参照 |
|---|---|---|
| 1 | `sealed class WeakX<T> : IEnumerable<T> where T : class`，字段 = 强容器（队列/栈/字典）+ `object _lock` | `WeakQueue` 的字段声明 |
| 2 | `Count`：先锁外读底层 `Count == 0` 快速返回，非空时进锁 `Prune()` 再返回；`IsEmpty => Count == 0` | `WeakQueue.Count` |
| 3 | 单条写入对 null 抛 `ArgumentNullException`；批量写入跳过 null 并返回实际入队数 | `WeakQueue.Enqueue` / `EnqueueRange` |
| 4 | 读侧 `TryX(out T?)` 用 `while` 排空死条目，空了返回 false + `null` | `WeakQueue.TryDequeue` / `TryPeek` |
| 5 | `Prune()`：过滤存活 → `Clear()` → 保序装回（栈要记得 `Reverse`，让先传入的项在栈顶） | `WeakQueue.Prune`、`WeakStack.Prune` |
| 6 | `TrimExcess()` = `Prune()` + 底层 `TrimExcess()`；`GetEnumerator()` 锁内 `Prune()` 并抓快照，锁外 `yield return` | `WeakQueue.TrimExcess` / `GetEnumerator` |

**联动清单（漏一处通常不报错，只是少一个能力）**：

1. `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/WeakTypes/` 加 `WeakXTests.cs` —— 别在测试里断言回收（字符串会被驻留），要断言就自己在 helper 方法里造对象 + `Release` 且不挂调试器（见 `architecture.md` §二）。
2. 本模块记忆：`architecture.md` §一/§二的表。
3. 不必动各适配器、`Src/Generators/`、`Src/Templates/` —— 本模块是纯 `System.*` 的。

---

## 四、"把 `WeakDelegate` 换成普通 `event`"要动哪几处

同一文件里四处必须成套改：

| 位置 | 内容 |
|---|---|
| `Src/Core/VeloxDev.Core/TransitionSystem/Effects/TransitionEffect.cs` 的 `_awaked`…`_error` 字段 | 一组 `WeakDelegate` 字段：多数是 `WeakDelegate<EventHandler<TransitionEventArgs>>`，另有带载荷的泛型 `Warn`/`Error`（`<EventHandler<TransitionEventArgs<WarnStage, string>>>`、`<…<ErrorStage, Exception>>>`） |
| `Awaked`…`Error` 事件访问器 | 各对 `add => _x.AddHandler(value); remove => _x.RemoveHandler(value);` |
| `InvokeAwake`…`InvokeError` | 各走 `_x.GetInvocationList()?.Invoke(sender, e)` |
| `Clone()` | `TransitionEffectCore` 与 `TransitionEffectCore<TPriorityCore>.Clone()` 里各 `_x.Clone()` |

`TransitionEffectCore<TPriorityCore>.Clone()` 是 `new`（非 virtual）且返回 `ITransitionEffect<TPriorityCore>`；改它属于 `memory/modules/TransitionSystem/`。
