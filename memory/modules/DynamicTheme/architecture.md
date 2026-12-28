# DynamicTheme — 架构

> 代码：`Src/Core/VeloxDev.Core/DynamicTheme/`，契约在 `Src/Core/VeloxDev.Core/Interfaces/DynamicTheme/`（`ITheme.cs` / `IThemeObject.cs` / `IThemeValueConverter.cs`）。
> 生成器：`Src/Generators/VeloxDev.Core.Generator/Theme.cs`。**下文不带路径的 `Theme.cs` 指这一个**；本模块目录下的运行期文件是 `Dark.cs` / `Light.cs` / `ThemeCache.cs` / `ThemeConfigAttribute.cs` / `ThemeManager.cs`。
> 平台侧：各家的 `ThemeValueConverters.cs`（Avalonia 在 `Src/Adapters/VeloxDev.Avalonia/DynamicTheme/`，其余在 `TransitionSystem/`；Jalium 不接主题）。

---

## 一、这个模块是什么，不解决什么

**是什么。** 把「对象上的若干属性 × 每个主题各一套值」声明出来（生成器读 `[ThemeConfig<...>]` 写进一张静态表），切换主题时把每个属性的当前值动画到新主题的值。动画本身不在本模块，全部委派给 TransitionSystem（§三）。

**它自己只做三件事**：① 建表（生成器 + `ThemeCache`）；② 起一场「无 `Transition<T>` 的」动画（`RunSwitch`）；③ 记账（`Current`、活动表、运行期覆盖）。

**不解决什么：**

| 不在模块内 | 实际归谁 |
|---|---|
| 主题是什么 | 空标记类型。Core 只提供 `Dark.cs` / `Light.cs` 两个空类，`ITheme` 是空接口；主题身份就是 `Type` 对象本身，可自定义 |
| 属性变更通知 | 不产生。`UpdatePropertyToCurrentTheme` 用 `propertyInfo.SetValue` 写值，绕过 setter 语义（含 `[VeloxProperty]` 生成的通知） |
| 字符串/画刷怎么变成值 | `IThemeValueConverter`，实现全在适配器（各家 `ThemeValueConverters.cs`；Avalonia 在 `DynamicTheme/`，其余在 `TransitionSystem/`；Jalium 不接）。Core 不带转换器。可声明类型有界：平台原生类型构造 + 资源查找 + 可插值的自定义类型；各家都用显式转换表，不用 `TypeDescriptor` |
| 动画采样、缓动、帧、时间轴 | TransitionSystem。本模块用 `TransitionSchedulerCore.Track/Execute/Untrack`、`TransitionRun`、`StateCore`、`TransitionProperty` |
| 什么时候能动 | 各适配器的 `Interpolator.CreateScheduler`：判定在适配器，不在本模块 |
| 反播/暂停/速率额外控制面 | 不新增。整场共用一条时间轴，`Pause`/`Resume`/`SetRate` 对整场生效；`Seek` 只重锚该 target 的 run（`Transition.SeekRun` 写 `run.PassAnchor`），`Exit` 只取消该 target 的 run（`ThemeManager.Transition` remarks） |
| 无采样器属性的动画 | 做不到。降级为收尾跳变（§三） |
| 线程归属 | Core 不解决。`ThemeManager` 直接调 `scheduler.Execute`，编组由适配器 scheduler 负责 |

**与 TransitionSystem 的关系**：本模块是 TransitionSystem 的第二个入口。契约与手工驱动范本见 `memory/modules/TransitionSystem/architecture.md` §三·入口 B 与 `extension.md`。

---

## 二、数据面：两级缓存与登记表

| | 静态表（默认值） | 活动表（运行期覆盖） |
|---|---|---|
| 类 | `ThemeCache._staticCache`，按 `Type` 键 | `ThemeCache._activeCache`，`ConditionalWeakTable<IThemeObject, InstanceCache>`，按实例键 |
| 谁写 | 生成器 `InitializeTheme` → `ThemeCache.RegisterType` | 生成器 `SetThemeValue<T>` → `cache.Overrides[...]`；`RestoreThemeValue<T>` 移除 override |
| 谁删 | 无删除路径（`RegisterType` 幂等，`_staticCache.ContainsKey` 守卫） | 没有移除活动项的方法；实例被 GC 后 CWT 项随之消失 |
| 谁读 | `GetStaticForType` / `TryGetDefaultValue` | `GetOrCreateActiveEntry` / `TryGetActiveEntry` |

`_staticCache` 的读写（`IsTypeRegistered`、`RegisterType`、`CollectStaticForType`、`TryGetDefaultValue`）走 `ThemeCache._lock`；`_activeCache` 是 `ConditionalWeakTable`，`InstanceCache.Overrides` 是普通字典，不在这把锁内。`ThemeManager` 另有 `_act_cache` 作为**登记标记**，`activeThemes` 存弱引用；`ThemeManager.Register` 只写这两个，覆盖内容读 `ThemeCache` 活动表。

