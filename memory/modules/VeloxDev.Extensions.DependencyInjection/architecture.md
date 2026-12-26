# VeloxDev.Extensions.DependencyInjection — 架构

> 代码：`Src/Extensions/VeloxDev.Extensions.DependencyInjection/` 与 `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/`。目标 `netstandard2.0;net10.0;net11.0`。

## Scope 归属

`TreeDefaultViewModel` 与 `ContainerTreeHelper` 都实现 `IWorkflowServiceBinder` / `IGraphServiceHost`：默认树自己持有 graph scope；安装在树上的 `ContainerTreeHelper` 把 `Services` 转发给树，并作为所有转发管线的入口。自实现 `IGraphServiceHost` 并实现 `IWorkflowServiceBinder` 的树也可以持有 scope。树组件不必实现 `IGraphServiceHost`；`WorkflowBindingResolver.HostOf`、`WorkflowRunContext.Create`、`WorkflowEngine.CompileAsync` 都会回退到 `tree.GetHelper() as IGraphServiceHost`。

| 作用域 | 创建者 | 生命周期 |
| --- | --- | --- |
| Application | 宿主 root | 进程 |
| Graph | 树的 `Services` 首次访问，从绑定的 `IWorkflowServiceRoot` 建 scope，锁保护 | 树 Helper 的 Install → Close/Uninstall |
| Runtime | `WorkflowRunContext.Create(tree)` | `WorkflowRunContext` 释放一次 |
| Compile | `WorkflowEngine.CompileAsync`（计划编译环境） | 同一次编译入口的 `finally` |

容器跟着树走：没有自动绑定到树的进程级 root。`tree.Services(provider)` 解析 provider 里的 `IWorkflowServiceRoot` 单例并交给 `IWorkflowServiceBinder`；不同树可绑不同 provider。同一棵树重绑会丢弃旧 graph scope、重解析 handler 与 helper，旧 provider 的 scope 不迁移。

## 树绑定

- `AddVeloxDev` 注册四组 builder 的配置入口、默认计划/运行时/图实现（`IGraphTopologyBuilder`、`IGraphAnalyzer`、`IPlanCompilerFactory`、`INodeDriver`、`IPlanExecutorFactory`、`IComponentFactory`、`IEngineSignalPort`）、`WorkflowServiceKindMap` 与 `IWorkflowServiceRoot` 单例；重复调用共用同一张 kind map 与同一个 root 注册。
- `TreeDefaultViewModel` 与 `ContainerTreeHelper` 实现 `IWorkflowServiceBinder`；绑定目标是树或 Helper，`IWorkflowServiceRootSink` 丢弃旧 handler 缓存并通知子组件。
- `WorkflowApp.Build()` 返回默认 provider；用 `tree.Services(provider)` 绑定。
- 自实现 `IGraphServiceHost` 的树用 `WorkflowScopeFactory.Create(WorkflowScopeKind.Graph, root)` 建 scope，`WorkflowScopeDiagnostics` 才统计得到。
- 显式 `SetHelper` 换成普通 Helper 后，节点找不到 scope host，转发停止；换成 `ContainerTreeHelper` 会重新从树绑定的 root 取 graph scope。

`VeloxDev.Extensions.Agent` 从同一个 graph scope 取 Agent 侧 seam（工具提供者、校验器、管线阶段、交互 handler、权限 judge、技能来源等），入口 `AgentServiceLookup`；它不新增 scope 种类，会话轮次不建 run scope（Agent 启动的编译运行走 `WorkflowRunContext.Create`）。解析表与优先级见 [`VeloxDev.Extensions.Agent/dependency-injection.md`](../VeloxDev.Extensions.Agent/dependency-injection.md)。

## 快照与 2PC 的默认注册

