# VeloxDev.Extensions.DependencyInjection — 扩展

## 宿主注册

```csharp
builder.Services.AddVeloxDev(workflow =>
{
    workflow.GraphServices.AddSingleton<INodeReceiveBehavior, MyNodeBehavior>();
    workflow.RuntimeServices.AddSingleton<IExecutionCheckpointStore, FileCheckpointStore>();
    workflow.CompileTimeServices.AddTransient<IMyCompileService, MyCompileService>();
});

var app = builder.Build();
app.Services.UseVeloxDev();
```

`AddVeloxDev` 只注册三组 builder 与 `IWorkflowServiceRoot`；容器仍由宿主构建并持有。`UseVeloxDev` 把构建后的 provider 接到 `WorkflowServices`。

## 无宿主 / 测试

```csharp
WorkflowApp.GraphServices.AddSingleton<INodeReceiveBehavior>(new MyBehavior());
WorkflowApp.Build();

using var run = WorkflowApp.CreateRun();
await new RuntimeEngine().RunAsync(graph, run.Context, ct);
```

测试结束用 `WorkflowServices.Detach()`；每个测试创建独立 provider，避免静态 root 串台。

## 新增图级行为

1. 实现 `INodeReceiveBehavior`（节点驱动）或 `ITreeBehavior` / `ISlotBehavior` / `ILinkBehavior`（安装/卸载钩子）。
2. 在 `GraphServices` 注册；register 为 scoped 时每个 graph scope 一份，singleton 则全局共享。
3. 不注册时容器 Helper 调用标准基类，行为与无 DI 一致。

节点行为在首次 `ReceiveAsync` 时解析；如果节点在树外被驱动，provider 退回 `WorkflowServices.Root`。需要图级隔离时先 `tree.GetHelper().CreateNode(node)` 再驱动。

## 显式优先

- `[WorkflowBuilder.Node<MyHelper>]` / `SetHelper` 覆盖容器 Helper。
- `context.Observer = ...`、`context.CheckpointStore = ...` 等显式属性覆盖 Run scope 填入的值。
- 自定义 `IRuntimeContext` 只需实现节点实际读取的组合接口；要可选能力时实现 `IRuntimeServices`，或让 DI 工厂填入 `RuntimeContext`。

## 不要做

- 不要从容器解析整个 `INodeHelper` / `ITreeHelper`：会与容器 Helper 形成循环；只注册 behavior 契约。
- 不要把持有组件的 Helper 注册为 singleton；Helper 本身由生成组件创建。
- 不要在 Helper 的每个方法里查找服务：Tree/Slot/Link 在 Install 解析一次，Node 在首次驱动解析一次。
