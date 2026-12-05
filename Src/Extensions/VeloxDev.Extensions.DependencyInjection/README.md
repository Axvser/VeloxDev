# VeloxDev.Extensions.DependencyInjection

Microsoft `Microsoft.Extensions.DependencyInjection` integration for VeloxDev compiled workflow graphs, runtime runs and compilations.

## Host registration

```csharp
builder.Services.AddVeloxDev(workflow =>
{
    workflow.GraphServices.AddSingleton<INodeReceiveBehavior, MyReceiveBehavior>();
    workflow.RuntimeServices.AddSingleton<IExecutionCheckpointStore, FileCheckpointStore>();
    workflow.CompileTimeServices.AddTransient<ICompileValidator, MyValidator>();
});

var app = builder.Build();
app.Services.UseVeloxDev();
```

The graph scope is created per tree, the run scope per `WorkflowApp.CreateRun()`, and the compile scope per `CompilerViewModel.CompileAsync`.

## Standalone

```csharp
WorkflowApp.GraphServices.AddSingleton<INodeReceiveBehavior>(new MyReceiveBehavior());
WorkflowApp.Build();

using var run = WorkflowApp.CreateRun();
await new RuntimeEngine().RunAsync(graph, run.Context, ct);
```

No registration means the container-aware helpers fall back to the standard `TreeHelper` / `NodeHelper` / `SlotHelper` / `LinkHelper` behaviour. An explicit `<THelper>` or `SetHelper` still wins.