**键的形状是三层：`propertyName → PropertyInfo → themeType → value`。**

- 读按名字、写按 `PropertyInfo`：`PrepareSamplers` 用 `propEntry.Key`（名字）查活动表，用 `propertyInfo` 读值。
- 每个 `propertyName` 底下的 `Dictionary<PropertyInfo, ...>` 只有一条（`ThemeCache.CollectStaticForType` 构造单条）；`PrepareSamplers` 的 `Keys.First()` 与生成器的 `FirstOrDefault(kvp.Value.Keys)` 都是取那一条。
- `PropertyInfo` 是字典键，生成器两处都写 `typeof(X).GetProperty(nameof(P))`（`Theme.cs` 的 `Transform` 与 `SetThemeValue` 生成体），依赖 BCL 的元数据等值语义。

**`GetStaticForType` 每次都新建合并字典并复制最内层 `Values`**（`ThemeCache.CollectStaticForType` / `GetStaticForType`）；继承顺序是基类在前、派生在后，**整条属性名覆盖**：派生类声明同名属性时替换基类那一条（含整个 `Values` 字典），不合并主题集合。

**`ThemeManager.Unregister` 不清静态表**：它删自己的 `_act_cache` 项与 `activeThemes` 弱引用；`ThemeCache._activeCache` 无需按实例删。

---

## 三、一次切换的完整流向

入口：`Transition(Type, effect)`（带动画，`ThemeManager.Transition`；`Transition<T>(effect)` 转发）与 `Jump(Type)`（瞬时，`ThemeManager.Jump`；`Jump<T>()` 转发）。

```
Transition(themeType, effect)          async void
  ├ themeType == Current 或不是 ITheme → Debug.WriteLine("...jumping to current theme.") 后 return
  ├ generation = BeginSwitch()          // ++_switchGeneration；取走并 CancelRuns 在途 runs
  ├ 清 activeThemes 死引用；取活目标 actives
  ├ 逐目标 ExecuteThemeChanging(Current, themeType)
  ├ landed = await RunSwitch(actives, themeType, effect, generation)
  │    └ 抛异常 → Debug.WriteLine 后 return（不执行 ExecuteThemeChanged）
  └ landed == false → return（不执行 ExecuteThemeChanged）
    landed == true  → 逐目标 ExecuteThemeChanged(Current, themeType)
```

`RunSwitch`：

1. `groups = PrepareSamplers(actives, themeType)`；`interpolator = _interpolator`。
2. `interpolator is null || groups.Count == 0` → `return ApplyImmediately(groups, themeType)`（退化，不是错误）。
3. 逐组 `interpolator.CreateScheduler(group.Target, effect)`；任一返回 `null` 或抛异常 → `ApplyImmediately(groups, themeType)`（整场瞬切）。
4. 查一次 `Volatile.Read(ref _switchGeneration) != generation` → 返回 `false`（调度器解析期间被新一代作废）。
5. `timeline = TimerCore.CreateTimeSource<ITimeSourceControl>()`；逐组：`WriteStartValues(group)` → `new TransitionRun(timeline)` → `scheduler.Track(run)` → 记入 runs（`BuildState(group)` 只放终点）。
6. `TryPublishSwitch(generation, runs)`：在 `_switchGate` 内确认世代后把 `_activeSwitch = runs`；失败则 `Dispose` 各 run 并返回 `false`。
7. 逐 run `scheduler.Execute(interpolator, state, effect, run.Cts)`；`await Task.WhenAll(tasks)`，异常置 `faulted = true` 并 `Debug.WriteLine`。
8. `finally`：逐 run `scheduler.Untrack(run)`；`lock (_switchGate)` 内若 `ReferenceEquals(_activeSwitch, runs)` 则置 `null`。
9. `stopped = faulted || runs.Any(WasCancelled)`；先逐 run `Dispose()`；`stopped` 则返回 `false`。
10. `ApplyHeldValues(groups)`；`Current = themeType`；返回 `true`。

`WasCancelled` 把已释放的 `Cts` 也判为停止（读已释放源会抛 `ObjectDisposedException`）。`CancelRuns` 对每个 run 先 `Cts.Cancel()`（吞 `ObjectDisposedException`），再 `Timeline.Wake()`：暂停中的循环停在 gate 上，gate 不知道 token，必须顶醒才能看见取消。

**几条规则：**

