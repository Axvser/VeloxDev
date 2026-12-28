# Interfaces — 扩展

> 契约分层与归属规则在 [architecture.md](architecture.md)。
> 文件名与命名空间不同步（`Interfaces/Timing/ITimeSource.cs` 的命名空间是 `VeloxDev.Timing`），下文说「放哪个目录」都指**路径**。

---

## 一、先做三问：它该不该进 `Interfaces/`

| 问题 | 走出去 | 留在原地 |
|---|---|---|
| 1. 有几个实现方家族？ | ≥2（Core 一份 + 应用/适配器/生成器各自一份） | 只有 1 个 → 跟实现同住（如 `WorkflowSystem/CompilerEx/*/Contracts/`、`WorkflowSystem/Hosting/`） |
| 2. 它是不是某份 EventArgs / 某具体类型的附属？ | 否，可独立命名 | 是 → 与宿主同文件（如 `Src/Core/VeloxDev.Core/AI/AgentConfirmationEventArgs.cs` 的 `IAgentConfirmationNotifier`） |
| 3. 生成器会按**字符串全名**引用它吗？ | 会 → 必须放稳定路径 | 否 → 按 1、2 判断 |

三问都过再选子目录：**子目录 = 它服务的模块**（`AspectOriented`/`DynamicTheme`/`MVVM`/`Tick`/`Timing`/`TransitionSystem`/`WorkflowSystem`），不按契约种类分。新模块的契约新开子目录。

**自检**：`grep -rn "public interface" Src/Core/VeloxDev.Core/Interfaces/` 列出的契约，每条都应能指出 ≥2 个实现方家族或 ≥2 个依赖它的子系统；做不到的应在 `Interfaces/` 外（清单见 architecture.md §二）。

---

## 二、命名

| 你在造什么 | 名字形状 | 仓内实例 |
|---|---|---|
| 普通契约 | `I<名词>`，不加 `Core`/`Base`/`Abstract` | `ITheme`、`IFrameState`、`IEaseCalculator` |
| 带优先级参数的窄契约 | `I<名词><TPriorityCore>`，优先级参数固定叫 `TPriorityCore` | `ITransitionHost<TPriorityCore>`、`ITransitionEffect<TPriorityCore>`、`ITransitionScheduler<TPriorityCore>` |
| 上面的非泛型宽版 | `I<名词>Core`（`Core` 是后缀） | `ITransitionEffectCore`、`ITransitionSchedulerCore` |
| 只做继承收窄的空接口 | `I<名词>` 或 `I<名词>Core`，成员一个都不加 | `ITransitionScheduler : ITransitionSchedulerCore`（`ITransitionScheduler.cs`） |
| 约束载体（只用于 `where`） | `I<名词>`，空体 | `IAspectOriented`、`ITheme` |
| 组件 | `I<名词>Component`，继承 `IWorkflowComponent` | `I{Tree,Node,Slot,Link}Component` |
| 组件配套 helper | `I<名词>Helper` | `IWorkflowHelper`（基）与 `I{Tree,Node,Slot,Link}Helper` |
| 提供者（集合/映射） | `I<名词>Provider` | `ISlotProvider`、`IConditionalSlotProvider<TSlot>`、`ISpatialBoundsProvider` |
| 按类型键创建对象 | `I<名词>Factory` | `IComponentFactory`（`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Snapshots/DefaultComponentFactory.cs` 的 `DefaultComponentFactory`） |
| 可登记进 2PC 的外部资源 | `I<名词>Resource` | `IEnlistableResource`（`ResourceId` + `PrepareAsync`/`CommitAsync`/`RollbackAsync`） |
| 快照文档 | 不是接口：`[Archivable]` 纯数据类 | `WorkflowSnapshot` 与 `Snapshot*` 在 `Interfaces/WorkflowSystem/Snapshots/`；版本常量 `WorkflowSnapshot.CurrentVersion` |
| 平台交换契约 | `I<名词>Decorator` / `I<名词>Overlay` | `IWorkflowGridDecorator`、`IWorkflowMinimapOverlay` |
| 组合多个角色契约 | `I<名词>` 继承多个角色接口 | `IWorkflowSurface : IWorkflowSurfaceScroller, IWorkflowSurfaceNavigator, ISurfaceMetricsSource, ISurfaceViewportRestoreHost` |
| 异步通知 | `I<名词>Notifier`，与宿主 EventArgs / 独立文件 | `Src/Core/VeloxDev.Core/AI/AgentSelectionEventArgs.cs` 的 `IAgentSelectionNotifier`、`AI/IAgentToolCallNotifier.cs` 的 `IAgentToolCallNotifier` |
| 事件参数 | `<名词>EventArgs`（不带 `I`） | `FrameEventArgs`、`TransitionEventArgs` |

**反例（照抄会出事）**：

