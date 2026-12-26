# VeloxDev.Extensions.DependencyInjection — 扩展

## 组合与绑定

```csharp
var services = new ServiceCollection();
services.AddVeloxDev(workflow =>
{
    workflow.GraphServices.AddSingleton<ITreeScopeHandler, MyTreeRules>();
    workflow.GraphServices.AddSingleton<INodeScopeEvents, AuditEvents>();
    workflow.GraphServices.AddScoped<IInputScopeHandler, InputTrace>();
    workflow.RuntimeServices.AddScoped<INodeScopeHandler, RunSandbox>();
});
using var provider = services.BuildServiceProvider();

using var tree = new TreeDefaultViewModel();
tree.Services(provider);
```

`AddVeloxDev` 把四组 builder 交给 `configure`，并注册默认实现、`WorkflowServiceKindMap` 与 `IWorkflowServiceRoot` 单例；同一 collection 上重复调用会复用已注册的 kind map 与 root。`tree.Services(provider)` 解析该单例并交给树或 Helper；每个树绑定自己的 provider，进程内可并存多个容器。绑定前已安装的组件会在 `Changed` 后重新解析 handler 与 helper；已关闭的树不能再绑定。

Agent 扩展包复用同一个 graph scope，不另建 scope：注册 `IAgentToolProvider`、`IWorkflowTreeValidator`、`IAgentPipelineStage`、交互 handler 等沿用上面的 `GraphServices.Add*`。清单见 [`VeloxDev.Extensions.Agent/dependency-injection.md`](../VeloxDev.Extensions.Agent/dependency-injection.md)。

## 编译与运行

```csharp
var graphs = await WorkflowEngine.CompileAsync(tree);
using var run = WorkflowRunContext.Create(tree);
var outcome = await WorkflowEngine.RunAsync(graphs[0], run.Context, CancellationToken.None);
```

- `WorkflowEngine` 属于 Core，直接返回 `IReadOnlyList<CompiledGraph>`。
- tree 重载编译 `CompileEntryPointRegistry.SnapshotAsync(tree)` 的 open 表；node 重载接收 `IReadOnlyList<INodeComponent>`，只编译批次中已 open 的项。
- 入口默认 closed；`OpenEntryPoint` / `CloseEntryPoint` 显式改状态，`Parent` 变化只迁移表项，不求值用户代码。
- 入口节点实现 `ICompileEntryPoint`；生成器沿类与基链识别，并在 `InitializeWorkflow` 里登记。
- 手动运行用 `using var run = WorkflowRunContext.Create(tree);` 配 `WorkflowEngine.RunAsync(graph, run.Context, ct)`。
- 编译失败或无入口抛 `WorkflowCompilationException`，错误在 `Errors` 列表。
- `WorkflowCompileOptions` 的 `RouteKeyResolver`、`ConfigureContext` 直接交给计划编译器；`CompilePlanRequest` 上显式设置的同名值优先。
- 计划接缝在各自的 scope 里覆盖：Compile 的 `IPlanCompiler` / `IPlanCompilerFactory` / `IGraphAnalyzer` / `IGraphTopologyBuilder`，Runtime 的 `IPlanExecutor` / `IPlanExecutorFactory` / `INodeDriver` / `IJoinPolicy` / `ILoopPolicy`；直接注册胜过工厂。
- 节点级补偿是 `ICompensator`（组件或 helper 实现），不是 DI 服务；`IExecutionCompensation` 仍是整轮宿主回调。
- 快照还原的默认 `IComponentFactory` 在 Graph scope；覆盖就 `workflow.GraphServices.AddSingleton<IComponentFactory, MyFactory>()`。还原时也可直接把工厂传给 `WorkflowSnapshotRestorer.Restore`。
- 2PC 在 run scope：`workflow.RuntimeServices.AddSingleton<ITransactionStore>(new FileTransactionStore(root))` + `workflow.RuntimeServices.AddSingleton(new TransactionOptions { Enabled = true })`；缺一项就没有协调器。
- 线程池是 per-run 选项（`WorkflowRunOptions.Threading`），不是 DI 注册；DI 的 `RuntimeOptions` 只管运行默认值。

## 新增一个转发面