- `WorkflowApp.GraphServices` / `AddVeloxDev` 的 Graph 默认注册 `IComponentFactory → DefaultComponentFactory`。宿主在 configure 里注册同名契约即覆盖；默认工厂自己再用容器解析组件/helper，也可以只注册类型本身（建议 transient，描述符会多次请求同一类型）。
- `WorkflowRunContext.Create` 在 run scope 同时解析 `TransactionOptions` 与 `ITransactionStore`。`TransactionOptions.Enabled = true` 且 store 存在才创建 `TransactionCoordinator`；缺一项时 `RuntimeContext.Transactions` 为空、运行保持默认的至少一次。落盘用 `FileTransactionStore`（Execution 包）；测试用 `InMemoryTransactionStore`。
- 快照还原 API 收显式 `IComponentFactory`（`WorkflowSnapshotRestorer.Restore`），不要求容器；容器只是默认工厂的优先来源。

## Compile 门面

`WorkflowEngine.CompileAsync(WorkflowCompileRequest | tree | IReadOnlyList<INodeComponent>, options, ct)`（Core）直接返回 `IReadOnlyList<CompiledGraph>`；tree 重载读 `CompileEntryPointRegistry.SnapshotAsync(tree)` 的 open 表，node 重载只编译批次中已 open 的节点，`Node` + `Role` 编译单节点。入口节点实现空标记 `ICompileEntryPoint`，生成的 `InitializeWorkflow` 只负责登记；默认 closed，`OpenEntryPoint` / `CloseEntryPoint` 显式改状态，`Parent` 变化只把表项迁到新树。`WorkflowCompileOptions.RouteKeyResolver` 覆盖编译器默认的 `CompileResolveRouteKey` 查询；`ConfigureContext` 在每个 `CompileContext` 交给节点/边门禁前调用。失败统一抛 `WorkflowCompilationException`，`Errors` 是 `WorkflowCompilationError` 列表。每个入口从 Compile scope 依次解析 `IPlanCompiler` → `IPlanCompilerFactory` → 内置 `CompilerViewModel`；`CompilerViewModel` 再从同一 scope 解析 `IGraphAnalyzer` / `IGraphTopologyBuilder`。宿主直接注册的同名契约胜过工厂。

## 转发模型

只有 `Container*Helper` 参与；`TreeHelper<T>` / `NodeHelper<T>` / `SlotHelper<T>` / `LinkHelper<T>` 及其普通子类完全不受影响。

- **事件面**：`ITreeScopeEvents` / `INodeScopeEvents` / `ISlotScopeEvents` / `ILinkScopeEvents` / `IInputScopeHandler`。每个组件只在该家族有 handler 时订阅；dispatcher 循环 handler 数组，handler 数增加不增加订阅内存。`Closing` 先解绑，scope 释放后没有回调。
- **环绕面**：`ITreeScopeHandler` / `INodeScopeHandler` / `ISlotScopeHandler` / `ILinkScopeHandler`。`ReceiveAsync` 用 continuation（`next` 可短路或装饰），其余方法由 `WorkflowScopeChains` 预组合；链在首次调用时构建，handler 集变化时清空，每次调用不做 DI 解析。
- **生命周期**：`IWorkflowScopeLifecycleHandler` 的 `Installed` / `Uninstalling` / `Closing` / `CloseAsync` / `Closed` 由四类容器 Helper 调用。scope 变化时旧 handler 先 `Uninstalling`，新 handler 再 `Installed`。
- **布局**：`IWorkflowLayoutSolver` 从 graph scope 解析，显式 `LayoutSolver` 优先。
- **溢出策略**：`WorkflowInput.OverflowRegionDetector` 与 `OverflowHandler` 在未显式赋值时从树的 graph scope 解析 `ISurfaceOverflowRegionDetector` / `ISurfaceOverflowHandler`（按 provider 身份缓存，树重绑换 root 后重新解析）；未解析到服务时分别退回 `DefaultSurfaceOverflowRegionDetector.Instance` / `DefaultSurfaceOverflowHandler.Instance`；显式属性赋值优先。`WorkflowSelection` / `WorkflowInput` 是每树运行时状态，不是 DI 服务；`ISurfaceScrollHostRange` / `ISurfaceScrollHostOffsetGrid` 是适配器或 WASM 后端能力，不经容器。

执行面的解析顺序：`(context as IRunServiceHost)?.Services` → `(context as ICompileServiceHost)?.Services` → graph scope。事件面固定 graph scope；事件没有 run 上下文。

