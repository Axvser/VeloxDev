# VeloxDev.Extensions.DependencyInjection — 架构

> 代码：`Src/Extensions/VeloxDev.Extensions.DependencyInjection/` 与 `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/`。目标 `netstandard2.0;net8.0`。

## Scope 归属

`ContainerTreeHelper` 是唯一的 graph scope 宿主（`IWorkflowScopeHost` / `IGraphServiceHost`），也是所有转发管线的入口。树组件不必实现 `IGraphServiceHost`；`WorkflowBindingResolver.HostOf`、`WorkflowApp.CreateRuntimeContext`、`CompilerViewModel.CompileAsync` 都会回退到 `tree.GetHelper() as IGraphServiceHost`。

| 作用域 | 创建者 | 生命周期 |
|---|---|---|
| Application | 宿主 root | 进程 |
| Graph | `ContainerTreeHelper.Services` 首次访问，锁保护 | 树 Helper 的 Install → Close/Uninstall |
| Runtime | `WorkflowApp.CreateRun(tree)` | `WorkflowRunContext` 释放一次 |
| Compile | `CompilerViewModel.CompileAsync` | 同一次调用的 `finally` |

`WorkflowServices` 仍是 Core 的静态桥；root 替换不迁移已有树的 scope，已有树保留旧 provider，新树使用新 root。root 摘除同样不撤销已有 scope。

## 宿主挂接

- `AddVeloxDev` 注册 `WorkflowRootHostedService` 与 `IWorkflowServiceRoot` 单例。Host `StartAsync` 时若尚无 root，就把该单例 attach 到 `WorkflowServices`；`StopAsync` 只摘自己挂上的 root。
- 裸 `ServiceCollection` 没有 Start 相，HostedService 注册保持惰性，仍需 `provider.UseVeloxDev()` 或 `WorkflowApp.Build()`。
- `WorkflowApp.Attach` 对同一个 provider 幂等：以根 engine scope 作为身份（`ServiceProvider` 与注入的 `IServiceProvider` 是两个对象），避免 HostedService 挂接后被 `UseVeloxDev` 替换、`StopAsync` 漏摘；`UseVeloxDev` 优先复用注册的 `IWorkflowServiceRoot`。

## Compile 门面

`WorkflowApp.Compile(tree | entry, options)` 返回未编译的 `WorkflowCompilation`；`CompileAsync` 懒编译一次并返回 `IReadOnlyList<CompiledGraph>`；`RunAsync` 每次新建 run scope，默认跑 `Graphs[0]`，返回 `RunOutcome`。入口来自树上的唯一 `WorkflowEntryAttribute`，或 `WorkflowCompileOptions.Entry` / `Compile(entry)` 重载。`WorkflowCompileOptions.RouteKeyResolver` 覆盖编译器默认的 `ResolveRouteKey(null)`；`ConfigureContext` 在每个 `CompileContext` 交给节点/边门禁前调用。失败统一抛 `WorkflowCompilationException`，`Errors` 是 `WorkflowCompilationError` 列表。

## 转发模型

只有 `Container*Helper` 参与；`TreeHelper<T>` / `NodeHelper<T>` / `SlotHelper<T>` / `LinkHelper<T>` 及其普通子类完全不受影响。

- **事件面**：`ITreeScopeEvents` / `INodeScopeEvents` / `ISlotScopeEvents` / `ILinkScopeEvents` / `IInputScopeHandler`。每个组件只在该家族有 handler 时订阅一个 dispatcher；dispatcher 循环 handler 数组，handler 数增加不增加订阅内存。`Closing` 先解绑，scope 释放后没有回调。
- **环绕面**：`ITreeScopeHandler` / `INodeScopeHandler` / `ISlotScopeHandler` / `ILinkScopeHandler`。`ReceiveAsync` / `AccessAsync` 用 continuation（`next` 可短路或装饰），其余方法由 `WorkflowScopeChains` 预组合；链在 helper 首次使用时构建，每次调用不做 DI 解析。
- **生命周期**：`IWorkflowScopeLifecycleHandler` 的 `Installed` / `Uninstalling` / `Closing` / `CloseAsync` / `Closed` 由四类容器 Helper 调用。scope 变化时旧 handler 先 `Uninstalling`，新 handler 再 `Installed`。
- **布局**：`IWorkflowLayoutSolver` 从 graph scope 解析，显式 `LayoutSolver` 优先。

