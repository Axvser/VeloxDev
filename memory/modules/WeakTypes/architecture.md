# WeakTypes — 架构

> 代码：`Src/Core/VeloxDev.Core/WeakTypes/`（命名空间 `VeloxDev.WeakTypes`）。
> 测试：`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/WeakTypes/`。
> 无平台轴：这些文件只 `using System.*`，不引用 GUI，没有 `adapters/`。
> 公开文档站点不在本仓库（`Docs/` 被 `.gitignore` 排除）。

---

## 一、这些容器弱化了什么（以及没弱化什么）

它们都**不是**「内容随手就能被回收」的容器 —— 每个的「弱」只落在一侧，另一侧照旧是强引用。这张表是本模块的主轴：

| 容器 | 弱的是 | 强引用/被谁钉住 | 谁清扫、什么时候 | 生产消费者 |
|---|---|---|---|---|
| `WeakDelegate<TDelegate>` | 只有账本 `List<WeakReference<Delegate>>`（`WeakDelegate._handlers`） | `_combinedDelegate`（`volatile`）把组合出来的每个 handler 都钉住；它由 `Delegate.Combine` 拼成（`WeakDelegate.RebuildCache`） | 只在 `RebuildCache()` 里，即 `AddHandler`/`RemoveHandler` 且 `CanUpdateCache:true`、缓存为 null 时的 `GetInvocationList()`、`Clone()` | `Src/Core/VeloxDev.Core/TransitionSystem/Effects/TransitionEffect.cs` 的 `_awaked`…`_error` 事件字段 |
| `WeakCache<TTargetKey,TCacheKey>` | 键：`ConditionalWeakTable<TTargetKey,Entry>`（`WeakCache._caches`） | 值装在私有 `Entry` 里由 CWT 保活至键死；`Entry.Target` 是登记进 `_targets`（`HashSet<WeakReference<TTargetKey>>`）的同一个弱引用，`_targets` 才是 `ForeachCache` 实际遍历的东西 | 两处：`ForeachCache` 每次调用都全清；`AddOrUpdate` 插入**新键**时按计数器阈值定期清 | 无 |
| `WeakQueue<T>` | 值：`Queue<WeakReference<T>>`（`WeakQueue._references`） | 无强引用侧 | 访问即清扫（`Count`/`TryDequeue`/`TryPeek`/`TrimExcess`/`GetEnumerator`） | 无 |
| `WeakStack<T>` | 值：`Stack<WeakReference<T>>`（`WeakStack._references`） | 无强引用侧 | 同上（`TryPop` 代替 `TryDequeue`） | 无 |

清扫是"事后清尸"：每条路径都在读取时顺便删掉已死的条目。

`WeakCache` 的第二个索引：`ForeachCache` 遍历 `_targets` 而非 CWT —— `ConditionalWeakTable` 在 `netstandard2.0` 上不可枚举，而 `Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` 的 `TargetFrameworks` 含 `netstandard2.0`。

---

## 二、谁在用它，测试覆盖到哪

`WeakCache`/`WeakQueue`/`WeakStack` 在仓内没有生产构造点；`VeloxDev.WeakTypes` 只被 `Src/Core/VeloxDev.Core/TransitionSystem/Effects/TransitionEffect.cs` 与测试文件引用。`WeakDelegate` 的生产消费者只有该文件的 `_awaked`…`_error` 字段及 `Awaked`…`Error` 访问器、`InvokeAwake`…`InvokeError`、`Clone()`。四者以 public API 随 `VeloxDev.Core` 包发布，删改是破坏性变更。

测试只覆盖保活方向：Queue/Stack/Cache 测试一律用 `string` 字面量或 `GC.KeepAlive` 保活的对象；`WeakDelegateTests.ASubscriptionKeepsItsHandlerAliveLikeAnOrdinaryEvent` 断言 `GC.Collect()` 后 `weak.IsAlive` 仍为 true。性能断言只有 `WeakDelegateTests.InvokingNoneOrOneDoesNotAllocate` 要求 `GetInvocationList()?.Invoke()` 前后 `GC.GetAllocatedBytesForCurrentThread()` 相等（`WeakDelegate.Invoke(object?[])` 走 `DynamicInvoke` 会自己分配，掩盖测量）。验证真回收要在 helper 方法里造对象、`Release` 后静默 GC，且不挂调试器（调试器延长对象寿命，回收不可复现）。