| 反例 | 为什么不照抄 |
|---|---|
| `ITransitionEffect.cs` 的 `InvokeCancled` | 拼写错（`Canceled` 事件、`InvokeCancled` 方法、`TransitionEffect` 的 `_cancled` 字段）。改名是破坏性变更；新契约不要复制这个拼写 |
| `IVeloxCommand`（`Interfaces/MVVM/IVeloxCommand.cs`） | 继承 `System.Windows.Input.ICommand`，实现方必须同时满足两边；只有「实现方本来就要实现 `ICommand`」时才这样做 |
| `ITransitionScheduler.cs` | 一个文件里三个接口（`ITransitionScheduler<TPriorityCore>` / `ITransitionScheduler` / `ITransitionSchedulerCore`）；新契约一文件一接口，按文件名找接口才可靠 |

---

## 三、形状：属性袋 / 方法 / 泛型

| 要表达 | 用 | 别用 | 仓内依据 |
|---|---|---|---|
| 一组可读（可能可写）的状态 | 属性袋（`{ get; set; }`） | 成对 `GetX()`/`SetX()` | `ITreeComponent`（画布状态、集合、连接映射） |
| 有前置条件/可能失败的数据访问 | 方法 + 返回值（`bool`、`TryX(out …)`） | 抛异常的属性 | `ITransitionProperty.SetValue(object target, object? value)` 返回 `bool` |
| 由外部触发的状态迁移 | 方法 | 可写属性 | `IWorkflowComponent.InitializeWorkflow()`/`OnPropertyChanging(string)`/`OnPropertyChanged(string)` |
| 提供方主动通知使用方 | `event …EventHandler` | 轮询属性 | `ITransitionEffectCore.Canceled`、`IVeloxCommand` 的 `CommandEventHandler` 事件 |
| 嵌套/开放配置数据 | 嵌套字典属性袋 | 强类型 DTO | `IThemeObject.GetStaticThemeCache()`/`GetActiveThemeCache()` 的三层嵌套缓存 |
| 输入输出类型已知且稳定 | 具体类型入参 | `object` | `IWorkflowGridDecorator`、`IWorkflowMinimapOverlay`（含 `RulerBand`） |
| 泛型参数 | 仅当契约要服务 N 套平台类型时加；参数按角色命名（`TPriorityCore`/`THost`/`TView`/`TItem`） | 预留「以后可能有用」 | `ITransitionEffect<TPriorityCore>`、`IViewHost<THost,TView,TItem,TPriorityCore>`、`IConditionalSlotProvider<TSlot>`、`ISpatialMap<T>` |

**跨模块取类型**：先看 architecture.md §五。`Interfaces/` 允许引用 `AI`/`MVVM`/`TimeLine`/`Threading`/`Lifetime`/`Serialization`/`TransitionSystem.Abstractions`/`CompilerEx`；其中 `ITransitionScheduler.cs` 与 `ITransitionInterpreter.cs` 引用 `Abstractions` 里的具体类（`InterpolatorCore`、`SamplerSet<TPriorityCore>`），属于既有不洁处，不要再加新的。

**Agent 可见性**：类型/成员说明放在 `Src/Core/VeloxDev.Core/Assets/VeloxDev.Core.agentcontext.xml`（`<AgentContext><Type name="…"><Text language="Chinese">…</Text></Type></AgentContext>`）或 `[AgentContext(language, text)]` 特性上，生成器编译进 `AIContextTree`。命令参数标 `[AgentCommandParameter(typeof(...))]`；无参数命令可裸标 `[AgentCommandParameter]`（`ITreeComponent.ResetVirtualLinkCommand`、`ILinkComponent.DeleteCommand`）。语义与读取规则见 `memory/modules/AI/architecture.md`。

---

## 四、要不要做 `ITimeSourceControl` 式的读写拆分

全仓只有 `ITimeSource`（读）/ `ITimeSourceControl : ITimeSource`（写）这一处拆分，理由在 `ITimeSourceControl.cs` 的 `<remarks>`。满足以下条件才拆：

| 条件 | 实况 |
|---|---|
| 同一个对象会交给不该写它的那一方 | 动画管线拿写侧（`Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionRun.cs` 的 `Timeline`）；采样器构造只收读侧 `ITimeSource`（`TimeSamplerCore` 的 `Source` 属性） |
| 写操作是少数几个、可穷举 | 写侧只有 `Pause`/`Resume`/`SetRate`/`Seek`/`Wake` |
| 拆开后只读方签名能自证意图 | `ITimeSource.cs` 的 remarks：`This is the read-only face` |

不满足就不要拆。判断口诀：有没有一个「永远不该 `Wake`/`Seek`」的接收方；没有就一个接口到底。`Control` 后缀只在 `ITimeSourceControl` 出现；滥用会让「哪个是该实现的」变成猜谜。

---

## 五、官方做法 vs 看着能编译、但错的捷径

### 1. 新增平台能力：契约进 `Interfaces/` + 七家实现，不要在 Core 写跳过回退

- **官方**：契约定义在 `Interfaces/`，七家各自实现（规模可不同，如 `ISampler` 在 Razor/WinForms 很少、XAML 四家一组）。
- **错的捷径**：按「实现类型有没有某成员」做运行期回退。`TimerCore.CreateTimeSource<TContract>()`（`Src/Core/VeloxDev.Core/Timing/TimerCore.cs`）按**精确契约类型**查注册表，查不到抛异常并提示 `RegisterTimeSource<…>(...)`，不回退到别的契约。

