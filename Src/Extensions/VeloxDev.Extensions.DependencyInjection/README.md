# VeloxDev.Extensions.DependencyInjection

Microsoft `Microsoft.Extensions.DependencyInjection` integration for VeloxDev workflow trees: composition, tree binding and the graph, run and compile scopes.

## Composition

```csharp
var services = new ServiceCollection();
services.AddVeloxDev(workflow =>
{
    workflow.GraphServices.AddSingleton<INodeReceiveBehavior, MyReceiveBehavior>();
    workflow.RuntimeServices.AddSingleton<IExecutionCheckpointStore, FileCheckpointStore>();
    workflow.CompileTimeServices.AddTransient<ICompileValidator, MyValidator>();
});

using var provider = services.BuildServiceProvider();
```

## Binding a tree

```csharp
using var tree = new TreeDefaultViewModel();
tree.Services(provider);

var graphs = await WorkflowEngine.CompileAsync(tree);
using var run = WorkflowRunContext.Create(tree);
var outcome = await new RuntimeEngine().RunAsync(graphs[0], run.Context);
```

The graph scope is created per bound tree, the run scope per `WorkflowRunContext.Create(tree)`, and the compile scope per `CompileAsync` entry. Entry nodes implement `ICompileEntryPoint`; the generated `InitializeWorkflow` registers them, and `CompileAsync(tree)` compiles every registered entry mounted on the tree. Every tree binds its own container; different trees can bind different providers.

## Standalone

```csharp
WorkflowApp.GraphServices.AddSingleton<INodeReceiveBehavior>(new MyReceiveBehavior());

using var provider = WorkflowApp.Build();
using var tree = new TreeDefaultViewModel();
tree.Services(provider);
```

No registration means the container-aware helpers fall back to the standard `TreeHelper` / `NodeHelper` / `SlotHelper` / `LinkHelper` behaviour. An explicit `<THelper>` or `SetHelper` still wins.
