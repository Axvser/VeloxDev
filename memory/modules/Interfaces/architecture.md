# Interfaces — 架构

> 代码：`Src/Core/VeloxDev.Core/Interfaces/`。
> 成员语义归实现模块：`ITimeSource`/`ITimeSampler` 看 `memory/modules/Timing/`，过渡相关看 `memory/modules/TransitionSystem/`，工作流相关看 `memory/modules/WorkflowSystem/`。平台差异看 `memory/modules/TransitionSystem/adapters/<平台>.md` 与 `memory/modules/WorkflowSystem/adapters/<平台>.md`。

---

## 一、`Interfaces/` 是**目录**，不是**命名空间**

目录按模块分：`AspectOriented/`、`DynamicTheme/`、`MVVM/`、`Tick/`、`Timing/`、`TransitionSystem/`（含 `Enums/`）、`WorkflowSystem/`。

`WorkflowSystem/` 内部再分层：

- `Common/`：多个组件族共享的基础契约（`IWorkflowComponent` / `IRuntimeIdentifiable` / `IWorkflowHelper`）。
- `Components/`：四族组件 `I{Tree,Node,Slot,Link}Component`；`Helpers/` 放配套 helper（含 `INodeFreeMode`、`IWorkflowHostContext`）。
- `Connections/`：连接预览与裁决（`ConnectionCheck`、`ConnectionPreviewState`、`IConnectionPreviewLink` 等）。
- `Commands/`（`IActionPair`）、`Enums/`（`SlotChannel`、`SlotState`、`ViewStage`）、`Providers/`（`ISlotProvider`、`IConditionalSlotProvider` 族、`IConditionalSlotRegistry`）、`Spatial/`（`ISpatialMap<T>` / `ISpatialBoundsProvider`）。
- `Execution/`：执行引擎的图、计划、驱动、补偿、策略与上下文契约；`Transactions/` 放 2PC 契约与记录；`Forking/` 放分叉结果。
- `Signals/`：`Core/`（`IEngineSignal` 及结果类型）、`Diagnostics/`、`Handlers/`（`IEngineSignalHandler` / `Port` / `Publisher`）、`Observations/`、`Results/`（各信号结果）、`Sources/`（各组件上报信号）。
- `Layout/`：`Contracts/`（`IWorkflowLayoutStage` / `PositionPolicy` / `Cost` / `Planner` / `Applier` / `Solver` / `Host` 及枚举）与 `Model/`（`WorkflowLayoutProblem` / `State` / `Solution` / `Result` / `Options` / `Context` / 节点边记录）。
- `Snapshots/`：快照文档 `WorkflowSnapshot`、`Snapshot*` 描述符、`IComponentFactory`、捕获/恢复选项、诊断与异常。
- `Surface/`：`IWorkflowGridDecorator`、`IWorkflowMinimapOverlay`（继承 `IWorkflowGridDecorator`）、`MinimapMetrics`、`MinimapDrawContext`、`SurfaceAvailableArea` 等；`Surface/Composition/` 放 `IWorkflowSurface` / `IWorkflowMinimap<TSurface>` 组合契约与默认实现。
- `ViewHosting/`：视图管线各层契约（`IViewFactory` / `IViewContainer` / `IViewArranger` / `IViewScheduler` / `IViewDiagnostics` / `IViewLayerPolicy` / `IViewLinkLayer` / `IViewMeasureHost` / `IViewHost` / `IViewPoolPolicy` / `IViewBatchFeedback` / `IViewLinkLayerRenderMode`）。

也有一些纯数据：`Timing/TimeSample.cs`、`Connections/ConnectionCheck.cs`、`Enums/` 下枚举、`Layout/Model/`、`Snapshots/`、`Signals/` 的结果与诊断类型。

**命名空间不跟目录走**：`Interfaces/Timing/ITimeSource.cs` 是 `VeloxDev.Timing`；`Interfaces/TransitionSystem/*` 与 `Interfaces/WorkflowSystem/*` 是各自模块命名空间（`VeloxDev.WorkflowSystem` 等）。两个例外：`Snapshots/` 下是 `VeloxDev.WorkflowSystem.Snapshots`，`Transactions/` 下是 `VeloxDev.WorkflowSystem.Transactions`。`Layout/` 仍是 `VeloxDev.WorkflowSystem`，实现里也不要建 `.Layout` 子命名空间（它会遮蔽 MAUI 的 `Layout` 类型，见 `memory/modules/WorkflowSystem/layout.md` §一）。

