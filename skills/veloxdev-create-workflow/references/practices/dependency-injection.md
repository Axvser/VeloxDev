# Dependency injection

`VeloxDev.Extensions.DependencyInjection` places the workflow's four service scopes on Microsoft DI. Core owns the provider interfaces, the tree binder and the compile/run facade; the extension package supplies the container implementation and the registration facade. A container is optional: every component falls back to its standard behaviour when none is bound.

`ContainerTreeHelper` is the graph scope's host and the single forwarding entry. A tree component does not need to implement `IGraphServiceHost`; the resolver falls back to `tree.GetHelper()`. Only `Container*Helper` forward — an explicit plain helper (or `SetHelper` with one) remains pure OOP.

## Packages and entry points

| Type | Namespace | Role |
|---|---|---|
| `AddVeloxDev` | `VeloxDev.Extensions.DependencyInjection` extension method on `IServiceCollection` | Register the four scope builders, the kind map and the `IWorkflowServiceRoot` singleton |
| `Services(provider)` | `VeloxDev.Extensions.DependencyInjection` extension method on `ITreeComponent` | Resolve the provider's root and bind it to the tree |
| `Services(root)` | `VeloxDev.WorkflowSystem` extension method on `ITreeComponent` | Bind an `IWorkflowServiceRoot` from a non-Microsoft container |
| `WorkflowApp` | `VeloxDev.Extensions.DependencyInjection` | Expose process-wide default builders; `Build()` returns the default provider |
| `WorkflowEngine`, `ICompileEntryPoint`, `CompileEntryPointRegistry`, `WorkflowCompileOptions`, `WorkflowCompilationException` | `VeloxDev.WorkflowSystem` | Compile registered entry points into graphs |
| `WorkflowRunContext`, `RuntimeOptions` | `VeloxDev.WorkflowSystem` | Own a run scope together with the `RuntimeContext` it feeds |
| `WorkflowServiceConfiguration`, `WorkflowServiceBuilder` | `VeloxDev.Extensions.DependencyInjection` | Per-scope registration surface |
| `IWorkflowServiceProvider`, `IWorkflowServiceScope`, `IWorkflowServiceRoot`, `IWorkflowServiceBinder`, `IGraphServiceHost`, `IRunServiceHost`, `ICompileServiceHost` | `VeloxDev.WorkflowSystem` | The provider contracts Core and components depend on |
| `ITreeScopeHandler` / `ITreeScopeEvents`, `INodeScopeHandler` / `INodeScopeEvents`, `ISlotScopeHandler` / `ISlotScopeEvents`, `ILinkScopeHandler` / `ILinkScopeEvents`, `IInputScopeHandler`, `IWorkflowScopeLifecycleHandler` | `VeloxDev.WorkflowSystem` | Forwarded customization and event surfaces |
| `WorkflowScopeKind`, `WorkflowScopeDiagnostics` | `VeloxDev.WorkflowSystem` | Scope identity and debug counters |

## Composing and binding

```csharp
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

var services = new ServiceCollection();
services.AddVeloxDev(workflow =>
{
    workflow.ApplicationServices.AddSingleton<MyClock, MySystemClock>();

    workflow.GraphServices.AddScoped<MyUserSession, MyUserSession>();
    workflow.GraphServices.AddSingleton<ITreeScopeHandler, MyTreeRules>();
    workflow.GraphServices.AddSingleton<INodeScopeEvents, AuditEvents>();
    workflow.GraphServices.AddSingleton<IHelperLocator, MyHelperLocator>();
    workflow.GraphServices.AddSingleton<IBindingLocator, MyBindingLocator>();

    workflow.RuntimeServices.AddScoped<INodeScopeHandler, RunSandbox>();
    workflow.RuntimeServices.AddScoped<IExecutionCheckpointStore>(
        _ => new FileCheckpointStore("run.checkpoint.json"));

    workflow.CompileTimeServices.AddTransient<MyCompilePolicy, MyCompilePolicy>();
});

using var provider = services.BuildServiceProvider();

using var tree = new TreeDefaultViewModel();
tree.Services(provider);
```

