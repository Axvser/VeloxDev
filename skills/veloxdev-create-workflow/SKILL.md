---
name: veloxdev-create-workflow
description: Build a workflow editor in your own project with VeloxDev — reference the right package, author Tree/Node/Slot/Link ViewModels with [WorkflowBuilder], make nodes compute, compile and run PNFJ, series-parallel, DAG or cyclic graphs forwards or backwards (nested loops included) with checkpoints, idempotent effects, two-phase transactions, run/diagram snapshots, opt-in thread-pool node execution and run/node timeouts, arrange a graph automatically, scaffold and customize the canvas views with the dotnet new template packs, and extend the library at its intended seams (custom link type, connection rules, variable port sets, a workflow view adapter for another GUI; a custom sampler is covered by veloxdev-create-animation) without patching generated code. Use when building or modifying a workflow editor, graph, node canvas, or its views.
---

## Responsibility

Write **application code** against VeloxDev — from the NuGet packages, or against a checkout of this repository:

**1. The API is used the way it is meant to be used.** VeloxDev is generated code plus a component model; a few rules decide whether your code works at all, and they are listed below.

**2. Customization happens at the intended seam.** The generated members, the components the generator owns, and the adapter's behaviours each have a designated extension path.

## Default: the whole item-template suite, elastic nodes

⚙ **Start every canvas from the adapter's item-template pack and generate all seven roles: tree, node, slot, link, selector, decorator and minimap.** The decorator draws the grid and, on the attached-property packs, marks its floating top/left ruler layer `PART_RulerOverlay`; the adapter hosts the ruler below the scroll bars. The minimap is the canvas's thumbnail and navigation. The commands are in [references/practices/templates.md](references/practices/templates.md); all seven items go into one namespace. Most packs emit markup plus a thin code-behind, while Jalium emits one C# view class per item.

⚙ **The generated node view is elastic.** It is a `<Viewbox Stretch="Uniform">` over a grid pinned to the node's design size (260 × 180) on WPF, Avalonia, WinUI, WinForms and Jalium; MAUI resizes its content in code and Razor applies a CSS transform. On WPF, Avalonia, WinUI, WinForms and Jalium the outer view is sized to the node's collapsed `Size` and the inner design scales by `1/Scale`. Put added content on the design-size grid and let the container handle zoom. Each [gui reference](references/practices/gui/) carries the exact code for its framework.