---

## 三、清扫触发，逐个说到成员

### `WeakDelegate` —— 清扫与"重建"是同一次操作

`CleanupCollectedHandlers()` 只被 `RebuildCache()` 调用。于是：

- `AddHandler`/`RemoveHandler` 的 `CanUpdateCache` 默认 true → 立刻重建 → 立刻清扫；
- `GetInvocationList()` 只在 `_combinedDelegate == null` 时进锁重建 → 缓存非空时它一次也不清扫；
- `Clone()` 逐个取活 handler 塞进新对象（`CanUpdateCache: false`），最后 `value._combinedDelegate = value.GetInvocationList();` 补上缓存。

`CanUpdateCache: false` 只延迟重建：handler 照样进弱账本；此后任何一次重建都会把它拼进强缓存，从此固定在强缓存里，不可回收（见 `extension.md`）。

### `WeakCache` —— 计数阈值 + 每次遍历全清

```
AddOrUpdate（仅新键）: if (_counter > _perceptionThreshold) { _targets.RemoveWhere(dead); _counter = 0; _perceptionThreshold = GetNextCleanupThreshold(_targets.Count); }   // AddOrUpdate
GetNextCleanupThreshold: (count == 0 ? 4 : count * 2) * 0.9 取整   // GetNextCleanupThreshold
```

- 初值 `_perceptionThreshold = 4`，`private`，只在锁内读写。
- 已存在的键再 `AddOrUpdate` 只替换 `Entry.Value` 就返回：不计数、不触发清扫。
- 阈值按清理后的存活数重算，`* 0.9` 是整数截断：`_targets.Count == 20` 时下一次阈值是 `36`。
- `ForeachCache` 每次调用都 `RemoveWhere` 死键，但不重置 `_counter` 也不改 `_perceptionThreshold` —— 两条清理路径的账本不共享。

### `WeakQueue` / `WeakStack` —— 访问即清扫，`Prune()` 是 O(n) 重建

`Prune()`（`WeakQueue.Prune`、`WeakStack.Prune`）把存活项 `Where(...).ToList()` 后 `Clear()` 再逐个装回去，每次触发都分配一次 List。触发点：

| 成员 | 行为 |
|---|---|
| `Count` | 先锁外读 `_references.Count == 0` 快速返回 0，非空时进锁 `Prune()` 再返回 |
| `TryDequeue`/`TryPop`、`TryPeek` | 用 `while` 循环把队首/栈顶的死条目逐个丢弃直到碰到活的，不是整体 Prune |
| `TrimExcess` | `Prune()` + `_references.TrimExcess()` |
| `GetEnumerator` | 锁内 `Prune()` 并抓存活项快照，锁外 `yield return` |

`WeakStack.PushRange` 先反转入参（`items.Reverse()`），让先传入的项在栈顶（`PushRange([a,b])` 后栈顶为 `a`）；`Prune` 里的 `activeReferences.Reverse()` 让重建后栈序不变。

---

## 四、线程安全边界

| 成员 | 锁 | 锁外读 | 备注 |
|---|---|---|---|
| `WeakDelegate.GetInvocationList()` | 命中缓存时完全不进锁 | `_combinedDelegate`（`volatile`） | 无锁快路径，`InvokeXxx` 每帧走这里 |
| `WeakDelegate` 其余成员 | 单把 `_lock` | 无 | `Clone()` 在自己的锁内调用新对象的 `GetInvocationList()`，两把不同的锁 |
| `WeakQueue.Count` | 有 | `_references.Count`（非 volatile） | 快速路径把"空"判为 0；"非空"进锁重算，只会多做一次 Prune |
| `WeakQueue`/`WeakStack` 其余成员 | 单把 `_lock` | 无 | 锁外写前校验只有 `Enqueue`/`Push` 的 null 检查 |
| `WeakCache.TryGetCache` | 不进锁 | `_caches`（CWT 自身线程安全）、`Entry.Value`（`Volatile.Read`） | 与 `AddOrUpdate` 的 `Volatile.Write` 配对 |
| `WeakCache` 其余成员 | 单把 `_lock` | 无 | `ForeachCache` 只在锁内拍快照，回调在锁外执行 |