执行面的解析顺序：`(context as IRunServiceHost)?.Services` → `(context as ICompileServiceHost)?.Services` → graph scope → application root。事件面固定 graph scope；事件没有 run 上下文。

## 门禁

- 一个服务类型只属于一个 scope kind；跨 kind 注册在 `AddVeloxDev` 阶段抛 `InvalidOperationException`。同一 kind 的多次注册 = 一条 handler 链。
- `IEnumerable<T>` 按元素类型门禁；不可见时返回空数组而不是漏出全部实例。graph-owned 的元素继续向父 graph scope 延迟，run/compile 与树共享同一份。
- 直接注册到宿主 `IServiceCollection` 的类型不受限，在所有 scope 可见。
- 容器 Helper 的查找捕获门禁异常并视为未注册，退回标准路径。

## 生命周期不变量

- 一棵树 + 一个 root = 一个 graph scope；首次访问用锁保证只建一个。
- scope 释放恰好一次：`CloseAsync` 在子组件 `Closing/CloseAsync/Closed` 结束后释放；`Dispose`/`CloseAsync`/`Uninstall` 幂等。
- 组件的事件订阅在 `Closing` 解绑；scope 释放后 handler 不会被调用。
- 树 Helper 替换是 scope 边界：旧 Helper 的 `Uninstall` 把 `IsAttached` 置 false，子组件经 `IContainerScopeParticipant.RebindScope` 解绑；新容器 Helper 的 `Install` 重新绑定全部已挂载组件。换成普通 Helper 则转发停止。
- 组件在 root 挂接前安装：root 变化触发弱订阅回绑；后挂接也能拿到 handler。

## 性能

- 默认 `NodeHelper.ReceiveAsync` / `AccessAsync` 返回缓存的已完成 Task；无 DI 且无 handler 的热路径零分配。
- 有同步 handler 时，链只在首次使用构建；`ReceiveAsync` 1000 次实测 0 字节分配（`RuntimeContext` 类上下文）。
- `ContainerNodeHelper` 只用引用比较判断 run/compile provider 是否变化；`WorkflowScopeHandlers` 的 run 解析结果按 provider 弱缓存。
- 每个组件每家族最多一个 dispatcher；无 handler 的家族不订阅。输入路由仍是组件级 relay，订阅内存随组件数增长。

## 已知边界

- 只有容器 Helper 转发；显式 `<THelper>` / `SetHelper` 是 OOP 出口。
- 事件面是 graph 生命周期；run 专属事件不存在。
- `INodeMoveEvents`、`INodeDeltaMove`、`ITreePointerTarget`、`IConditionalSlotProviders` 是分配优化能力，不是定制面，不转服务。
- 旧 `INodeReceiveBehavior` / `ITreeBehavior` / `ISlotBehavior` / `ILinkBehavior` 仍作为兼容路径保留；新接口优先。

## 关键文件

- `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/Handlers/`
- `Src/Core/VeloxDev.Core/WorkflowSystem/Hosting/Scopes/WorkflowScopeHandlers.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/Templates/Helpers/Container/`
- `Src/Extensions/VeloxDev.Extensions.DependencyInjection/WorkflowServiceKindMap.cs`
- `Src/Extensions/VeloxDev.Extensions.DependencyInjection/MicrosoftWorkflowServiceRoot.cs`
- `Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Facade/ICompileEntryPoint.cs`