⚙ **The item-template views bind `Helper.VisibleItems`, which is populated only when the tree helper was constructed with a `cellSize`.** Declare the tree with a virtualizing helper — `ContainerTreeHelper<MyTree>(200)` keeps the container seams; `TreeHelper<MyTree>(200)` replaces them — and see [the tree](references/practices/model.md#the-tree). A parameterless `[WorkflowBuilder.Tree]` helper renders an empty surface.

⚙ **`InputSlot` and `OutputSlots` are the item template's two default implementations, not a contract.** Remove them, rename them, or add your own slot properties; every slot the model exposes still has to be measured through a named control — see [Ports: the model ↔ view correspondence](references/practices/view-layer.md#ports-the-model--view-correspondence).

## Which packages

| Need | Package |
| --- | --- |
| Model, canvas math, execution engine, run/node timeouts (`RunTimeout`, `NodeTimeout`, `NodeTimeoutPolicy` on `RuntimeContext`), auto-layout | `VeloxDev.Core` |
| The canvas on screen | one adapter: `VeloxDev.WPF` · `VeloxDev.Avalonia` · `VeloxDev.WinUI` · `VeloxDev.MAUI` · `VeloxDev.WinForms` · `VeloxDev.Razor` · `VeloxDev.Jalium` |
| `Serialize()` / `Deserialize()` | `VeloxDev.Core` itself — the entry points are extension methods in `VeloxDev.Serialization` (backed by `VeloxJsonSerializer`); no extra package |
| Driving the graph from an LLM | `VeloxDev.Extensions.Agent` |
| Checkpoints, idempotent effects, two-phase transactions, component-set snapshots | `VeloxDev.Extensions.Execution` (`FileCheckpointStore`, `IdempotencyLedger`, `FileTransactionStore`, `WorkflowSnapshotEx`) |
| Saving a compiled plan | `VeloxDev.Extensions.Execution` (`CompiledGraphEx`) |
| Graph / run / compile scopes from Microsoft DI | `VeloxDev.Extensions.DependencyInjection` (`AddVeloxDev`, `tree.Services(provider)`); `WorkflowEngine`, `WorkflowRunContext` in `VeloxDev.WorkflowSystem` |
| Metrics, traces and alerts for runs | `VeloxDev.Extensions.Telemetry` (opt-in; [veloxdev-observe-workflow](../veloxdev-observe-workflow/SKILL.md) skill) |

An adapter package brings `VeloxDev.Core` in transitively. Rendering the canvas needs an adapter; using only the model and the engine needs neither.

## Install

```powershell
dotnet add package VeloxDev.Core
dotnet add package VeloxDev.WPF                        # one adapter; brings Core
dotnet add package VeloxDev.Extensions.Execution       # optional: checkpoints, idempotency, compiled-plan save
dotnet add package VeloxDev.Extensions.Agent           # optional: LLM tool surface
dotnet add package VeloxDev.Extensions.DependencyInjection # optional: DI scopes
dotnet add package VeloxDev.Extensions.Telemetry       # optional: OTLP telemetry

dotnet new install VeloxDev.WPF.Templates              # the seven-role view suite
```

Install the same version of an adapter and its template pack; they are released together.

| Package | Targets |
|---|---|
| `VeloxDev.Core` | `netstandard2.0` · `netframework4.6.1` · `netcoreapp3.0` · `net5.0` · `net10.0` · `net11.0` |
| `VeloxDev.WPF` | `netframework4.6.1` · `net5.0-windows` · `netcoreapp3.0` · `net10.0-windows` |
| `VeloxDev.Avalonia` | `netstandard2.0` · `net6.0` · `net10.0` |
| `VeloxDev.WinUI` | `net10.0-windows10.0.19041.0` |
| `VeloxDev.MAUI` | `net10.0` · `net10.0-windows10.0.19041.0` |
| `VeloxDev.WinForms` | `netframework4.6.1` · `net5.0-windows` · `netcoreapp3.0` · `net10.0-windows` |
| `VeloxDev.Razor` | `net6.0` · `net10.0` |
| `VeloxDev.Jalium` | `net10.0` |
| `VeloxDev.Extensions.*` | `netstandard2.0` · `net10.0` · `net11.0` |

⚙ **The project's target must be compatible with the package's.** A plain `net8.0` project cannot consume a `-windows` asset such as `VeloxDev.WPF`'s `net10.0-windows`; target a Windows TFM (for WPF also `net5.0-windows`, `netcoreapp3.0` or `netframework4.6.1` are available), or use the framework version the package lists.

## Code generation and language level

⚙ **Build with the .NET 8 SDK or later, and a .NET 9+ SDK for the `partial`-property form.** `LangVersion` must be C# 12 or later — the generated files use collection expressions. The workflow model samples use `[VeloxProperty] public partial …`, which needs C# 13; on a .NET 8 SDK, use the field form `[VeloxProperty] private …`.

⚙ **The analyzer ships as `VeloxDev.Core.Generator`, a dependency of `VeloxDev.Core`.** A NuGet reference to Core — directly or through an adapter — resolves it into the build. A `ProjectReference` to a checkout does not carry analyzers; add the generator explicitly there — as a package, or as a `ProjectReference` with `OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"`.

⚙ **When a generated member is missing, check in this order:** the class is `partial` → the file is in the compilation → `LangVersion` is high enough → the generator is in `ResolvedAnalyzers` (`dotnet msbuild -getItem:Analyzer`). `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` writes the generated sources; a class outside the compilation, or behind a false preprocessor branch, is skipped.

## The model in sixty seconds

⚙ **Namespaces:** `VeloxDev.WorkflowSystem` (model, `WorkflowBuilder`, helpers, `WorkflowEngine`, `WorkflowCompileRequest`, `WorkflowCompileOptions`, `ICompileEntryPoint`, `WorkflowRunOptions`, `ExecutionThreading`, `WorkflowRunContext`, `RuntimeOptions`), `VeloxDev.WorkflowSystem.StandardEx` (`Standard*` operations, `tree.Fork`, `node.GetWorldAnchor()` / `GetWorldSize()`, `Locate()`), `VeloxDev.WorkflowSystem.Input` (the input family), `VeloxDev.WorkflowSystem.Transactions` (`WorkflowTransaction`, `ITransactionStore`, `ITransactionResourceResolver`), `VeloxDev.WorkflowSystem.Snapshots` (`WorkflowSnapshot`, `SnapshotRestoreOptions`, `DefaultComponentFactory`), `VeloxDev.Core.WorkflowSystem.CompilerEx` (`CompileRole`, `CompiledGraph`, `GraphPlan`, `RuntimeContext`, `ExecutionCheckpoint`, `IExecutionCheckpointStore`, `IIdempotentTaskContext`, `IdempotencyLedger`), `VeloxDev.Serialization` (`Serialize()` / `Deserialize()`, `WorkflowSnapshotEx`, `FileCheckpointStore`, `FileTransactionStore`, `[Archivable]` / `[Archive]`), `VeloxDev.MVVM` (`[VeloxProperty]` / `[VeloxCommand]`), `VeloxDev.AI` (`[SlotSelectors]`, `[AgentContext]`).

- A **Tree** owns `Nodes`, `Links`, `LinksMap` and a `CanvasLayout`. Nodes own **Slots**; a slot is a sender or a receiver; two slots wired together are a **Link**.
- Every component is a `partial` class split in two: a **ViewModel** holding identity, state and geometry, and a **Helper** holding behaviour. `[WorkflowBuilder.Node<MyNodeHelper>]` generates the ViewModel half; you write the helper.
- **A slot channel says how many connections it accepts** — `OneTarget` / `OneSource` / `MultipleBoth` / … The sender is checked when the drag starts; receiver capability and `ValidateConnection` are checked when the pointer is released, and `StandardCheckConnection` checks both ends.
- **A connection drag has a live preview.** `WorkflowInput.For(tree)` carries `ConnectionSender`, `PreviewReceiver`, `PreviewState` and `PreviewCheck`; the adapters feed the candidate slot on every pointer move, and the tree's `VirtualLink` (as `IConnectionPreviewLink`) publishes the stage a link view paints. `StandardCheckConnection(sender, receiver)` is the pure rule set behind it.
- **Every structural mutation is an undoable command** — create, connect (with any channel cleanup), disconnect, delete and `SetSelector` build one `ActionPair` and go through `Submit`; a pointer drag commits one step per gesture, and `SetChannel` joins its link removals into one atomic pair.
- **Anchor and Size getters return `Scale`-collapsed coordinates.** The fields store world coordinates; the getters return `world ÷ Scale`.
- **A compiled fan-out runs concurrently.** One ready batch drives its branches with interleaved async operations, each with its own `BranchRuntimeContext`; [execution.md](references/practices/execution.md#fan-out) carries the branch-isolation rule and the `MaxParallelBranches` cap.

## Where to read next

| You are about to… | Read |
| --- | --- |
| Write a node, slot, link or tree ViewModel | [references/practices/model.md](references/practices/model.md) |
| Make a node actually compute something | [references/practices/execution.md](references/practices/execution.md) |
| Run a chain, or ask "what would this node output?" | [references/practices/execution.md](references/practices/execution.md) |
| Compile SP, DAG or cyclic graphs, or replace the compiler/executor/driver/analyzer | [references/practices/general-graphs.md](references/practices/general-graphs.md) |
| Save a checkpoint, retry safely, or bound a run/node | [references/practices/execution.md](references/practices/execution.md#run-controls) |
| Commit an external side effect exactly once with recovery | [references/practices/execution.md](references/practices/execution.md#two-phase-transactions-for-external-effects) |
| Snapshot a run or a whole editable diagram, then restore it | [references/practices/execution.md](references/practices/execution.md#snapshots) |
| Run node bodies on the thread pool | [references/practices/execution.md](references/practices/execution.md) |
| Register graph / run / compile services with Microsoft DI | [references/practices/dependency-injection.md](references/practices/dependency-injection.md) |
| Export metrics/traces or wire alerts | the [veloxdev-observe-workflow](../veloxdev-observe-workflow/SKILL.md) skill |
| Save and restore a graph, or save a compiled plan | [references/practices/model.md](references/practices/model.md#serialization) |
| Arrange nodes automatically | [references/practices/layout.md](references/practices/layout.md) |
| Scaffold the whole canvas view layer (all seven roles) with `dotnet new` | [references/practices/templates.md](references/practices/templates.md) |
| Customize or debug those views | [references/practices/view-layer.md](references/practices/view-layer.md), then `practices/gui/<your-gui>.md` |
| React to zoom, panning, or links that do not line up | [references/practices/canvas-math.md](references/practices/canvas-math.md) |
| Paint a red/green connection preview while a drag is in progress | [references/practices/model.md](references/practices/model.md#the-connection-preview) |
| Take over the wheel, or scroll the surface from your own handler | [references/practices/view-layer.md](references/practices/view-layer.md#wheel-and-scrolling) |
| Hear pointer/key input, or resolve the component under the pointer | [references/practices/input.md](references/practices/input.md), [references/practices/view-layer.md](references/practices/view-layer.md#how-the-surface-picks-a-link) |
| Create a node by dragging a tool from a toolbox onto the canvas | [references/practices/toolbox-drop.md](references/practices/toolbox-drop.md) |
| Select several nodes with Alt-drag, drag the group frame, or delete / fork the selection | [references/practices/node-selection.md](references/practices/node-selection.md) |
| Write or debug the WinForms XAML **workflow surface** (behaviors, parts, `ViewPool`, previews) | [references/practices/gui/winforms-xaml.md](references/practices/gui/winforms-xaml.md) |
| Write WinForms XAML UI, styles, triggers, resources, themes, visuals or animations | the companion `easel-build-winforms-xaml-ui` skill (distributed with Easel) |
| Support a GUI that has no adapter | [references/practices/new-adapter.md](references/practices/new-adapter.md) |
| Drive the graph from an LLM | [../veloxdev-drive-workflow-with-ai/SKILL.md](../veloxdev-drive-workflow-with-ai/SKILL.md) |

Open your GUI's reference alongside whichever of the above you are reading — it carries that framework's attached properties, extension points and template defaults.

| GUI | Reference |
| --- | --- |
| WPF | [references/practices/gui/wpf.md](references/practices/gui/wpf.md) |
| Avalonia | [references/practices/gui/avalonia.md](references/practices/gui/avalonia.md) |
| WinUI 3 / Windows App SDK | [references/practices/gui/winui.md](references/practices/gui/winui.md) |
| .NET MAUI | [references/practices/gui/maui.md](references/practices/gui/maui.md) |
| Windows Forms | [workflow surface](references/practices/gui/winforms.md) · companion `easel-build-winforms-xaml-ui` skill |
| Blazor / Razor | [references/practices/gui/razor.md](references/practices/gui/razor.md) |
| Jalium | [references/practices/gui/jalium.md](references/practices/gui/jalium.md) |

## The rules that decide whether your code works

⚙ **Mark every component class `partial`.** Every generator — `[VeloxProperty]`, `[VeloxCommand]`, `[WorkflowBuilder.*]`, `[Tick]` — matches on the `partial` modifier. `[VeloxProperty]` members also have their own diagnostics (`VELOX_MVVM_PROP*`); the other generators report nothing at the class level, so a missing `partial` produces no file and no warning.

⚙ **Call `InitializeWorkflow()` from your own constructor.** The generator emits the method but no constructor.

⚙ **Write geometry through the property setter.** `node.Anchor = new Anchor(x, y, layer)` and `node.Size = new Size(w, h)` notify the spatial index and the views; call `MarkDirty()` (or use `SetAnchorCommand` / `MoveCommand`) when the deferred pass must re-virtualize. The getters return collapsed copies at any zoom other than 1.

⚙ **Change a slot's channel with `slot.SetChannelCommand.Execute(channel)`.** The generated slot property owns its slot instance; the setter installs and uninstalls the slot's lifecycle.

⚙ **A slot's `Anchor` begins as `(NaN, NaN, 0)`.** Core never computes it. A GUI measures the named port control and writes the anchor, and a link whose endpoints are unmeasured draws nothing until that measurement lands. See [Ports: the model ↔ view correspondence](references/practices/view-layer.md#ports-the-model--view-correspondence).

⚙ **Send structural mutations through `Submit`.** `tree.SubmitCommand.Execute(pair)` or `tree.GetHelper().Submit(pair)` is what records an undo entry and notifies the tree's observers.

⚙ **Treat `PreviewValidating` as advisory.** It runs for candidates the framework already accepts; `e.Reject(message)` reddens that candidate for this drag. The release-time `ITreeEvents.Connecting` veto and `ValidateConnection` are the final decision.

⚙ **Turn virtualization on with a `cellSize` constructor** — `TreeHelper<T>(cellSize)` or `ContainerTreeHelper<T>(cellSize)`. The parameterless helper keeps virtualization off (`VisibleItems` stays empty); the `cellSize` overload enables the spatial map and starts the `"TreeHelper"` tick loop. Defaults: grid cell `200`, static prefetch range `0` (disabled); `TreeHelper<T>(cellSize, prefetchRange)` / `ContainerTreeHelper<T>(cellSize, prefetchRange)` set both explicitly. Pan and minimap prefetch targets still widen their query regions when the static range is `0`.

⚙ **A compiled fan-out is concurrent and branch-isolated.** Each branch receives its own `BranchRuntimeContext`: `Input`, `Result`, `Seed`, redirect state and report level are branch-private; identity, logs, the blackboard and the output table are shared. Branches interleave at await points; in the default `Inline` threading they do not run in parallel on pool threads. Use `RuntimeContext.MaxParallelBranches` or `WorkflowRunOptions.MaxParallelBranches` to cap a batch; `ExecutionThreading.ThreadPool` opts node bodies onto the thread pool ([execution.md](references/practices/execution.md#fan-out)).

## Customizing on top of VeloxDev

VeloxDev is meant to be extended, and each of these is the seam the library expects you to use.

| You want to… | The seam |
| --- | --- |
| Give a node behaviour | your own `NodeHelper<T>` overriding `ReceiveAsync`; the generated `OnCompileValidateEdge` / `OnRuntimeValidateEdge` partials for the edge gate |
| Answer engine signals without implementing `IEngineSignalHandler` | the helper's `INodeFreeMode` entries (`ValidateEdgeAsync`, `ResolveRedirectAsync`, `GetRouteTableAsync`, `ResolveRouteKeyAsync`, `GetJoinPolicy`, `GetLoopPolicy`, `OnPipelineObservedAsync`); the component's handler is asked first, the helper second |
| Use your own link type | override `TreeHelper.CreateLink` |
| Constrain what may connect | override `TreeHelper.ValidateConnection(sender, receiver)` |
| Constrain a candidate for one drag only | subscribe `WorkflowInput.PreviewValidating` and call `e.Reject(message)` |
| Give a node a variable number of ports | `SlotEnumerator<TSlot>` plus an `ISlotProvider` named by `[SlotSelectors]` |
| Change how a node looks | the GUI's node view, generated by the item templates and then edited |
| Add a property that changes with the theme | `[ThemeConfig]` — see the theme skill |
| Animate a value VeloxDev cannot interpolate | `ISampler` for a type, or `ISampleable` on your own type — see the animation skill |
| Intercept a member without editing it | `[AspectOriented]` plus `Aop()` — see the aspects skill |
| Put a periodic view concern on a timer | `[Tick]` on your helper, the way `TreeHelper` does |
| Supply helpers, behaviours or bindings from a container | `IHelperLocator` / behaviour contracts / `IBindingLocator` — [references/practices/dependency-injection.md](references/practices/dependency-injection.md) |
| Run on a GUI that has no adapter | write one — [references/practices/new-adapter.md](references/practices/new-adapter.md) |
| Let an LLM operate the graph | a `WorkflowAgentScope` on the tree |
| Arrange a graph | `node.Arrange(...)` against the tree's `IWorkflowLayoutSolver` — [references/practices/layout.md](references/practices/layout.md) |

## Checking your work

The behaviour that matters is visual and interactive, so check it in a running app:

⚙ Drag a node, drag a slot onto another slot, pan and zoom until the pointer stays under what you grabbed, then save and reload the graph. During the slot drag, the candidate under the pointer shows the preview state and the rubber band carries its `ValidTarget` / `InvalidTarget` stage; a candidate your `PreviewValidating` rejects turns red without cancelling the drag.

⚙ **Test at a deep zoom, not at 100%.** The checklist is in [Checking your views](references/practices/view-layer.md#checking-your-views).

⚙ **Check the port correspondence before calling a view done.** Every slot the node model can connect is measured through a named control on that node's view. The item template fills the standard pair; a node type with more slots establishes the same correspondence for each. An unmeasured slot usually draws nothing (the render-ready gate rejects `NaN`); only a view that skips the gate draws a link at the wrong place.

⚙ When something does not work, check in this order: `partial` on the class → `InitializeWorkflow()` called → the tree helper was constructed with a `cellSize` (is `VisibleItems` empty?) → the slot's channel permits the connection → the slot has been measured (is the anchor still `NaN`?) → the view is bound to the right property.

⚙ If you are working against a checkout rather than NuGet, `Examples/Workflow/Common/Lib` is a working node library to compare against — a controller, a dynamic router, a python worker, a timer and an agent message node — and `Examples/Workflow/<GUI> Trimmed/Demo` is a complete, minimal editor on your GUI. (Blazor's folder is `Examples/Workflow/Blazor Trimmed/Demo` — named after the platform, not the adapter — and Avalonia's demo is nested one level deeper: `Examples/Workflow/Avalonia Trimmed/Demo/Demo`.) `Src/Core/VeloxDev.Core/WorkflowSystem/` holds the model and `Src/Adapters/VeloxDev.<GUI>/` the view layer.

⚙ **The `"Trimmed"` in those folder names means *minimal demo*** — the minimal feature set, not the publish setting (the Jalium demo also enables `PublishTrimmed` and `TrimMode=full`). `VeloxDev.Core`'s `net10.0` and `net11.0` targets set `IsAotCompatible=true` and its agent surface is reflection-free.

## When something goes wrong

Read the symptom first, then the pitfall file. Each file records a failure the repository has actually hit, the rule it violates, and the fix.

| Symptom | Read |
| --- | --- |
| Links are invisible, or attach to the wrong point | [references/pitfalls/geometry-and-viewport.md](references/pitfalls/geometry-and-viewport.md) |
| A node drag or a zoom writes to the wrong place, or the camera drifts | [references/pitfalls/geometry-and-viewport.md](references/pitfalls/geometry-and-viewport.md) |
| A toolbox drop or its preview is offset at zoom | [references/pitfalls/geometry-and-viewport.md](references/pitfalls/geometry-and-viewport.md) |
| A connection succeeds but no link appears, or the channel rejects unexpectedly | [references/pitfalls/model-and-connections.md](references/pitfalls/model-and-connections.md) |
| Undo misses a change, or the AI and the GUI disagree about the graph | [references/pitfalls/model-and-connections.md](references/pitfalls/model-and-connections.md) |
| A node produces nothing during a compiled run | [references/pitfalls/execution.md](references/pitfalls/execution.md) |
| A fan-out branch sees stale data, or branches unexpectedly share state | [references/pitfalls/execution.md](references/pitfalls/execution.md) |
| A reroute or reverse query never reaches its target | [references/pitfalls/execution.md](references/pitfalls/execution.md) |
| A retry repeats an external effect | [references/pitfalls/execution.md](references/pitfalls/execution.md) |
| A snapshot restore activates the wrong type, or a helper/undo state is missing | [references/pitfalls/execution.md](references/pitfalls/execution.md) |
| A 2PC transaction rolls back after it committed | [references/pitfalls/execution.md](references/pitfalls/execution.md) |
| A thread-pooled node touches the UI from the wrong thread | [references/pitfalls/execution.md](references/pitfalls/execution.md) |
| A timed-out node keeps running | [references/pitfalls/execution.md](references/pitfalls/execution.md) |
| Two workers overwrite a checkpoint | [references/pitfalls/execution.md](references/pitfalls/execution.md) |
| The canvas does not pan, or a link swallows every gesture | [references/pitfalls/geometry-and-viewport.md](references/pitfalls/geometry-and-viewport.md) |
| A palette drag cancels over a node, or a WPF tool row does not start a drag | [references/pitfalls/view-and-input.md](references/pitfalls/view-and-input.md) |
| Dragging the minimap clears a node multi-selection | [references/pitfalls/view-and-input.md](references/pitfalls/view-and-input.md) |
| The wheel scrolls the wrong thing, or a key chord does not reach the tree | [references/pitfalls/view-and-input.md](references/pitfalls/view-and-input.md) |
| A generated view does not build, or its siblings cannot be found | [references/pitfalls/templates.md](references/pitfalls/templates.md) |
