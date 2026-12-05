# VeloxDev.Extensions.DependencyInjection — 架构

> 代码：`Src/Extensions/VeloxDev.Extensions.DependencyInjection/`。目标 `netstandard2.0;net8.0`，依赖 Core 与 `Microsoft.Extensions.DependencyInjection`。

## 作用域

| 作用域 | 创建者 | 生命周期 | 典型内容 |
|---|---|---|---|
| Application | 宿主 root | 进程 | logging、options、默认策略 |
| Graph | `TreeDefaultViewModel` 首次访问 `IGraphServiceHost.Services` | 每棵树 | `INodeReceiveBehavior`、`ITreeBehavior`、图级策略 |
| Runtime | `WorkflowApp.CreateRun()` | 每次 run | gate、observer、retry、checkpoint、timeout、sink |
| Compile | `CompilerViewModel.CompileAsync` | 每次编译 | 编译期服务 |

`WorkflowServices` 是 Core 的静态桥：`Attach(IWorkflowServiceRoot)` / `Detach()` / `CreateScope(WorkflowScopeKind)`。Core 不引用 Microsoft DI；DI 包提供 `MicrosoftWorkflowServiceRoot` 包装宿主 `IServiceProvider` 与 `IServiceScopeFactory`。

## 容器感知 Helper

- `ContainerTreeHelper` / `ContainerNodeHelper` / `ContainerSlotHelper` / `ContainerLinkHelper` 是默认 Helper；`[WorkflowBuilder.*]` 未写 `<THelper>` 时生成器钉这些类型。
- Tree/Slot/Link 在 `Install` 时解析一次对应 behavior；Node 在第一次 `ReceiveAsync` 时解析，避免节点构造早于 `Parent` 绑定。
- provider 来源：`IGraphServiceHost.Services`（树作用域）→ `WorkflowServices.Root`；找不到就调用标准 Helper 基类。
- 显式 `<THelper>` 与 `SetHelper` 优先；容器 Helper 不包装它们。

## 服务与状态

- `RuntimeContext` 实现 `IRunServiceHost`，并提供 `IRuntimeServices` / `IRuntimeState` 的可写成员；`WorkflowApp.CreateRuntimeContext()` 从 Runtime scope 填入显式属性，显式赋值仍可覆盖。
- `CompileContext` 实现 `ICompileServiceHost`；`CompilerViewModel.CompileAsync` 创建并释放 Compile scope，把 provider 写给 `ICompileTimeAware` 的快照。
- `RuntimeContext.Services` 与 `CompileContext.Services` 是可选 provider；没有容器时为 `null`，引擎/编译器仍走 Core 默认。

## 已知边界

- 经四类 builder 注册的服务按 Application / Graph / Runtime / Compile 分类，解析链是 `Run→Graph→App`、`Compile→Graph→App`、`Graph→App`；跨类解析抛 `InvalidOperationException`。直接注册到宿主 `IServiceCollection` 的服务仍对所有 scope 可见。
- Tree 与 Run 实现幂等 `IDisposable`（netstandard2.0/net461 没有 `IAsyncDisposable`）：Tree 复用 `Close` 路径，Run 由 `CreateRun()` 拥有并释放一次。
- `WorkflowApp.CreateRuntimeContext()` 仍是调用方持有 scope 的高级 API；安全路径是 `WorkflowApp.CreateRun()`。
- `WorkflowScopeDiagnostics` 只统计经 `WorkflowServices.CreateScope` 创建的 scope，提供 created/disposed/live 快照；无 finalizer。
- Helper behavior 是图级 seam；引擎的节点执行拦截仍由 `IRuntimeServices` / `IExecutionObserver` 承担，不是通用 AOP。

## 关键文件

- `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/IWorkflowServiceProvider.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/WorkflowServices.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/Templates/Helpers/ContainerHelpers.cs`
- `Src/Extensions/VeloxDev.Extensions.DependencyInjection/WorkflowApp.cs`
- `Src/Extensions/VeloxDev.Extensions.DependencyInjection/WorkflowApp.cs`（`AddVeloxDev` / `UseVeloxDev` 所在）

## Helper locator

`IHelperLocator` 注册在 Graph scope（可回退 Application）：`LocateTree` / `LocateNode` / `LocateSlot` / `LocateLink`。优先级是显式 `SetHelper` / `<THelper>` > Graph locator > Graph 行为契约 > Application locator/行为 > 标准 Helper。Tree/Slot/Link 在 `Install` 解析，Node 在首次驱动时解析；返回 `Container*Helper` 或自身会被忽略，避免递归。Slot/Link 若在父树存在前构造，只能看到 Application locator。