- **所有 scheduler 先解析齐，再启动任何一个**（`RunSwitch` 注释）：只让部分目标动、部分瞬切比整场都不动更糟；该判断只取决于平台与 effect。
- **`WriteStartValues` 在调度器执行之前**（`RunSwitch` 注释）：`PrepareSamplers` 先按 `StartModel` 取起点，`WriteStartValues` 把它写回目标，随后 `InterpolatorCore.Prepare` 才能从目标读到同一起点，默认 `Cache` 档才成立。
- **`Track` 早于 `Execute`**（`RunSwitch` 注释）：`Execute` 靠 `run.Cts` 在 scheduler 活跃表里找回 run；找回失败会让采样集合拿一条没人控制得住的私有时间轴。
- **共用一条时间轴**：所有目标锚在同一 `ITimeSourceControl` 上，`Pause`/`Resume`/`SetRate` 作用于全部目标；`Seek` / `Exit` 是 per-run 的。
- **`stopped` 时提前返回**：不推进 `Current`、不发 `ExecuteThemeChanged`；被取消那场属性值停在半路，`Current` 仍是旧主题；下一次切换的起点由 `WriteStartValues` / `Reflect` 重新取。

**无采样器属性走收尾跳变**：`PrepareSamplers` 用 `InterpolatorCore.TryGetInterpolator(propertyType, out _)` 判一次 `hasSampler`（只看属性类型）；无采样器属性在 `Prepare` 时被跳过（保持旧值），`ApplyHeldValues` 在落地那一场直接写终值；被取消那场不补写。

**`Jump` 与 `Transition` 的差别**：`Jump` 校验、`BeginSwitch()`、滤 activeThemes、`ExecuteThemeChanging`，然后直接 `ApplyImmediately(PrepareSamplers(...), themeType)`，再 `ExecuteThemeChanged`。`Jump` 不依赖 `SetPlatformInterpolator`，不受平台 `ITransitionEffect<TPriority>` 类型约束。

---

## 四、`Current` 的所有权

`Current`（`ThemeManager.Current`，默认 `typeof(Dark)`，`internal set`）是全局主题状态。公开写入口是 `ThemeManager.SetCurrent<T>()`；内部写者是 `ApplyImmediately`（退化、`Jump`、`groups.Count == 0`）与 `RunSwitch`（整场到达终点之后）。后两者都在值全部落地之后写。

读 `Current` 的地方：`PrepareSamplers` 的 `StartModel.Cache` 分支（取起点）、生成器的 `UpdatePropertyToCurrentTheme`、`InitializeTheme`。

**`InitializeTheme()` 是同步且不带动画的**（`Theme.cs` 生成）：懒注册 `ThemeCache.RegisterType` → `base.InitializeTheme()`（基类实现 `IThemeObject` 时）→ `ThemeManager.Register(this)` → 对静态表按 `Current` 逐属性 `pi.SetValue`（try/catch 吞异常）。新对象构造后立刻带上当前主题值，与是否有平台 interpolator 无关；必须在构造/`InitializeComponent` 之后调。

---

## 五、不变量

1. **`Track` 早于 `Execute`**（`RunSwitch` 的 `scheduler.Track(run)` 在 `Execute` 前）。
2. **整场一条时间轴**（`RunSwitch` 的 `TimerCore.CreateTimeSource<ITimeSourceControl>()`）。
3. **`Track` ↔ `Untrack` 成对且在 `finally`**；`_activeSwitch` 用 `_switchGate` 锁 + `ReferenceEquals` 清空，不覆盖后来那一场发布的值。
4. **`EndValue is null` 表示「这个主题不管这个属性」**，`BuildState`、`ApplyHeldValues`、`ApplyImmediately` 都跳过它。
5. **`StartValue` / `EndValue` 都是原值，不归一化**；归一化交给 `Prepare`（`TransitionEntry` 注释）。
6. **`StateCore` 只放终点**（`BuildState`）；起点由 `Prepare` 从目标读回。
7. **`BuildState` 复用 entry 自己的 `TransitionProperty.FromProperty(propertyInfo)`**。
8. **静态表只增长**：`RegisterType` 幂等；`activeThemes` 靠 `Unregister` 或入口处死引用清理收缩（`Transition` / `Jump` 开头）。
9. **`RunSwitch` 要么整场动、要么整场瞬切**，没有部分目标动这一档。
10. **异常不逃逸**：`Transition` 是 `async void`，`RunSwitch` 异常被吞成 `Debug.WriteLine`；各 stage 的逐项异常同样 `try/catch + Debug.WriteLine`。
11. **切换世代**：`BeginSwitch` 在 `_switchGate` 内 `++_switchGeneration` 并取走 `_activeSwitch`；`RunSwitch` 在调度器解析后与 `TryPublishSwitch` 处各查一次世代。`ThemeTransitionTests.ASecondSwitch_SupersedesOneStillResolvingItsScheduler` 固化。
12. **`ThemeCache.GetStaticForType` 返回脱离副本**：最内层 `Values` 字典被复制，调用方改不到进程级缓存（`ThemeCacheIsolationTests.GetStaticForType_ReturnsADetachedCopyOfTheSharedValues`）。