1. 在 `WorkflowSystem/Hosting/Handlers/` 下对应家族的文件加接口：方法面带 `next` continuation，事件面用无 `next` 的订阅方法；再给一个 `…Base` 默认转发/空实现。
2. 在 `WorkflowScopeHandlers` 加对应列表属性，并更新构造、`Empty` 与 `Resolve`；事件面在对应 `Container*Helper` 里加订阅与循环分发，方法面在 `WorkflowScopeChains` 加预组合方法。
3. 在 `ContainerTreeHelper` / `ContainerNodeHelper` / `ContainerSlotHelper` / `ContainerLinkHelper` 的 override 里查 handler 数：0 直接 `base`，非 0 走链/dispatcher。
4. 事件面在 `Ensure…Subscriptions` 里按家族订阅，`Closing` 里解绑；方法面在 `ClearChains` 里清缓存。
5. 加 forwarding 测试：handler 生效、无 handler 走 base、显式 Helper 不转发。

## 官方做法

- 一个契约一个家族；同一 kind 的多次注册形成链。跨 kind 注册同一类型会在注册时抛错。
- 组件侧 seam（`ITreeScopeHandler`、`INodeScopeHandler`、各事件、`IInputScopeHandler`、`IWorkflowScopeLifecycleHandler`）放 `GraphServices`。run scope 的转发覆盖目前只作用于 `ContainerNodeHelper.ReceiveAsync` 的 `INodeScopeHandler`；其他运行期契约（observer、retry、checkpoint、transaction、`RuntimeOptions`…）同样放 `RuntimeServices`。
- `ReceiveAsync` 的 handler 调 `next` 才是装饰；不调就是短路。
- 事件 handler 只订阅一次/组件；`Close` 时由容器 Helper 解绑。
- 布局用 `IWorkflowLayoutSolver` 服务，不写 handler；显式 `LayoutSolver` 属性优先。
- 溢出检测/加工策略用 `GraphServices.AddSingleton<ISurfaceOverflowRegionDetector/ISurfaceOverflowHandler>`；`WorkflowInput` 自动从 graph scope 解析，显式 `OverflowRegionDetector` / `OverflowHandler` 属性覆盖容器注册。不要尝试把 `WorkflowSelection` 或 `WorkflowInput` 注册为服务：它们是每树运行时状态。

## 错的捷径

- 不要把 `INodeHelper` / `ITreeHelper` 注册到容器或由 locator 返回容器 Helper：locator 返回的普通 Helper 会经 `SetHelper` 整体替换容器 Helper、退出转发管线；返回 `IWorkflowContainerHelper` 则被当作递归忽略。
- 不要绕过 `IWorkflowServiceScope` 直接对宿主 `IServiceProvider` 取 `IEnumerable<T>`：门禁在 scope 的 `GetService` 上按元素类型过滤，且 graph-owned 元素向父 graph scope 延迟。
- 不要把有状态 handler 注册成 Singleton 却依赖 graph-scoped 服务；它会在首次解析它的树里被永久捕获。
- 不要在 `Closing` 之后继续调用 handler；容器 Helper 已在 `Closing` 解绑事件并随后释放 scope。
- 未挂树、未绑定的组件没有容器上下文；application locator 只通过已绑定的 graph scope 可见。
- 重绑同一棵树会释放旧 graph scope 并按新 provider 重建；不要把重绑当成热替换而不处理旧 scope 资源。
- 不要让入口节点绕过生成的 `InitializeWorkflow`：`CompileAsync(tree)` 与批次重载只读登记表 / open 状态，未登记或未 open 的入口不会被编译；需要编译单个任意节点时用 `CompileAsync(node, role)`。

## 无宿主 / 测试

```csharp
WorkflowApp.GraphServices.AddSingleton<INodeScopeHandler>(new MyHandler());
using var provider = WorkflowApp.Build();

using var tree = new TreeDefaultViewModel();
tree.Services(provider);
using var run = WorkflowRunContext.Create(tree);
await WorkflowEngine.RunAsync(graph, run.Context, ct);
```

`WorkflowApp` 的默认容器是静态集合，进程内共享、没有清理入口；测试大多用新的 `ServiceCollection` + `AddVeloxDev`，并因静态的诊断计数器而标 `[DoNotParallelize]`、在 `[TestCleanup]` 调 `WorkflowScopeDiagnostics.Reset()`。
