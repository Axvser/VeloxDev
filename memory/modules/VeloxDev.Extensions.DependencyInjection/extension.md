# VeloxDev.Extensions.DependencyInjection — 扩展

## 宿主注册

```csharp
builder.Services.AddVeloxDev(workflow =>
{
    workflow.GraphServices.AddSingleton<ITreeScopeHandler, MyTreeRules>();
    workflow.GraphServices.AddSingleton<INodeScopeEvents, AuditEvents>();
    workflow.GraphServices.AddScoped<IInputScopeHandler, InputTrace>();
    workflow.RuntimeServices.AddScoped<INodeScopeHandler, RunSandbox>();
});

var app = builder.Build();
app.Services.UseVeloxDev();
```

`AddVeloxDev` 注册四组 builder、`WorkflowServiceKindMap` 和 `IWorkflowServiceRoot`；容器仍由宿主构建。`UseVeloxDev` 把构建后的 provider 接到 `WorkflowServices`。

## 新增一个转发面

1. 在 `WorkflowSystem/Hosting/Handlers/` 下对应家族的文件加接口：方法面带 `next` continuation，事件面用无 `next` 的订阅方法；再给一个 `…Base` 默认转发/空实现。
2. 在 `WorkflowScopeChains` 加预组合方法（方法面）或 dispatcher（事件面）。
3. 在 `ContainerTreeHelper` / `ContainerNodeHelper` / `ContainerSlotHelper` / `ContainerLinkHelper` 的 override 里查 handler 数：0 直接 `base`，非 0 走链/dispatcher。
4. 事件面在 `Ensure…Subscriptions` 里按家族订阅，`Closing` 里解绑；方法面在 `ClearChains` 里清缓存。
5. 加 forwarding 测试：handler 生效、无 handler 走 base、显式 Helper 不转发。

## 官方做法

- 一个契约一个家族；同一 kind 的多次注册形成链。跨 kind 注册同一类型会在 `AddVeloxDev` 抛错。
- 组件侧 seam（`ITreeScopeHandler`、`INodeScopeHandler`、各事件、`IInputScopeHandler`、`IWorkflowScopeLifecycleHandler`）放 `GraphServices`。`RuntimeServices` 只用于 `INodeScopeHandler` 的 per-run 执行覆盖。
- `ReceiveAsync` / `AccessAsync` 的 handler 调 `next` 才是装饰；不调就是短路。
- 事件 handler 只订阅一次/组件；`Close` 时由容器 Helper 解绑。
- 布局用 `IWorkflowLayoutSolver` 服务，不写 handler。

## 错的捷径

- 不要从容器解析 `INodeHelper` / `ITreeHelper` 本身；容器 Helper 只认 handler 契约，返回容器 Helper 会被当成递归忽略。
- 不要指望 `GraphServices.AddSingleton<IHelperLocator>` 之后仍能拿到图级 handler；locator 返回的是普通 Helper，会整体退出转发管线。
- 不要用 `IEnumerable<T>` 自行枚举 scope；门禁按元素类型过滤且 graph-owned 会向父 scope 延迟，直接拿 `provider.GetService` 会绕过这条规则。
- 不要把有状态 handler 注册成 Singleton 却依赖 graph-scoped 服务；它会在首次解析的树里被永久捕获。
- 不要在 `Closing` 之后继续调用 handler；容器 Helper 已在 `Closing` 解绑事件并随后释放 scope。

## 无宿主 / 测试

```csharp
WorkflowApp.GraphServices.AddSingleton<INodeScopeHandler>(new MyHandler());
var provider = WorkflowApp.Build();

using var run = WorkflowApp.CreateRun(tree);
await new RuntimeEngine().RunAsync(graph, run.Context, ct);
```

测试结束用 `WorkflowServices.Detach()`；每个测试独立 provider，避免静态 root 串台。