## 门禁

- 一个服务类型只属于一个 scope kind；跨 kind 注册在 `AddVeloxDev` 阶段抛 `InvalidOperationException`。同一 kind 的多次注册 = 一条 handler 链。
- `IEnumerable<T>` 按元素类型门禁；不可见时返回空数组而不是漏出全部实例。graph-owned 的元素继续向父 graph scope 延迟，run/compile 与树共享同一份。
- 直接注册到宿主 `IServiceCollection` 的类型不受限，在所有 scope 可见。
- 容器 Helper 解析 handler 时捕获门禁异常并视为未注册，退回标准路径（`WorkflowScopeHandlers.ResolveList`）。

## 生命周期不变量

- 一棵树 + 一次绑定 = 一个 graph scope；首次访问用锁保证只建一个。
- scope 释放恰好一次：`CloseAsync` 在子组件 `Closing/CloseAsync/Closed` 结束后释放；`Dispose`/`CloseAsync`/`Uninstall` 幂等。
- 重绑树时旧 graph scope 先释放，再按新 root 懒建；组件在 `Changed` 后重解析 handler 与 helper。
- 组件的事件订阅在 `Closing` 解绑；scope 释放后 handler 不会被调用。
- 树 Helper 替换是 scope 边界：旧 Helper 的 `Uninstall` 把 `IsAttached` 置 false，scope 变更让子组件解绑；新容器 Helper 的 `Install` 经 `IContainerScopeParticipant.RebindScope` 重新绑定全部已挂载组件。换成普通 Helper 则转发停止。
- 树在绑定前安装组件：绑定触发的 `Changed` 让组件补解析 handler 与 helper；关闭后再绑定抛 `ObjectDisposedException`。

## 性能

- 默认 `NodeHelper.ReceiveAsync` 返回缓存的已完成 Task；无 handler 的热路径零分配（DI 绑定树、无 handler 测试）。
- 有同步 handler 时，链只在首次使用构建；`ReceiveAsync` 1000 次实测 0 字节分配（`RuntimeContext` 类上下文）。
- `ContainerNodeHelper` 只用引用比较判断 run/compile provider 是否变化；`ContainerTreeHelper.resolvedHandlers` 按 provider 身份弱缓存解析结果。
- 每个组件每家族最多一组事件订阅；无 handler 的家族不订阅。输入路由仍是组件级 relay，订阅内存随组件数增长。

## 已知边界

- 只有容器 Helper 转发；显式 `<THelper>` / `SetHelper` 是 OOP 出口。
- 事件面是 graph 生命周期；run 专属事件不存在。
- 未挂树的组件没有容器上下文，不解析 application locator；绑定必须落在树上。
- `INodeMoveEvents`、`INodeDeltaMove`、`ITreePointerTarget` 是分配优化能力，不是定制面，不转服务；`IConditionalSlotRegistry` 同样留在 helper 上，`NodeHelper<T>` 的 `Register` / `Unregister` 可重写。
- `Viewport` 属性 setter 经 `Virtualize` 进入 handler 链；`VisibleItems` 是虚拟化输出，不是定制面。
- 旧 `INodeReceiveBehavior` / `ITreeBehavior` / `ISlotBehavior` / `ILinkBehavior` 仍作为兼容路径保留；新接口优先。

## 关键文件

- `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/Handlers/`
- `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/Scopes/WorkflowScopeHandlers.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/Scopes/IWorkflowServiceBinder.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/Scopes/WorkflowServiceTreeExtensions.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/Scopes/WorkflowScopeFactory.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/Runtime/WorkflowRunContext.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/Templates/Helpers/Container/`
- `Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Facade/WorkflowEngine.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Facade/ICompileEntryPoint.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Facade/CompileEntryPointRegistry.cs`
- `Src/Extensions/VeloxDev.Extensions.DependencyInjection/WorkflowApp.cs`
- `Src/Extensions/VeloxDev.Extensions.DependencyInjection/WorkflowServiceKindMap.cs`
- `Src/Extensions/VeloxDev.Extensions.DependencyInjection/MicrosoftWorkflowServiceRoot.cs`