**迭代是快照，不抛也不挡写入。** `WeakQueue`/`WeakStack.GetEnumerator` 在锁内 `Prune()` 并把存活项拷进 `List<T>`，`yield` 在锁外；迭代中 `Enqueue`/`Push`/`Clear` 不会抛，也不会改变本轮结果（`WeakQueueTests.Enumerator_DoesNotHoldTheLockAcrossYield`、`WeakStackTests.Enumerator_DoesNotHoldTheLockAcrossYield`）。

`WeakCache.ForeachCache` 同样先在锁内把存活项拷进 `List<KeyValuePair<,>>` 快照，再在锁外逐个回调；回调里读写本缓存、或等待另一线程读写，都不会抛也不会死锁（`WeakCacheTests.ForeachCache_CallbackWaitingOnAnotherThreadWrite_DoesNotDeadlock` / `TryGetCache_WhileForeachCallbackRuns_IsNotBlocked`）。回调拿到的是快照时刻的值。

---

## 五、反直觉（带依据）

1. **`WeakDelegate` 的名字只描述账本，不描述行为。** 类 remarks 写明 `Handlers are kept alive`：`effect.Update += (_,_) => …` 造出的委托没有别的引用，真弱存会静默失效。弱列表只在重建时丢弃此前已被回收的 handler；可回收订阅者要自己持有 delegate 并 `RemoveHandler`。
2. **`RemoveHandler` 删掉所有匹配项，不是第一个**：倒序扫描且删除后不 break（`WeakDelegate.RemoveHandler` 的循环）。
3. **`AddHandler(null)` 静默返回**（`WeakDelegate.AddHandler` 的 null 检查），但 `WeakQueue.Enqueue(null)` / `WeakStack.Push(null)` 抛 `ArgumentNullException`。
4. **批量版容忍 null，单条版不容忍**：`EnqueueRange`/`PushRange` 跳过 null，只把实际入队的个数当返回值（`WeakQueue.EnqueueRange`）—— 传入 3 个含 1 个 null 返回 2。
5. **`WeakCache.AddOrUpdate` 对已存在的键只原地替换值**（`Volatile.Write(ref existing.Value, cache)` 后 return），不重建条目。`_targets` 是 `HashSet`，无序，`ForeachCache` 顺序不保证等于插入顺序。更新与删除 O(1)：靠 `Entry.Target` 反查 `_targets`；行为依据：n=32000 时更新与删除均在 2 ms 内（单次测量，Release，net10.0；基准程序不在仓内，不可复核）。
6. **`Invoke(object?[])` 走 `DynamicInvoke`，自身会分配**（`WeakDelegate.Invoke`）。签名已知时用 `GetInvocationList()?.Invoke(sender, e)`；`TransitionEffect.cs` 的 `InvokeAwake`…`InvokeError` 就是这种写法。
7. **四个容器都是 `sealed`**，内部字段直接 `new()`：没有可替换的锁、比较器或 GC 钩子。
8. **`TCacheKey` 上的 `DynamicallyAccessedMembers` 不是对调用方的真实要求**（`WeakCache` 的类型参数声明，包在 `#if NET` 里）：`ConditionalWeakTable<TKey,TValue>` 的 `TValue` 带 `PublicParameterlessConstructor` 标注（服务于未被本类型调用的 `GetOrCreateValue()`）；未标注的泛型形参会让裁剪分析器报 IL2091。具体类型不查构造器。`#if NET` 必需：属性在 `netstandard2.0` / `net461` 上不存在，而本文件全档编译。

---

## 六、我要改 X，先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 事件订阅的可见性/顺序/是否保活 | `WeakDelegate.AddHandler` / `RemoveHandler`（加删）、`RebuildCache` / `CleanupCollectedHandlers`（重建与拼装顺序） |
| 每帧调用路径的开销 | `WeakDelegate.GetInvocationList`（无锁快路径）、`WeakDelegate.Invoke`（会分配的 `Invoke`） |
| 缓存/队列/栈的清扫时机与频率 | `WeakCache.AddOrUpdate` / `GetNextCleanupThreshold`（阈值触发）、`WeakQueue.Prune`（访问即清扫） |
| 过渡动画的事件 | `Src/Core/VeloxDev.Core/TransitionSystem/Effects/TransitionEffect.cs` 的 `_awaked`…`_error` 字段、`Awaked`…`Error` 访问器、`InvokeAwake`…`InvokeError`、`Clone()` |
