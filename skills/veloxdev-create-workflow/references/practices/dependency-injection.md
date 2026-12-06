# Dependency injection

`VeloxDev.Extensions.DependencyInjection` places the workflow's four service scopes on Microsoft DI. Core owns the provider interfaces and the process-wide `WorkflowServices` bridge; the extension package supplies the container implementation, the registration facade and the run-context assembly. A container is optional: every component falls back to its standard behaviour when none is attached.

## Packages and entry points

| Type | Namespace | Role |
|---|---|---|
| `AddVeloxDev` / `UseVeloxDev` | `VeloxDev.Extensions.DependencyInjection` extension methods on `IServiceCollection` / `IServiceProvider` | Register the four scope builders on a host container; attach the built provider |
| `WorkflowApp` | `VeloxDev.Extensions.DependencyInjection` | Build or attach a provider, create a run context, expose process-wide default builders |
| `WorkflowRunContext` | `VeloxDev.Extensions.DependencyInjection` | Owns a run scope together with the `RuntimeContext` it feeds |
| `WorkflowServiceConfiguration`, `WorkflowServiceBuilder`, `WorkflowRuntimeOptions` | `VeloxDev.Extensions.DependencyInjection` | Per-scope registration surface and run defaults |
| `WorkflowServices` | `VeloxDev.WorkflowSystem` | Core bridge: `Root`, `Attach`, `Detach`, `CreateScope`, `TryGet`, `SubscribeRootChanged` |
| `IWorkflowServiceProvider`, `IWorkflowServiceScope`, `IWorkflowServiceRoot`, `IGraphServiceHost`, `IRunServiceHost`, `ICompileServiceHost` | `VeloxDev.WorkflowSystem` | The provider contracts Core and components depend on |
| `WorkflowScopeKind`, `WorkflowScopeDiagnostics` | `VeloxDev.WorkflowSystem` | Scope identity and debug counters |

## Registering with a host container

```csharp
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

builder.Services.AddVeloxDev(workflow =>
{
    workflow.ApplicationServices.AddSingleton<MyClock, MySystemClock>();

    workflow.GraphServices.AddScoped<MyUserSession>();
    workflow.GraphServices.AddSingleton<INodeReceiveBehavior, MyNodeReceiveBehavior>();
    workflow.GraphServices.AddSingleton<IHelperLocator, MyHelperLocator>();
    workflow.GraphServices.AddSingleton<IBindingLocator, MyBindingLocator>();

    workflow.RuntimeServices.AddScoped<IExecutionCheckpointStore>(
        _ => new FileCheckpointStore("run.checkpoint.json"));
    workflow.RuntimeServices.AddSingleton(new WorkflowRuntimeOptions
    {
        MaxParallelBranches = 8,
        RunTimeout = TimeSpan.FromMinutes(10),
        NodeTimeout = TimeSpan.FromSeconds(30),
    });

    workflow.CompileTimeServices.AddTransient<MyCompilePolicy>();
});

var app = builder.Build();
app.Services.UseVeloxDev();          // attach the built provider
```

`AddVeloxDev` adds the registrations, a singleton `WorkflowServiceKindMap` and a singleton `IWorkflowServiceRoot`; the host still builds and owns the provider. `UseVeloxDev` reads that kind map and attaches the provider, so scope gating is active.

`WorkflowServiceBuilder` writes into the same `IServiceCollection` as the host but tags each service type with the builder's scope. It exposes `AddSingleton(instance | factory | implementation type)`, `AddScoped(factory | implementation type)`, `AddTransient(factory | implementation type)` and `Add(ServiceDescriptor)`.

| Entry | Kind map | Notes |
|---|---|---|
| `AddVeloxDev(configure)` + `UseVeloxDev()` | applied | The normal host path |
| `WorkflowApp.Attach(provider)` | not applied | External provider; every registered type becomes visible from every scope |
| `WorkflowApp.Build()` | applied to the process-wide defaults | Builds `WorkflowApp.ApplicationServices` / `RuntimeServices` / `CompileTimeServices` / `GraphServices` and attaches the result |
| `WorkflowServices.Attach(root)` | whatever the root carries | Replaces the static root without disposing the previous one |
| `WorkflowServices.Detach()` | — | Returns the root and clears the static reference; the root object is not `IDisposable` |

## Scope kinds and resolution

| Kind | Represents | Typical contents |
|---|---|---|
| `Application` | the process / host | logging, options, process-wide defaults |
| `Graph` | one tree | per-tree caches, locators, behaviours, session state |
| `Runtime` | one compiled run | gate, observer, retry, checkpoint store, timeouts, error sink, compensation |
| `Compile` | one `CompileAsync` call | compile-only caches and policies |

A registration carries its kind on the **service type**, not on the individual descriptor. Registering the same type under several builders gives it the union of those kinds.

Resolution is gated by the kind's chain:

| Resolving from | Allowed registration kinds |
|---|---|
| Application root | `Application` |
| Graph | `Graph`, `Application` |
| Runtime | `Runtime`, `Graph`, `Application` |
| Compile | `Compile`, `Graph`, `Application` |

⚙ **A type never registered through a builder is a host service and is visible from every scope.** Only builder-tagged types are gated; a plain `services.AddScoped<...>` stays ungated even when `AddVeloxDev` is used.

⚙ **A gated mismatch throws `InvalidOperationException`** (`Service 'X' is not registered for the Runtime scope.`) when the provider is asked directly. Container-helper lookups use `WorkflowBindingLookup.TryGet`, which catches that exception and treats the service as absent, so a misplaced helper/behaviour registration degrades to the standard path instead of failing the install.

⚙ **Graph-owned services are shared into run and compile scopes.** A type registered under `GraphServices` without a `RuntimeServices` or `CompileServices` registration resolves through the parent graph scope, so a run and a compile of the same tree see the same instance. Registering the same type under `RuntimeServices` as well makes the run scope resolve its own; `ApplicationServices` does not change the graph-owned rule.

⚙ **The process root resolves `Application` registrations only.** `WorkflowServices.TryGet<T>()` therefore sees application-scoped and ungated host services, not graph- or run-scoped ones.

`IWorkflowServiceScope.CreateScope(kind)` creates nested scopes; the child keeps the current scope as its parent for graph-owned deferral. The static `WorkflowServices.CreateScope(kind[, parent])` wraps the root or the parent and is what the diagnostics counters observe.

## Scope lifetimes

| Kind | Created by | Disposed by |
|---|---|---|
| Graph | `TreeDefaultViewModel` on the first `IGraphServiceHost.Services` access while a root is attached | the tree's `Close` / `Dispose` / `DisposeAsync` |
| Runtime | `WorkflowApp.CreateRun(tree)` (child of the graph scope when `tree` implements `IGraphServiceHost` and its `Services` is a scope; otherwise of the root) | `WorkflowRunContext.Dispose` / `DisposeAsync`, exactly once |
| Compile | `CompilerViewModel.CompileAsync`, from the start node's graph scope (or the root when the node has none) | the `finally` of that same call |

⚙ **The graph parent comes from `IGraphServiceHost`, not from `ITreeComponent`.** `CreateRuntimeContext` reads `(tree as IGraphServiceHost)?.Services`; a tree without that interface, or whose `Services` returns `null`, silently places the run scope under the process root. `TreeDefaultViewModel` implements it; use that class directly, or implement `IGraphServiceHost.Services` on your own `[WorkflowBuilder.Tree]` ViewModel — the generated tree does not:

```csharp
[WorkflowBuilder.Tree]
public partial class MyTree : IGraphServiceHost
{
    private IWorkflowServiceScope? graphScope;
    public MyTree() => InitializeWorkflow();

    IWorkflowServiceProvider? IGraphServiceHost.Services
        => graphScope ??= WorkflowServices.CreateScope(WorkflowScopeKind.Graph);

    protected override async Task Close(object? parameter, CancellationToken ct)
    {
        await base.Close(parameter, ct);
        graphScope?.Dispose();
        graphScope = null;
    }
}
```

⚙ **The graph scope is lazy and cached.** A tree built before the root is attached has no scope yet; the next access after attach creates it. After `Close`, `IGraphServiceHost.Services` returns `null` and the scope is disposed.

⚙ **`WorkflowApp.CreateRuntimeContext(tree)` is the advanced path.** It returns the `RuntimeContext` and leaves the run scope to the caller; `CreateRun` is the safe path because it also owns disposal.

⚙ **`WorkflowScopeDiagnostics.Snapshot` counts scopes created through `WorkflowServices.CreateScope`.** A non-zero `Live` means a tree, a run or a compilation was not disposed.

## What a run receives

`CreateRuntimeContext` builds the run scope and copies these capabilities onto the context:

| Context member | Resolved type |
|---|---|
| `Services` | the run-scoped provider itself |
| `ExecutionGate` | `IExecutionGate` |
| `Observer` | `IExecutionObserver` |
| `RetryPolicy` | `INodeRetryPolicy` |
| `ErrorSink` | `IExecutionErrorSink` |
| `Compensation` | `IExecutionCompensation` |
| `CheckpointStore` | `IExecutionCheckpointStore` |