实际后果：

| 事实 | 后果 |
|---|---|
| `using` 分不出类型是否在 `Interfaces/` | 找契约靠路径；清单用 `grep -rn "interface I" Src/Core/VeloxDev.Core/Interfaces/` |
| 移动契约文件不改命名空间 | 在 `Interfaces/` 与实现目录之间搬文件是源码兼容的 |
| 命名空间 = 模块 | 判断契约归哪个模块看它服务谁 |

**模块自己的枚举统一放 `Interfaces/<模块>/Enums/`**（TransitionSystem 的 `WarnStage`/`ErrorStage`/`RotationDirection` 同理）。`Common/` 的收口规则：至少两个组件族实现，且至少一个其它层依赖；不满足就放自己的层。

---

## 二、`Interfaces/` 装**跨边界契约**，内部契约跟实现同住

判据：契约进 `Interfaces/` 当且仅当它跨越实现模块边界（Core 一份实现 + 应用/适配器/生成器各自实现）或由多个子系统共同依赖。只被单个子系统实现的契约留在实现目录。

`Src/Core/VeloxDev.Core` 里 `public interface` 在 `Interfaces/` 之外的主要家族：

| 类别 | 位置 |
|---|---|
| 生命周期 | `Lifetime/IApplicationState.cs` 的 `IApplicationState` |
| 线程 | `Threading/IThreadDispatcher.cs` 的 `IThreadAffinity`、`IThreadDispatcher<TPriorityCore>` |
| AI 通知与上下文 | `AI/AgentConfirmationEventArgs.cs` 的 `IAgentConfirmationNotifier`、`AI/AgentSelectionEventArgs.cs` 的 `IAgentSelectionNotifier`、`AI/IAgentToolCallNotifier.cs`、`AI/IAIContextAccessor.cs`、`AI/Patching/IAgentPropertyPatchPolicy.cs` |
| AOP 运行期 | `AspectOriented/AspectHooks.cs` 的 `IAopHookTarget` |
| 强类型命令族 | `MVVM/CommandArities.cs` 的 `IVeloxCommand<TParam1..TParamN,TResult>`、`MVVM/CommandEventArgs{TParam,TResult}.cs` 的 `IVeloxCommandEvents<TParam,TResult>` |
| JSON 读写器 | `Serialization/VeloxJsonRegistry.cs` 的 `IVeloxJsonWriter` / `IVeloxJsonReader` |
| 编译期内部管线 | `WorkflowSystem/CompilerEx/Compile/Contracts/ICompileContext.cs`、`CompilerEx/Facade/ICompileEntryPoint.cs` |
| 运行期内部管线 | `WorkflowSystem/CompilerEx/Runtime/Contracts/`（`IRuntimeContext` 组合 `ITaskContext` + `IRunIdentity`/`IRunProgress`/`IRunLog`/`IDataflowContext`/`ISharedVariables`/`IRedirectState`；另有 `IExecutionCheckpointStore`、`IExecutionCompensation`、`IExecutionObserver`、`ILogWriter`、`INodeRetryPolicy`、`IIdempotentTaskContext` 等） |
| 宿主作用域与绑定 | `WorkflowSystem/Hosting/{Scopes,Behaviors,Binding,Handlers}/`（`IWorkflowScopeHost`、`IWorkflowServiceScope`、`IWorkflowBindingHost`、`IGraphBinding`、`I*ScopeHandler`、`I*Behavior` 等） |
| GUI 事件与交互轴 | `WorkflowSystem/GUI/Events/**`（`IInputEvents`、四类 `I*Events` / `I*EventSink`、`IWorkflowSurfaceScroller`、`IWorkflowSurfaceNavigator`、`ITreePointerTarget`、池化指针/键参数）、`GUI/Interaction/` 的 `ILinkHitTestable` / `ILinkCurveObservable` |
| 槽布局与表面宿主 | `WorkflowSystem/GUI/SlotLayout/` 的 `ISlotPart*` / `ISlotMeasurementHost`、`GUI/Surface/` 的 `ISurfaceMetricsSource` / `ISurfaceScrollHost` / `ISurfaceViewportRestoreHost` |
| 选择器内部 | `WorkflowSystem/SelectorEx/IConditionalSlot.cs` 的 `IConditionalSlot` |