`AddVeloxDev` registers a singleton kind map and a singleton `IWorkflowServiceRoot`. `tree.Services(provider)` resolves that root and calls `IWorkflowServiceBinder` on the tree or its helper. Bind every tree: there is no process-wide root, so an unbound tree has no container context. Different trees may bind different providers, and rebinding a tree replaces its graph scope.

| Entry | Kind map | Notes |
|---|---|---|
| `AddVeloxDev(configure)` + `tree.Services(provider)` | applied | The normal path; bind each tree once |
| `WorkflowApp.Build()` + `tree.Services(provider)` | applied to the process-wide defaults | Builds the static default builders' provider; the caller disposes it |
| `tree.Services(provider)` twice | applied | Rebinding replaces the graph scope; the old scope is disposed |

`WorkflowServiceBuilder` writes into the same `IServiceCollection` as the host but tags each service type with the builder's scope. It exposes `AddSingleton(instance | factory | implementation type)`, `AddScoped(factory | implementation type)`, `AddTransient(factory | implementation type)` and `Add(ServiceDescriptor)`.

## Scope kinds and resolution

| Kind | Represents | Typical contents |
|---|---|---|
| `Application` | the process / host | logging, options, process-wide defaults |
| `Graph` | one tree | per-tree caches, locators, handler arrays, session state |
| `Runtime` | one compiled run | gate, observer, retry, checkpoint store, timeouts, error sink, compensation, per-run execution handlers |
| `Compile` | one `CompileAsync` call | compile-only caches and policies |

A registration carries its kind on the **service type**, not on the individual descriptor. **A type belongs to exactly one kind**: registering it under a second builder throws in `AddVeloxDev`. Multiple registrations under the same kind form that scope's handler chain in registration order.

Resolution is gated by the kind's chain:

| Resolving from | Allowed registration kinds |
|---|---|
| Application root | `Application` |
| Graph | `Graph`, `Application` |
| Runtime | `Runtime`, `Graph`, `Application` |
| Compile | `Compile`, `Graph`, `Application` |

⚙ **A type never registered through a builder is a host service and is visible from every scope.** Only builder-tagged types are gated; a plain `services.AddScoped<...>` stays ungated even when `AddVeloxDev` is used.

⚙ **A gated mismatch throws `InvalidOperationException`** when the provider is asked directly. Container-helper lookups catch that and treat the service as absent, so a misplaced registration degrades to the standard path.

⚙ **`IEnumerable<T>` is gated by its element type.** A scope that cannot see `T` gets an empty array instead of every registered instance; a graph-owned `T` defers to the parent graph scope, so runs and compiles share the tree's handler instances.

⚙ **The provider root resolves `Application` registrations only.** `provider.GetRequiredService<IWorkflowServiceRoot>()` therefore sees application-scoped and ungated host services, not graph- or run-scoped ones.

`IWorkflowServiceScope.CreateScope(kind)` creates nested scopes; the child keeps the current scope as its parent for graph-owned deferral. The DI package wraps root and child creation, and `WorkflowScopeDiagnostics.Snapshot` observes those scopes.

## Scope lifetimes