### 2. 平台差异：七家各写一份，不在 Core 里 `#if` 平台宏

`Interfaces/` 里的条件编译只有一处：`Interfaces/AspectOriented/IAspectOriented.cs` 的 `#if NET`，那是**框架**差异（AOP 运行期只在 `NET` 上有）。GUI 差异一律落 `Src/Adapters/<平台>/`；契约里不该出现平台枚举、`RuntimeInformation`、`#if WINDOWS`。

### 3. 契约里不写「哪些平台支持」

`IThemeValueConverter` 六家实现（Jalium 无 DynamicTheme）；`IWorkflowGridDecorator` 只有 Razor 把实现放适配器本体，其余六家在模板/demo；`IWorkflowMinimapOverlay` 七家都在适配器本体；`ViewHosting/*` 六家闭合视图管线，Razor 的 `ViewPool` 是 Blazor 原生组件。要确认某平台现状按 architecture.md §三·B 查各家目录。

### 4. 改契约名/挪命名空间 = 改字符串常量，编译器不提醒

生成器侧硬编码全名匹配：`Src/Generators/VeloxDev.Core.Generator/Theme.cs` 的 `*FullName` 常量、`AopSurface.cs`、`Writers/{TickWriter,CommandWriter,WorkflowWriter}.cs`。改名后 Core 编译通过而生成器静默产出不同结果（少属性/少接口），报错点远离病因。改名必须同时 `grep -n "<旧全名>" Src/Generators/`，并同步 §六 联动清单。

### 5. 异步成员：取消参数放最后，默认值跟接口邻居

`ITimeSource.WaitWhileStalledAsync(CancellationToken cancellationToken = default)`、`ITransitionScheduler` 两个 `Execute` 重载的 `externCts = default`、`IVeloxCommandCompletion.ExecuteAndWaitAsync(..., CancellationToken cancellationToken = default)` 给默认值；`IVeloxCommandResult.ExecuteAsync(object? parameter, CancellationToken cancellationToken)`、`INodeHelper.ReceiveAsync`/`BroadcastAsync`/`ReverseBroadcastAsync` 不给，调用方显式传。新增时照同子目录邻居，不发明第三种；不自己造 `AsyncResult` 之类的返回壳，结果接口用 `IVeloxCommandResult`/`IVeloxCommandCompletion` 那样可选附加接口。

### 6. 契约 XML 只写契约方约定

实现细节不写进接口 XML（如存储格式、某个具体实现怎么取值）。判断法：换一个实现方之后这条注释还成立吗；不成立就移到实现侧。

---

## 六、新增 / 改名 / 移动契约的联动清单

| # | 联动点 | 漏了会怎样 |
|---|---|---|
| 1 | `Src/Generators/VeloxDev.Core.Generator/` 的字符串全名与生成逻辑（`Theme.cs`、`AopSurface.cs`、`Writers/{TickWriter,CommandWriter,WorkflowWriter}.cs`） | 改名后静默不生成或生成错类型，症状远离病因 |
| 2 | 七家适配器 `Src/Adapters/<平台>/`：`TransitionSystem/`、`DynamicTheme/ThemeValueConverters.cs`、`WorkflowSystem/AttachedBehaviors/`、`WorkflowSystem/ViewHosting/` | 编译失败（好情况）或漏一家导致运行时静默缺能力 |
| 3 | Core 默认实现：`Src/Core/VeloxDev.Core/WorkflowSystem/Templates/ViewModels/*DefaultViewModel.cs`、`Src/Core/VeloxDev.Core/TransitionSystem/{Runtime/TransitionInterpreter,Runtime/TransitionScheduler,Effects/TransitionEffect,Binding/TransitionProperty}.cs` | 编译失败 |
| 4 | `Src/Templates/*/working/content/<契约名>/` 与 `Examples/`（`IWorkflowGridDecorator` 在六家模板/demo 里实现） | 该平台示例/模板缺能力 |
| 5 | 注册表键：`Src/Core/VeloxDev.Core/Timing/TimerCore.cs` 的 `RegisterTimeSource<…>` 调用点；`TransitionSystem/Sampling/SamplerSet.cs` 的 `Run`、`TransitionSystem/Effects/Transition.cs` 的 `TimerCore.CreateTimeSource<ITimeSourceControl>()` | 运行期抛「未注册」，编译期无感 |
| 6 | `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/` 的手写实现（`DynamicTheme/ThemeTransitionTests.cs` 的 `Subject`、`TimeLine/TickBusTests.cs` 的 `PushCounter`） | 测试编译失败 |
| 7 | `Src/Core/VeloxDev.Core/Assets/VeloxDev.Core.agentcontext.xml` 与命令上的 `[AgentCommandParameter]` | Agent 查不到类型/说明或参数类型错 |
| 8 | 在 `Interfaces/` 内挪目录只改路径，不改命名空间与 `using`；改命名空间则等同改名（走 #1、#2、#6） | 按 #1 的静默症状出现 |
