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

`AddVeloxDev` 把四组 builder 交给 `configure`，并注册 `WorkflowServiceKindMap` 与 `IWorkflowServiceRoot` 单例；同一 collection 上重复调用会复用已注册的 kind map 与 root。`tree.Services(provider)` 解析该单例并交给树或 Helper；每个树绑定自己的 provider，进程内可并存多个容器。绑定前已安装的组件会在 `Changed` 后重新解析 handler 与 helper；已关闭的树不能再绑定。

Agent 扩展包复用同一个 graph scope，不另建 scope：注册 `IAgentToolProvider`、`IWorkflowTreeValidator`、`IAgentPipelineStage`、交互 handler 等沿用上面的 `GraphServices.Add*`。清单见 [`VeloxDev.Extensions.Agent/dependency-injection.md`](../VeloxDev.Extensions.Agent/dependency-injection.md)。

## 编译与运行

```csharp
var graphs = await WorkflowEngine.CompileAsync(tree);
using var run = WorkflowRunContext.Create(tree);
var outcome = await new RuntimeEngine().RunAsync(graphs[0], run.Context);
```

- `WorkflowEngine` 属于 Core，直接返回 `IReadOnlyList<CompiledGraph>`。
- tree 重载编译 `CompileEntryPointRegistry.SnapshotAsync(tree)` 的有效表；node 重载接收 `IReadOnlyList<INodeComponent>`，直接求值并编译 `IsEntryPoint()` 为 true 的项。
- `IsEntryPoint()` 的结果按树缓存；状态变化但父树未变时调 `CompileEntryPointRegistry.NotifyChangedAsync(node)`。
- 入口节点实现 `ICompileEntryPoint`；生成器沿类与基链识别，并在 `InitializeWorkflow` 里登记。
- 手动运行用 `using var run = WorkflowRunContext.Create(tree);` 配 `RuntimeEngine.RunAsync(graph, run.Context, ct)`。
- 编译失败或无入口抛 `WorkflowCompilationException`，错误在 `Errors` 列表。
- `WorkflowCompileOptions` 的 `RouteKeyResolver`、`ConfigureContext` 经 `WorkflowCompileRequest` 传给计划编译器。
- 计划接缝在各自的 scope 里覆盖：Compile 的 `IPlanCompiler` / `IPlanCompilerFactory` / `IGraphAnalyzer` / `IGraphTopologyBuilder`，Runtime 的 `IPlanExecutor` / `IPlanExecutorFactory` / `INodeDriver` / `IJoinPolicy` / `ILoopPolicy`；直接注册胜过工厂。
- 节点级补偿是 `ICompensator`（组件或 helper 实现），不是 DI 服务；`IExecutionCompensation` 仍是整轮宿主回调。
- 快照还原的默认 `IComponentFactory` 在 Graph scope；覆盖就 `workflow.GraphServices.AddSingleton<IComponentFactory, MyFactory>()`。还原时也可直接把工厂传给 `WorkflowSnapshotEx.Restore`。
- 2PC 在 run scope：`workflow.RuntimeServices.AddSingleton<ITransactionStore>(new FileTransactionStore(root))` + `workflow.RuntimeServices.AddSingleton(new TransactionOptions { Enabled = true })`；缺一项就没有协调器。
- 线程池是 per-run 选项（`WorkflowRunOptions.Threading`），不是 DI 注册；DI 的 `RuntimeOptions` 只管运行默认值。

## 新增一个转发面

1. 在 `WorkflowSystem/Hosting/Handlers/` 下对应家族的文件加接口：方法面带 `next` continuation，事件面用无 `next` 的订阅方法；再给一个 `…Base` 默认转发/空实现。
2. 在 `WorkflowScopeChains` 加预组合方法（方法面）或 dispatcher（事件面）。
3. 在 `ContainerTreeHelper` / `ContainerNodeHelper` / `ContainerSlotHelper` / `ContainerLinkHelper` 的 override 里查 handler 数：0 直接 `base`，非 0 走链/dispatcher。
4. 事件面在 `Ensure…Subscriptions` 里按家族订阅，`Closing` 里解绑；方法面在 `ClearChains` 里清缓存。
5. 加 forwarding 测试：handler 生效、无 handler 走 base、显式 Helper 不转发。

## 官方做法

- 一个契约一个家族；同一 kind 的多次注册形成链。跨 kind 注册同一类型会在 `AddVeloxDev` 抛错。
- 组件侧 seam（`ITreeScopeHandler`、`INodeScopeHandler`、各事件、`IInputScopeHandler`、`IWorkflowScopeLifecycleHandler`）放 `GraphServices`。`RuntimeServices` 只用于 `INodeScopeHandler` 的 per-run 执行覆盖。
- `ReceiveAsync` 的 handler 调 `next` 才是装饰；不调就是短路。
- 事件 handler 只订阅一次/组件；`Close` 时由容器 Helper 解绑。
- 布局用 `IWorkflowLayoutSolver` 服务，不写 handler。

## 错的捷径

- 不要从容器解析 `INodeHelper` / `ITreeHelper` 本身；容器 Helper 只认 handler 契约，返回容器 Helper 会被当成递归忽略。
- 不要指望 `GraphServices.AddSingleton<IHelperLocator>` 之后仍能拿到图级 handler；locator 返回的是普通 Helper，会整体退出转发管线。
- 不要用 `IEnumerable<T>` 自行枚举 scope；门禁按元素类型过滤且 graph-owned 会向父 scope 延迟，直接拿 `provider.GetService` 会绕过这条规则。
- 不要把有状态 handler 注册成 Singleton 却依赖 graph-scoped 服务；它会在首次解析的树里被永久捕获。
- 不要在 `Closing` 之后继续调用 handler；容器 Helper 已在 `Closing` 解绑事件并随后释放 scope。
- 未挂树、未绑定的组件没有容器上下文；application locator 只通过已绑定的 graph scope 可见。
- 重绑同一棵树会释放旧 graph scope 并按新 provider 重建；不要把重绑当成热替换而不处理旧 scope 资源。
- 不要让入口节点绕过生成的 `InitializeWorkflow`：`CompileAsync(tree)` 只读登记表，未登记的入口不会被编译；显式批次重载可传节点。

## 无宿主 / 测试

```csharp
WorkflowApp.GraphServices.AddSingleton<INodeScopeHandler>(new MyHandler());
using var provider = WorkflowApp.Build();

using var tree = new TreeDefaultViewModel();
tree.Services(provider);
using var run = WorkflowRunContext.Create(tree);
await new RuntimeEngine().RunAsync(graph, run.Context, ct);
```

测试各自建 provider 并绑定自己的树；没有共享静态状态需要清理。