**跨目录的上下文契约**：`IAccessContext` 在 `Interfaces/WorkflowSystem/Execution/`；`ITaskContext : IAccessContext` 也在 `Interfaces/`；`IRuntimeContext`（`CompilerEx/Runtime/Contracts/`）继承 `ITaskContext`；`ICompileContext : IAccessContext` 在 `CompilerEx/Compile/Contracts/`。`IRuntimeContext` 若要被引擎驱动输入，还须实现 `Interfaces/WorkflowSystem/Execution/IInputSettable.cs` 的 `IInputSettable`。

---

## 三、三种归属：契约由谁实现

### A 类：消费方 / 生成器实现

| 契约 | 实现与注入 | 依据 |
|---|---|---|
| `IAspectOriented` | 只有生成器：为带切面特性的类生成 `VeloxDev.AopInterfaces.*` 接口及 `<接口>Proxy : <接口>`；手写实现被运行期拒绝 | `Src/Generators/VeloxDev.Core.Generator/AopSurface.cs` 的 `interfaceDeclaration`、`WriteProxy`；`Src/Generators/VeloxDev.Core.Generator/Base/AopNames.cs` 的 `InterfaceNamespace`；`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/AspectOriented/AopProxyTests.cs` 的 `HandWrittenAspectTarget` |
| `IThemeObject` | 生成器按类补齐（基类已有时只发 `base.` 调用）；手写实现只有测试替身 | `Src/Generators/VeloxDev.Core.Generator/Theme.cs` 的 `GenerateThemeConfigClass`（`baseHasIThemeObject` / `addInterface`）；`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/DynamicTheme/ThemeTransitionTests.cs` 的 `Subject : IThemeObject` |
| `ITick` | 生成器给带 `[Tick]` 的类型补接口与成员；手写实现只有测试 | `Src/Generators/VeloxDev.Core.Generator/Writers/TickWriter.cs` 的 `GenerateBaseInterfaces`；`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/TimeLine/TickBusTests.cs` 的 `PushCounter : ITick` |
| `IVeloxCommand` 及 `IVeloxCommand<TParam,TResult>` / `I*Completion` / `I*Result` / `I*Status` | Core 的 `VeloxCommand` 实现；生成器把命令属性声明为这些接口类型 | `Src/Core/VeloxDev.Core/MVVM/VeloxCommand.cs`；`Src/Generators/VeloxDev.Core.Generator/Writers/CommandWriter.cs` 的 `CanUpcastTo` |
| `I*Component` 四族 | Core 的 `*DefaultViewModel` 是默认实现；应用侧用 `[WorkflowBuilder.Tree/Node/Slot/Link]` partial 类，生成器补 `IWorkflowBindingHost`、`IRuntimeIdentifiable`，节点另补 `IEngineSignalHandler` | `Src/Core/VeloxDev.Core/WorkflowSystem/Templates/ViewModels/{Tree,Node,Slot}DefaultViewModel.cs`、`LinkDefaultViewModel.cs`；`Src/Generators/VeloxDev.Core.Generator/Writers/WorkflowWriter.cs` 的 `GetWorkflowInterfaceName` 与接口列表；测试桩 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/Support/WorkflowTestKit.cs` 的 `StubTree` |
| `IActionPair` / `ITheme` / `ISlotProvider` | 前两者 Core 有默认实现、应用可另给；`ISlotProvider` 由应用实现 | `Src/Core/VeloxDev.Core/WorkflowSystem/ActionPair.cs`；`Src/Core/VeloxDev.Core/DynamicTheme/{Light,Dark}.cs`；`Examples/Workflow/Common/Lib/ViewModels/Workflow/PythonPortProvider.cs` |
| `IRuntimeIdentifiable` | 四个 `*DefaultViewModel` 实现；编译器与快照构建器按 `RuntimeId` 索引 | `Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Runtime/Model/ExecutionCheckpoint.cs`；`CompilerEx/Snapshots/WorkflowSnapshotBuilder.cs` |

### B 类：平台实现

| 契约 | 七家现状 | 依据 |
|---|---|---|
| `ITransitionHost<TPriorityCore>` | 七家全部由 `TransitionSystem/UIThreadInspector.cs` 继承 `TransitionHostBase<…>` 实现 | `Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionHostBase.cs`；`Src/Adapters/VeloxDev.<平台>/TransitionSystem/UIThreadInspector.cs` |
| `ISampler` | 七家都实现；采样器规模按平台差异很大（Razor/WinForms 很少，XAML 四家各有一组），`ISampler` 本身非泛型 | 各家 `TransitionSystem/Samplers/*.cs` |
| `IWorkflowMinimapOverlay` | 七家全在适配器本体的 `WorkflowSystem/AttachedBehaviors/`（Razor 为 `.razor.cs`）；WinForms 同时实现 `IWorkflowMinimapScrollSource`；契约继承 `IWorkflowGridDecorator` | `Src/Adapters/VeloxDev.<平台>/WorkflowSystem/AttachedBehaviors/WorkflowMinimapOverlay.cs` / `.razor.cs`；`Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Surface/IWorkflowMinimapOverlay.cs` |
| `IWorkflowGridDecorator` | 适配器本体只有 Razor（`WorkflowGridDecorator.razor.cs`）；其余六家在模板 `Src/Templates/*/working/content/workflow-grid-decorator/TemplateClass.cs` 与 `Examples/Workflow/<平台>/…` 里实现；Jalium 模板直接实现接口，没有可继承基类 | `Src/Templates/VeloxDev.<平台>.Templates/working/content/workflow-grid-decorator/TemplateClass.cs` |
| `ViewHosting/*` 视图管线 | 除 Razor 外的六家（WPF/Avalonia/WinUI/MAUI/Jalium/WinForms）在 `WorkflowSystem/ViewHosting/` 用 `ViewSourcePipeline` 闭合 `ViewSourcePipelineCore`；Razor 的 `ViewPool` 是 Blazor 原生组件，不跑 Core 视图管线 | `Src/Core/VeloxDev.Core/WorkflowSystem/ViewHosting/ViewSourcePipelineCore.cs`；各适配器 `WorkflowSystem/ViewHosting/ViewSourcePipeline.cs`；`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/ViewPool.razor.cs`；步骤与不变量见 `memory/modules/WorkflowSystem/view-hosting.md` |
| `IThemeValueConverter` | 六家各一份 `DynamicTheme/ThemeValueConverters.cs`（Avalonia/MAUI/Razor/WinForms/WinUI/WPF）；Jalium 无 `DynamicTheme` 目录 | 上列路径 |

### C 类：Core 内部管线（外部通常不实现）

| 契约 | Core 实现 | 外部该怎么做 |
|---|---|---|
| `ITransitionInterpreter<TPriorityCore>` | `Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionInterpreter.cs` 的 `TransitionInterpreterCore<…>` | 平台继承基类（各家 `TransitionSystem/TransitionInterpreter.cs`），不直接实现接口 |
| `ITransitionScheduler<TPriorityCore>` / `ITransitionScheduler` / `ITransitionSchedulerCore` | `Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionScheduler.cs` 的 `TransitionSchedulerCore<…>`、`TransitionSchedulerCore` | 平台继承 `TransitionSchedulerCore<…>` |
| `IFrameState` | `Src/Core/VeloxDev.Core/TransitionSystem/State/State.cs` 的 `StateCore` | 不实现 |
| `ITransitionProperty` | `Src/Core/VeloxDev.Core/TransitionSystem/Binding/TransitionProperty.cs` 的 `TransitionProperty`、`BoundTransitionProperty`；内部采样另有 `Sampling/StructAssembler.cs` 的 `CaptureProperty` | 不实现 |
| `IEaseCalculator` | `Src/Core/VeloxDev.Core/TransitionSystem/Effects/Eases.cs` 的 `EaseDefault`、`EaseInSine`、`EaseOutSine` | 自定义缓动走注册，不实现接口 |
| `ISampleable` / `IDoubleSampleable` | `Src/Core/VeloxDev.Core/WorkflowSystem/GUI/GeometryModels/Viewport.cs` 的 `Viewport` | 值类型参与动画的入口，应用可为自己 struct 实现；`StructAssembler` 按构造函数重建 |
| `ISpatialMap<T>` / `ISpatialBoundsProvider` | `Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Virtualization/SpatialGridHashMap.cs`、`NodeBoundsProvider.cs`、`NodePairBoundsProvider.cs` | 不实现 |
| `IConditionalSlotProvider<TSlot>` / `IConditionalSlotProvider` | `Src/Core/VeloxDev.Core/WorkflowSystem/SelectorEx/SlotEnumerator.cs` 的 `SlotEnumerator<TSlot>` | 不实现 |
| `ITimeSource` / `ITimeSourceControl` | `Src/Core/VeloxDev.Core/Timing/TimeSourceCore.cs` 的 `TimeSourceCore : ITimeSourceControl` | 平台可替换：用 `TimerCore.RegisterTimeSource<TContract>` 注册在**契约类型**键上 |

判据：C 类接口名带 `…Core`、或实现带状态机与生命周期（`Exit()`）的，外部继承基类而不是实现接口。

---

## 四、契约集中在 `VeloxDev.Core` 一个项目里

1. **生成器按字符串全名引用契约。** `Src/Generators/VeloxDev.Core.Generator/Theme.cs` 的 `*FullName` 常量、`Writers/TickWriter.cs`、`AopSurface.cs`、`Writers/CommandWriter.cs`、`Writers/WorkflowWriter.cs` 都写死契约全名，生成器不会随改名/换命名空间一起重构。
2. **七家适配器共享同一份定义。** `Surface/IWorkflowGridDecorator.cs`、`IWorkflowMinimapOverlay.cs` 的 XML 写明 `Unified in Core so all 7 GUI adapters share one definition`；定义在 Core，各平台实现（适配器/模板分布见 §三·B）。
3. **契约类型是注册表的键。** `Src/Core/VeloxDev.Core/Timing/TimerCore.cs` 的 `RegisterTimeSource<TContract>` / `CreateTimeSource<TContract>` 按精确契约类型查表，不做宽/窄回退；注册在实现类型上查不到。
4. **契约层不引用 GUI。** `Interfaces/` 的命名空间引用只有系统集合/表达式/反射/线程、`System.Windows.Input`（`IVeloxCommand : ICommand`，由 `System.ObjectModel` 提供）与仓内模块（见 §五）；没有 WPF/Avalonia/WinUI 类型。

---

## 五、跨模块耦合点

`Interfaces/` 对仓内其它命名空间的引用：

| 被引用模块 | 咬合在 |
|---|---|
| `VeloxDev.AI` | `[AgentCommandParameter]` 标在 WorkflowSystem 的命令属性上（`IWorkflowComponent`、`I{Tree,Node,Slot,Link}Component`）；`INodeHelper` / `ITreeHelper` / `ISlotHelper` / `INodeFreeMode` 等 helper 契约 |
| `VeloxDev.MVVM` | `IVeloxCommand` 作为命令属性类型（`IWorkflowComponent.CloseCommand`、`ITreeComponent.CreateNodeCommand` 等） |
| `VeloxDev.TimeLine` | `ITick.cs` 的 `FrameEventArgs`；`TransitionEventArgs` 在 `VeloxDev.TransitionSystem` |
| `VeloxDev.Threading` / `VeloxDev.Lifetime` | `ITransitionHost<TPriorityCore> : IThreadDispatcher<TPriorityCore>, IApplicationState` |
| `VeloxDev.TransitionSystem.Abstractions` | `ITransitionScheduler.cs`（`InterpolatorCore`）与 `ITransitionInterpreter.cs`（`SamplerSet<TPriorityCore>`）—— 契约引用具体类 |
| `VeloxDev.Serialization` | `Execution/Transactions/TransactionRecord.cs`、`Snapshots/WorkflowSnapshot.cs` |
| `VeloxDev.Core.WorkflowSystem.CompilerEx` | `Execution/**`（图/计划/驱动/补偿/选项）、`Signals/**`、`Snapshots/**`、`Components/Helpers/INodeFreeMode.cs` 引用编译器内部类型（`NodeInput`、`IRuntimeContext`、`CompiledGraph` 等） |

**反向耦合：TransitionSystem → Timing 的写侧是 `ITimeSourceControl`。** `Src/Core/VeloxDev.Core/TransitionSystem/` 的 `Sampling/SamplerSet.cs`、`State/StateSnapshot.cs`、`Effects/Transition.cs`、`Runtime/TransitionInterpreter.cs`、`Runtime/TransitionRun.cs` 引用 `VeloxDev.Timing`；实际写入路径是 `SamplerSet.Run`、`Transition` 的 `TimerCore.CreateTimeSource<ITimeSourceControl>()` 与 `TransitionRun.Timeline`。`Src/Core/VeloxDev.Core/Timing/` 不引用 `VeloxDev.TransitionSystem`，依赖单向。

---

## 六、不变量

1. **`IAspectOriented` 只在 `NET` 目标框架存在。** `Interfaces/AspectOriented/IAspectOriented.cs` 整个文件被 `#if NET` 包住；`Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` 的 `<TargetFrameworks>` 是 `netstandard2.0;netframework4.6.1;netcoreapp3.0;net5.0;net10.0;net11.0`。在 `Interfaces/` 目录里不等于在所有 TFM 里。
2. **契约名 `Control` 后缀只用于 `ITimeSourceControl`**（写侧），且它继承读侧 `ITimeSource`（`ITimeSourceControl.cs` 的声明），不是平级。
3. **`<TPriorityCore>` 家族是窄接口继承宽接口**，宽的那侧以 `Core` 后缀命名：`ITransitionEffect<TPriorityCore> : ITransitionEffectCore`（`ITransitionEffect.cs`）、`ITransitionScheduler<TPriorityCore> : ITransitionSchedulerCore`（`ITransitionScheduler.cs`）。窄接口用 `new` 重新声明成员（`ITransitionEffect.Clone`）；`ITransitionScheduler.Execute` 是重载收窄。
4. **空接口有两种用途**：`IAspectOriented` 与 `ITheme` 是约束载体（只出现在 `where T : …` 里，如 `ProxyEx.cs`、`AopCache.cs`、`ThemeConfigAttribute.cs`）；`ITransitionScheduler : ITransitionSchedulerCore` 是派生收窄，成员一个都不加。判断看它有没有被 `where` 用。
5. **WorkflowSystem 四族的 helper 不在基接口上。** `IWorkflowComponent` 只有初始化/通知/`CloseCommand`；`GetHelper()`/`SetHelper()` 由四个子契约各声明一次（`ITreeComponent`、`INodeComponent`、`ISlotComponent`、`ILinkComponent`），拿到基接口引用拿不到 helper。
6. **命令属性按语义给，不按对称**：四个组件与基接口各有自己的命令集合（`IWorkflowComponent.CloseCommand`、`ITreeComponent.CreateNodeCommand` 等）。
7. **异步成员取消参数放最后，默认值不统一**：`ITimeSource.WaitWhileStalledAsync`、`ITransitionScheduler` 两个 `Execute` 重载、`IVeloxCommandCompletion.ExecuteAndWaitAsync` 给 `= default`；`IVeloxCommandResult.ExecuteAsync`、`INodeHelper.ReceiveAsync`/`BroadcastAsync`/`ReverseBroadcastAsync`、事务/执行契约多数不给默认值，必须显式传。
8. **拼写错误会被固化。** `ITransitionEffectCore` 的 `Canceled` 事件配套 `InvokeCancled(...)`（少一个 `c`）；实现 `Src/Core/VeloxDev.Core/TransitionSystem/Effects/TransitionEffect.cs` 的字段也叫 `_cancled`。改名是破坏性变更。

---

## 七、我要改 X，先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 「消费者能干什么」的边界（读侧/写侧拆分范式） | `Interfaces/Timing/ITimeSourceControl.cs` 的 `<remarks>`，对照 `Interfaces/Timing/ITimeSource.cs` |
| 平台必须实现哪些成员 | `Interfaces/WorkflowSystem/Surface/IWorkflowGridDecorator.cs`、`IWorkflowMinimapOverlay.cs`；`Interfaces/TransitionSystem/ITransitionHost.cs`；`Interfaces/WorkflowSystem/ViewHosting/` |
| 节点/树/槽/链的数据形状 | `Interfaces/WorkflowSystem/Components/I{Tree,Node,Slot,Link}Component.cs` 与 `Components/Helpers/I{Tree,Node,Slot,Link}Helper.cs` |
| 一次数据流访问的入参 | `Interfaces/WorkflowSystem/Execution/IAccessContext.cs`（编译期/运行期共用，靠 `IsCompilePhase` 区分）；写输入面看 `IInputSettable.cs` |
| 生成器会注入哪些成员、注入到哪个接口 | `Src/Generators/VeloxDev.Core.Generator/Writers/`（`TickWriter.cs`、`WorkflowWriter.cs`、`CommandWriter.cs`）、`Theme.cs`、`AopSurface.cs` |
| Agent 能否看见这个契约 | 类型/成员说明在 `Src/Core/VeloxDev.Core/Assets/VeloxDev.Core.agentcontext.xml`；命令参数标 `[AgentCommandParameter]`；读取规则在 `memory/modules/AI/architecture.md` |
| 平台差异（不要在这里找） | `memory/modules/TransitionSystem/adapters/<平台>.md`、`memory/modules/WorkflowSystem/adapters/<平台>.md` |