| Kind | Created by | Disposed by |
|---|---|---|
| Graph | the tree's `Services` on first access after binding (locked) | the tree's close / helper `Uninstall` |
| Runtime | `WorkflowRunContext.Create(tree)` (child of the tree's graph scope) | `WorkflowRunContext.Dispose` / `DisposeAsync`, exactly once |
| Compile | `CompilerViewModel.CompileAsync`, from the start node's graph scope | the `finally` of that same call |

⚙ **The graph parent comes from the tree component, then the tree helper.** `WorkflowRunContext.Create`, `CompilerViewModel.CompileAsync` and `WorkflowBindingResolver.HostOf` read `tree as IGraphServiceHost ?? tree.GetHelper() as IGraphServiceHost`. A generated `[WorkflowBuilder.Tree]` needs no interface — its helper is the container-aware host — while `TreeDefaultViewModel` owns its scope directly.

⚙ **The graph scope is lazy, cached and thread-safe.** Binding a tree that already has components notifies them through `Changed`; the scope itself is created on the next access. Rebinding disposes the old scope and clears handler caches before the new root is used.

⚙ **Helper replacement is a scope boundary.** A container tree helper raises `Changed` and clears `IsAttached` before disposal; mounted components rebind through `IContainerScopeParticipant`. The new container helper rebinds every mounted component on install. Replacing it with a plain `TreeHelper` stops forwarding.

⚙ **`WorkflowRunContext.Create(tree)` owns the run scope.** Pair it with `WorkflowEngine.RunAsync(graph, context, ct)`; dispose the context after the run.

⚙ **`WorkflowScopeDiagnostics.Snapshot` counts the scopes the DI package creates.** A non-zero `Live` means a tree, a run or a compilation was not disposed.

## Forwarding surfaces

Method surfaces use a continuation; event surfaces use a dispatcher subscription.

| Component | Method handlers | Event handlers |
|---|---|---|
| Tree | `ITreeScopeHandler` (`CreateLink`, `CreateVirtualLink`, `CreateNode`, `SetPointer`, `SetPointerPosition`, `Virtualize`, `ValidateConnection`, `SendConnection`, `ReceiveConnection`, `ResetVirtualLink`, `Submit`, `Redo`, `Undo`, `ClearHistory`, `MarkDirty`) | `ITreeScopeEvents` (node/link/visible-set changes, `Connecting`, `Connected`) |
| Node | `INodeScopeHandler` (`ReceiveAsync`, `BroadcastAsync`, `ReverseBroadcastAsync`, `CreateSlot`, `Move`, `MoveBy`, `SetAnchor`, `SetSize`, `Delete`) | `INodeScopeEvents` (slot changes, moving/resizing/deleting phases) |
| Slot | `ISlotScopeHandler` (`SetChannel`, `UpdateState`, `SendConnection`, `ReceiveConnection`, `Delete`) | `ISlotScopeEvents` (target/source changes, channel phases) |
| Link | `ILinkScopeHandler` (`SetCurve`, `Contains`, `Delete`) | `ILinkScopeEvents` (`CurveChanged`) |
| All | `IWorkflowScopeLifecycleHandler` (`Installed`, `Uninstalling`, `Closing`, `CloseAsync`, `Closed`) | `IInputScopeHandler` (pointer and key) |

⚙ **Method chains are built once per helper and provider.** A handler that calls `next` decorates; one that does not short-circuits. The terminal always calls the standard `base` method, so no recursion is possible.

⚙ **No handlers means no subscription and no chain.** The hot `ReceiveAsync` path returns the cached completed task and allocates nothing.

⚙ **Execution handlers resolve run → compile → graph.** `ReceiveAsync` reads `IRunServiceHost` from the context; edge validation is the `CompileValidateEdge` / `RuntimeValidateEdge` signal, not a scope chain. Event surfaces are graph-lifetime only.

⚙ **Event subscriptions are removed in `Closing`.** After the scope is disposed no handler is called; a dispatcher loops the current handler array, so handler-count changes do not require resubscription.

⚙ **`IWorkflowLayoutSolver` is resolved from the graph scope.** An explicitly assigned `LayoutSolver` wins over it.

⚙ **Overflow policies (`ISurfaceOverflowRegionDetector`, `ISurfaceOverflowHandler`) resolve from the graph scope through `WorkflowInput.OverflowRegionDetector` / `WorkflowInput.OverflowHandler`.** Register them with `configuration.GraphServices.AddSingleton<ISurfaceOverflowRegionDetector, ...>()` / `AddSingleton<ISurfaceOverflowHandler, ...>()`; an explicitly assigned property wins and missing registrations fall back to the default detector/handler. `WorkflowSelection` and `WorkflowInput` are per-tree runtime state and are not registered as DI services.

⚙ **Capabilities are not forwarding surfaces.** `INodeMoveEvents`, `INodeDeltaMove` and `ITreePointerTarget` stay on the helper; they exist to avoid allocations, not to customize. `IConditionalSlotRegistry` also stays on the helper; its `Register` / `Unregister` are virtual so a derived helper can change how providers are stored.

## Compile and run

```csharp
var graphs = await WorkflowEngine.CompileAsync(tree);
using var run = WorkflowRunContext.Create(tree);
var outcome = await WorkflowEngine.RunAsync(graphs[0], run.Context, ct);
```

- `CompileAsync(tree)` compiles every registered entry mounted on the tree and returns `IReadOnlyList<CompiledGraph>`.
- Entry nodes implement the empty `ICompileEntryPoint` marker. The generated `InitializeWorkflow` registers them with `CompileEntryPointRegistry`; the state defaults to closed and is controlled by `OpenEntryPoint()` / `CloseEntryPoint()`.

```csharp
using VeloxDev.WorkflowSystem;

[WorkflowBuilder.Node]
public partial class StartNode : ICompileEntryPoint
{
    public StartNode() => InitializeWorkflow();
}

// After the node is mounted in the tree:
startNode.OpenEntryPoint();
var graphs = await WorkflowEngine.CompileAsync(tree);
```
- A `Parent` change moves the entry to the new tree's open table without changing its open state.
- `CompileAsync(IReadOnlyList<INodeComponent>)` compiles the entry points among an explicit batch instead of reading the tree's registry.
- `WorkflowEngine.RunAsync` drives one graph in the run scope owned by `WorkflowRunContext`.
- A missing entry and compilation failures throw `WorkflowCompilationException`; inspect `Errors`.
- `WorkflowCompileOptions.RouteKeyResolver` overrides the compiler's `ResolveRouteKey(null)` probe; `ConfigureContext` runs on every `CompileContext` before it reaches a node or edge gate.

## What a run receives

`WorkflowRunContext.Create` builds the run scope and copies these capabilities onto the context:

| Context member | Resolved type |
|---|---|
| `Services` | the run-scoped provider itself |
| `ExecutionGate` | `IExecutionGate` |
| `Observer` | `IExecutionObserver` |
| `RetryPolicy` | `INodeRetryPolicy` |
| `ErrorSink` | `IExecutionErrorSink` |
| `Compensation` | `IExecutionCompensation` |
| `CheckpointStore` | `IExecutionCheckpointStore` |
| `Transactions` / `TransactionsEnabled` | `TransactionOptions` + `ITransactionStore` (coordinator created only when both are present and enabled; `ITransactionResourceResolver` is passed into it for recovery) |

It then reads `RuntimeOptions` from the same scope and assigns every non-null field: `MaxParallelBranches`, `RunTimeout`, `NodeTimeout`, `NodeTimeoutPolicy`, `CompensationTimeout`, `LogWriter`, `MaxRetainedLogs`, `HostRedirect`. These are the same capabilities the engine reads from `IRuntimeServices`; their run semantics are in [execution.md](execution.md#run-controls).

⚙ **Options only fill values that are non-null.** A null option leaves the context's own value alone, and the host may overwrite any copied value after `Create` returns — an explicitly assigned context member wins.

⚙ **Configurators run last.** Every `IRuntimeContextConfigurator` in the run scope receives `Configure(context)` once, in registration order, after the capabilities and options are applied. `AddVeloxTelemetry` registers a scoped configurator this way, which is why the telemetry attachment is disposed with the run scope.

⚙ **General graph seams resolve per scope.** `IPlanCompiler` / `IPlanCompilerFactory` / `IGraphAnalyzer` resolve from the Compile scope; `IPlanExecutor` / `IPlanExecutorFactory` / `INodeDriver` / `IJoinPolicy` / `ILoopPolicy` from the Run scope. `AddVeloxDev` / `WorkflowApp` register the factories, analyzer, topology builder and node driver before host `configure`, so a host registration wins; `IPlanCompiler`, `IPlanExecutor`, `IJoinPolicy`, `ILoopPolicy` and `ICompensator` are fallbacks the engine uses when nothing is registered. See [execution.md — Replace the engine parts](execution.md#replace-the-engine-parts).

⚙ **No bound tree means no run scope.** `WorkflowRunContext.Create()` returns a bare context with `Services == null`; options and configurators are skipped, and the engine runs the linear contract with no optional behaviour.

⚙ **Snapshot restore and 2PC have their own registrations.** `GraphServices` carries `IComponentFactory` (default `DefaultComponentFactory` from `VeloxDev.WorkflowSystem.Snapshots`; override with your own factory or register the component types it should construct). `RuntimeServices` carries `ITransactionStore` and `TransactionOptions { Enabled = true }` (both in `VeloxDev.WorkflowSystem.Transactions`); both are required for the run to get a coordinator. A durable store whose records enlist resources also needs an `ITransactionResourceResolver` in `RuntimeServices`, or recovery refuses to start. The snapshot API also accepts a factory explicitly, so a headless host needs no container.

## Compile-time services

`CompilerViewModel.CompileAsync` opens a compile scope as a child of the start node's graph scope and passes it to two places:

- the `CompileContext` carried by each `NodeCompiled` observation
- the placeholder `CompileContext` used for every `CompileValidateEdge` edge gate

A node reads it through `(context as ICompileServiceHost)?.Services`. The scope ends with the compilation, so a service that must outlive it belongs in `GraphServices` or `ApplicationServices`.

## Component-side seams

| Seam | Registered in | Resolved | Behaviour |
|---|---|---|---|
| `IHelperLocator` | Graph | on helper install and on every graph-binding change | `LocateTree/Node/Slot/Link` returns a replacement helper; `null`, the helper itself and any `IWorkflowContainerHelper` are ignored |
| `ITreeScopeHandler` / `INodeScopeHandler` / `ISlotScopeHandler` / `ILinkScopeHandler` | Graph (node execution may also be Runtime) | on helper install / rebind; execution per call from the context's scope | method continuation |
| `ITreeScopeEvents` / `INodeScopeEvents` / `ISlotScopeEvents` / `ILinkScopeEvents` / `IInputScopeHandler` | Graph | on helper install / rebind | event dispatcher |
| `IWorkflowScopeLifecycleHandler` | Graph | on install / rebind / close | lifecycle hooks |
| `IBindingLocator` | Graph | when a component's `Binding` getter runs, until a located binding is cached | supplies `IGraphBindingControl`; without one the component keeps its `GraphBinding` |
| legacy `INodeReceiveBehavior` / `ITreeBehavior` / `ISlotBehavior` / `ILinkBehavior` | Graph | on helper install / rebind | kept as compatibility paths; the new interfaces win |

⚙ **An explicit plain helper bypasses the container seams.** `[WorkflowBuilder.Node<THelper>]` with a non-container helper, or `SetHelper` with one, installs that helper directly; the container-aware helper is not wrapped around it, so no handler is resolved. Derive from `ContainerNodeHelper` (or the other `Container*Helper` types) to keep forwarding.

⚙ **Resolution is graph scope only.** Components without a mounted tree have no container context; application-scoped locators are visible through a bound tree's graph scope, not as a global fallback.

⚙ **Rebinding is generation-checked.** `GraphBinding.SetGraphHost` increments a generation and raises `Changed`; helpers re-resolve on that transition, which is how a node moved between trees picks up the new tree's graph scope. `IsCurrent(generation)` lets a stale asynchronous bind discard itself.

⚙ **Container helpers follow the tree binding.** Binding after components exist re-applies their binding and locators; disposing the tree releases the graph scope.

## Agent-side seams

`WorkflowAgentScope` resolves its optional seams from the same graph scope (tree as `IGraphServiceHost`, otherwise its helper). Register them with the ordinary `GraphServices.Add*` calls.

| Seam | Scope | Behaviour |
|---|---|---|
| `IAgentToolProvider` | Graph | materialized into the scope's custom-tool groups on first toolkit/prompt build; tracked wrapping, budgets and sub-agent grants apply |
| `IWorkflowTreeValidator` | Graph | unioned with the process-wide `WorkflowValidation` registry, after the structural checks |
| `IAgentPipelineStage` | Graph | appended after the framework's four stages |
| `ISkillSource` | Graph | added by `SetSkills(...)` after the explicit sources; `SetSkills()` with no argument attaches only these host-supplied sources |
| `IAgentMediaTranscoder` | Graph or Application | fills `AgentMediaOptions.Transcoder` when `CreateMediaOptions` is given options with none |
| `IAgentPermissionJudge` | Graph | consulted only when no rule matched and the required permission bits are held |
| `IAgentSynchronizationContextProvider` | Graph | supplies the context tool calls marshal onto when `SetSynchronizationContext` was not called; wins over the tree and scope captured contexts |
| `IAgentArtifactSink` | Graph | handles `SaveArtifact` when no explicit sink was set with `SetArtifactSink` / `SetArtifactDirectory` |
| `AgentConfigViewModel` / `IAgentConfigStore` | Graph | host-registered config instance or scope-owned default, plus its load/save strategy; loaded once when the scope resolves `Config` (`CreateAgent` does this eagerly) |
| `IAgentSelectionHandler` / `IAgentConfirmationHandler` | Graph | register `RequestSelection` / `RequestConfirmation` when no explicit handler was set |
| `IAgentContextProviderFactory` | Graph | added by `CreateContextProviders` after explicit factories |
| `IWorkflowLoader` | Graph or Application | used by `LoadWorkflow` when no explicit loader was set |
| `ISubAgentAgentFactory` | Graph | used by the parameterless `SetSubAgents()` |

⚙ **Bind before the first toolkit, prompt or `Pipeline` access.** Those resolve and cache their seams once; binding the tree afterwards does not fill them in.

⚙ **Config resolves from the graph scope.** A host that registers an `AgentConfigViewModel` shares that same object with DI services; otherwise the scope creates one. `IAgentConfigStore.Load()` runs once when the scope resolves `Config` and `Save()` runs on every configuration mutation; when a graph scope is bound and no store is registered, `FileAgentConfigStore` writes `./veloxdev/workflow/config.agent.json` under the application base directory. Explicit `SetSelectionHandler(null)` / `SetConfirmationHandler(null)` mean "remove", not "fall back to the graph scope".

⚙ **Agent-started compiled runs open a run scope.** `WorkflowRunContext.Create(tree)` supplies `RuntimeServices` capabilities to `RunCompiledWorkflow` / `StartCompiledWorkflow`; `SetLogWriter` and `SetSessionConfiguration` still run after it and win.

## Standalone composition

For tests, tools and hosts without an `IServiceCollection` lifecycle:

```csharp
using System;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

WorkflowApp.GraphServices.AddSingleton<INodeScopeHandler>(new MyNodeHandler());
var provider = WorkflowApp.Build();          // returns IServiceProvider; cast to IDisposable to dispose

using var tree = new TreeDefaultViewModel();
tree.Services(provider);

using var run = WorkflowRunContext.Create(tree);
await WorkflowEngine.RunAsync(graph, run.Context, ct);

if (provider is IDisposable disposable) disposable.Dispose();
```

⚙ **`WorkflowApp.Build()` returns the provider; it does not bind any tree.** Bind each tree with `tree.Services(provider)`, and dispose the provider yourself. The returned static type is `IServiceProvider`, so dispose it through `as IDisposable` rather than `using`.

## Choosing a scope

| State | Scope | Reason |
|---|---|---|
| Clock, logging, process defaults | `ApplicationServices` | one instance for the process |
| Per-editor selection, per-tree cache, helper/binding locators, event handlers | `GraphServices` | isolated per tree and shared with that tree's runs and compiles |
| Component factory for snapshot restore, configured components/helpers | `GraphServices` | one activation policy per tree/editor |
| Per-run execution handler, checkpoint store, gate, observer, retry, timeouts | `RuntimeServices` | one per run, disposed with it |
| Transaction store, options and resource resolver | `RuntimeServices` | durability belongs to the run |
| Route table cache used only while compiling | `CompileTimeServices` | one per `CompileAsync` |
| A component helper itself | not the container | register `IHelperLocator` or a handler contract; do not resolve helpers from the container |

## Checks

- A type cannot be registered under two scope kinds; `AddVeloxDev` throws.
- `IEnumerable<T>` resolves empty when the element type is outside the current scope chain.
- A run created without a tree has no services; there is no process-wide fallback.
- `WorkflowScopeDiagnostics.Snapshot.Live` is zero after the tree and every `WorkflowRunContext` are disposed.
- Bind every tree with `tree.Services(provider)`; an unbound tree silently uses the standard behaviour.
- A tree passed to `CompileAsync(tree)` has at least one registered `ICompileEntryPoint` whose `OpenEntryPoint()` was called.
- An explicit `SetHelper`, `[WorkflowBuilder.*<THelper>]` or context member overrides whatever the container supplied.
- A closed tree has no handler subscriptions and no handler callbacks.