It then reads `WorkflowRuntimeOptions` from the same scope and assigns every non-null field: `MaxParallelBranches`, `RunTimeout`, `NodeTimeout`, `NodeTimeoutPolicy`, `LogWriter`, `MaxRetainedLogs`, `HostRedirect`. These are the same capabilities the engine reads from `IRuntimeServices`; their run semantics are in [execution.md](execution.md#run-controls).

⚙ **Options only fill values that are non-null.** A null option leaves the context's own value alone, and the host may overwrite any copied value after `CreateRun` returns — an explicitly assigned context member wins.

⚙ **Configurators run last.** Every `IRuntimeContextConfigurator` in the run scope receives `Configure(context)` once, in registration order, after the capabilities and options are applied. `AddVeloxTelemetry` registers a scoped configurator this way, which is why the telemetry attachment is disposed with the run scope.

⚙ **No attached root means no run scope.** `CreateRuntimeContext` returns a bare context with `Services == null`; options and configurators are skipped, and the engine runs the linear contract with no optional behaviour.

## Compile-time services

`CompilerViewModel.CompileAsync` opens a compile scope as a child of the start node's graph scope and passes it to two places:

- the `CompileContext` handed to each `ICompileTimeAware.AttachCompileTimeContext` snapshot
- the placeholder `CompileContext` used for every `AccessAsync` edge gate

A node reads it through `(context as ICompileServiceHost)?.Services`. The scope ends with the compilation, so a service that must outlive it belongs in `GraphServices` or `ApplicationServices`.

## Component-side seams

| Seam | Registered in | Resolved | Behaviour |
|---|---|---|---|
| `IHelperLocator` | Graph, then application root | on helper install and on every graph-binding change | `LocateTree/Node/Slot/Link` returns a replacement helper; `null`, the helper itself and any `IWorkflowContainerHelper` are ignored |
| `INodeReceiveBehavior` | Graph, then application root | on node helper install / rebind | drives `ReceiveAsync`; the container node helper delegates to it |
| `ITreeBehavior`, `ISlotBehavior`, `ILinkBehavior` | Graph, then application root | on helper install / rebind | `Attach` after install, `Detach` before uninstall |
| `IBindingLocator` | Graph, then application root | when a component's `Binding` getter runs, until a located binding is cached | supplies `IGraphBindingControl`; without one the component keeps its `GraphBinding` |

⚙ **An explicit helper wins over every seam.** `[WorkflowBuilder.Node<THelper>]` or `SetHelper` installs the helper directly; the container-aware helper is not wrapped around it.

⚙ **Resolution is graph scope first, process root second.** A locator or behaviour registered only for `Runtime` or `Compile` is invisible to components; register it in `GraphServices` (per tree) or `ApplicationServices` (process-wide).

⚙ **Rebinding is generation-checked.** `GraphBinding.SetGraphHost` increments a generation and raises `Changed`; helpers re-resolve on that transition, which is how a node moved between trees picks up the new tree's graph scope. `IsCurrent(generation)` lets a stale asynchronous bind discard itself.

⚙ **Container helpers subscribe to root changes with a weak reference.** Attaching the root after components exist still rebinds them; detaching leaves them on the standard path.

## Standalone composition

For tests, tools and hosts without an `IServiceCollection` lifecycle:

```csharp
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

WorkflowApp.GraphServices.AddSingleton<INodeReceiveBehavior>(new MyNodeReceiveBehavior());
var provider = WorkflowApp.Build();       // builds and attaches the process-wide default provider

try
{
    using var run = WorkflowApp.CreateRun(tree);
    await new RuntimeEngine().RunAsync(graph, run.Context, ct);
}
finally
{
    WorkflowServices.Detach();              // clears the static root
    (provider as IDisposable)?.Dispose();   // releases the provider Build created
}
```

⚙ **The static root is process-wide; the last `Attach` wins, and replacing it does not dispose the previous root.** `Detach()` only clears the static reference: `IWorkflowServiceRoot` is not `IDisposable`, so `Detach() is IDisposable` is always false. Keep the provider that `Build()` or the host `IServiceProvider` returned and dispose that.

## Choosing a scope

| State | Scope | Reason |
|---|---|---|
| Clock, logging, process defaults | `ApplicationServices` | one instance for the process |
| Per-editor selection, per-tree cache, helper/binding locators | `GraphServices` | isolated per tree and shared with that tree's runs and compiles |
| Checkpoint store, gate, observer, retry, timeouts | `RuntimeServices` | one per run, disposed with it |
| Route table cache used only while compiling | `CompileTimeServices` | one per `CompileAsync` |
| A component helper itself | not the container | register `IHelperLocator` or a behaviour contract; do not resolve helpers from the container |

## Checks

- A service requested outside its chain throws when called directly and looks absent through a helper lookup.
- A run created without `tree`, or with a `tree` that does not implement `IGraphServiceHost`, resolves from the root, so graph-scoped state is not shared with it.
- `WorkflowScopeDiagnostics.Snapshot.Live` is zero after the tree and every `WorkflowRunContext` are disposed.
- `WorkflowApp.Attach` disables kind gating; use `AddVeloxDev` + `UseVeloxDev` when scope separation matters.
- An explicit `SetHelper`, `[WorkflowBuilder.*<THelper>]` or context member overrides whatever the container supplied.