---

## 六、入口：我要改 X，先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 一次切换怎么推进（计划、世代、时间轴、Track/Execute、收尾） | `ThemeManager.cs` 的 `RunSwitch`、`BeginSwitch`、`TryPublishSwitch` |
| 起点怎么取（`StartModel` 两档） | 同上 `PrepareSamplers` 的 `switch (StartModel)` |
| 「哪些属性参与一场切换」 | 同上 `PrepareSamplers`——由目标的 `GetStaticThemeCache()` / `GetActiveThemeCache()` 决定 |
| 声明语法形状（arity 上限、converter） | `Src/Core/VeloxDev.Core/DynamicTheme/ThemeConfigAttribute.cs`（arity 3..8） |
| 生成的 `IThemeObject` 实现 | `Src/Generators/VeloxDev.Core.Generator/Theme.cs`（`InitializeTheme`、`SetThemeValue`、`UpdatePropertyToCurrentTheme`、`GetStaticThemeCache`） |
| 字符串/画刷解析 | 各家的 `ThemeValueConverters.cs` |
| 平台画不画得出来 | 该家 `Interpolator.CreateScheduler`；契约与各家差异见 `memory/modules/TransitionSystem/architecture.md` 与 `memory/modules/TransitionSystem/adapters/` 下对应平台文件 |
| 谁调了 `SetPlatformInterpolator` | Examples 的主题 demo 与 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/DynamicTheme/ThemeTransitionTests.cs` |
| 缓存的两级与键形状 | `ThemeCache.cs`（`_staticCache`、`_activeCache`、`CollectStaticForType`） |

---

## 七、陷阱（带依据）

1. **`StartModel.Reflect` 时活动表不参与起点**：`Reflect` 分支只有 `propertyInfo.GetValue(target)`（`PrepareSamplers` 的 `case StartModel.Reflect`）。`SetThemeValue` 覆盖只在 `Cache` 模式被优先读取（`case StartModel.Cache`）。
2. **转换器不是单例**：生成器把 `Activator.CreateInstance(typeof(…))` 内联进每个属性、每个主题的转换表达式（`Theme.cs` 的 `convertExpr`）；每个属性在 `InitializeTheme` 的懒注册守卫内新建一次实例。
3. **`Theme.cs` 的 `converterKey` 赋值后未再引用**（注释 `only placeholder—converter created inline`）。
4. **7 个主题声明得出来、用不了**：Core 提供 arity 8 的 `ThemeConfigAttribute<TConverter, TTheme1..TTheme7>`（`ThemeConfigAttribute.cs`），但 `Theme.cs` 只注册 arity `` `3 ``–`` `7 `` 的 `ForAttributeWithMetadataName` 提供器（五个 `classWith*Params`）。arity 8 的类不进生成管线，`IThemeObject` 实现不生成。`Examples/Theme/WPF Trimmed/Demo/MainWindow.xaml.cs` 的注释写「at most one Converter plus seven Themes」，以代码为准：实际上限 1 个 converter + 6 个主题。
5. **`RegisterType` 幂等**：`InitializeTheme` 的懒注册以 `ThemeCache.IsTypeRegistered` 为守卫；同一类型再次 `InitializeTheme` 不重写静态表，热重载不刷新静态表。
6. **`CollectStaticForType` 是整条名字覆盖，不是合并**（`ThemeCache.CollectStaticForType`）：派生类声明与基类同名属性时，基类那条的 `Values` 被整个替换；派生类要追加主题只能把该属性全部主题重写一遍。
7. **`activeThemes` 的清理只在入口**（`Transition`、`Jump`、`Unregister`）；`RunSwitch` 内部不过滤 null（入口已过滤），`PrepareSamplers` 的 `target == null` 分支在正常路径到不了。
8. **`Validate` 失败只 `Debug.WriteLine`**（"Invalid theme type, jumping to current theme."），既不是 Jump 也不抛异常；传非 `ITheme` 类型就是静默无操作。
9. **`landed == false` 时 `ExecuteThemeChanged` 不发，但 `ExecuteThemeChanging` 已发过**：取消场景只有成对回调的前半。`OnThemeChanging` / `OnThemeChanged` 实现按「可能只有 changing」处理。
10. **异步 `Transition` 的世代与发布同锁**：`BeginSwitch` 与 `TryPublishSwitch` 都走 `_switchGate`；调度器解析期间的旧切换在发布前退出。`Compensated` 缓存副本由 `ThemeCacheIsolationTests` 覆盖。
