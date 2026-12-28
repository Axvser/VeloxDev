# The model side — Tree, Node, Slot, Link

Everything here is in `VeloxDev.Core`, namespace `VeloxDev.WorkflowSystem` (plus `VeloxDev.WorkflowSystem.StandardEx` for the standard operations — `StandardSendConnection`, `StandardCheckConnection`, `GetWorldAnchor` / `GetWorldSize`, the undo helpers). `WorkflowEngine`, `WorkflowCompileRequest` and `WorkflowCompileOptions` are also in `VeloxDev.WorkflowSystem`; the plan and runtime types (`CompileRole`, `CompiledGraph`, `RuntimeContext`) are in `VeloxDev.Core.WorkflowSystem.CompilerEx`. No UI framework is involved.

## The four components

| Component | Attribute | Owns | Helper base |
|---|---|---|---|
| Tree | `[WorkflowBuilder.Tree<THelper>]` | `Layout`, `Nodes`, `Links`, `LinksMap`, `VirtualLink` | `TreeHelper<T>` |
| Node | `[WorkflowBuilder.Node<THelper>]` | `Anchor`, `Size`, `Parent`, `Slots` | `NodeHelper<T>` |
| Slot | `[WorkflowBuilder.Slot<THelper>]` | `Anchor`, `Channel`, `State`, `Parent`, `Targets`, `Sources` | `SlotHelper<T>` |
| Link | `[WorkflowBuilder.Link<THelper>]` | `Sender`, `Receiver`, `IsVisible` | `LinkHelper<T>` |

```csharp
[WorkflowBuilder.Node<TickerHelper>]
public partial class TickerNode
{
    public TickerNode() => InitializeWorkflow();

    [VeloxProperty] public partial SlotDefaultViewModel OutputSlot { get; set; }
}

public class TickerHelper : NodeHelper<TickerNode>
{
    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
        => Task.FromResult<object?>("tick");
}
```

⚙ **Every generic parameter is the Helper type, constrained `where T : I<Kind>Helper, new()`.** The generic form names your Helper; the non-generic form exists and uses the container-aware default helper.

⚙ **The class is `partial`, carries the attribute, and calls `InitializeWorkflow()` from its own constructor.** The generator emits no constructor.

⚙ **The attributes take no arguments.** The transient drag link is created by `TreeHelper<T>.CreateVirtualLink()`; override it or register an `ITreeScopeHandler` that overrides `CreateVirtualLink`. Both endpoints default to `SlotDefaultViewModel`.

Geometry defaults for a node come from `[DefaultAnchor(h, v, layer)]` / `[DefaultSize(w, h)]` on the class.

## A first working graph

Two nodes, one connection, one compile, one run. The node's `[VeloxProperty]` slot properties are created by the generator, so mounting the node is what puts its slots in the tree.

```csharp
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

[WorkflowBuilder.Tree]
public partial class MyTree
{
    public MyTree() => InitializeWorkflow();
}

[WorkflowBuilder.Node<MyNodeHelper>]
public partial class MyNode
{
    public MyNode() => InitializeWorkflow();

    [VeloxProperty] public partial SlotDefaultViewModel InputSlot { get; set; }
    [VeloxProperty] public partial SlotDefaultViewModel OutputSlot { get; set; }
}

public class MyNodeHelper : NodeHelper<MyNode>
{
    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
        => Task.FromResult<object?>(context.Input.Value);
}

public static class Program
{
    public static async Task Main()
    {
        // 1. Tree and nodes. CreateNode mounts each node; the tree owns it from then on.
        var tree = new MyTree();
        var source = new MyNode { Anchor = new Anchor(60, 60, 0) };
        var sink = new MyNode { Anchor = new Anchor(420, 60, 0) };
        tree.GetHelper().CreateNode(source);
        tree.GetHelper().CreateNode(sink);

        // 2. Channels. OneTarget / OneSource is the pair the demo graphs use.
        source.OutputSlot.SetChannelCommand.Execute(SlotChannel.OneTarget);
        sink.InputSlot.SetChannelCommand.Execute(SlotChannel.OneSource);

        // 3. Connect: send from the sender, receive at the receiver.
        tree.GetHelper().SendConnection(source.OutputSlot);
        tree.GetHelper().ReceiveConnection(sink.InputSlot);

        // 4. Compile from the node the run starts at, then drive the plan.
        var graph = (await WorkflowEngine.CompileAsync(source, CompileRole.Root))[0];
        var session = new RuntimeContext { Seed = "seed" };
        await WorkflowEngine.RunAsync(graph, session, CancellationToken.None);
    }
}
```

This graph-only tree uses the non-generic `[WorkflowBuilder.Tree]` helper (virtualization off). A tree that puts the item-template views on screen needs the virtualizing helper described under [The tree](#the-tree).

⚙ **Mount every node before connecting it.** `CreateNode` sets the node's `Parent`, and a slot whose node is not in a tree cannot send or receive.

⚙ **Compile from the node the run starts at.** `CompileRole.Root` compiles the reachable sub-graph into one `GraphPlan`; `RunAsync` drives it and writes the last node's output to `session.Result`. Every mode — PNFJ, SP, DAG, cyclic — takes this same path; see [The execution engine](execution.md) and [General graphs](general-graphs.md).

⚙ **A node reads `context.Input`.** One declared input arrives as `Input.Value`; a join is a `NodeInput` whose `Arrivals` (and `TryGetNode` / `TryGetEdge`) cover the active sources. The run seed goes in `RuntimeContext.Seed`, and the final payload comes out in `RuntimeContext.Result`.

The slot and link declarations are equally small — the non-generic attributes use the container-aware default helper:

```csharp
[WorkflowBuilder.Slot]
public partial class MySlot
{
    public MySlot() => InitializeWorkflow();
}

[WorkflowBuilder.Link]
public partial class MyLink
{
    public MyLink() => InitializeWorkflow();
}
```

The container-aware default tree helper hosts the graph scope itself. A tree whose helper is a plain non-container helper (explicit or replaced) and still needs graph-scoped dependency-injection services implements `IGraphServiceHost` itself — see [scope lifetimes](dependency-injection.md#scope-lifetimes).

## What the generator emits

Into `{ClassName}.g.cs`, for any of the four kinds:

```csharp
private I<Kind>Helper workflowHelper = new <T>();
public virtual I<Kind>Helper Helper { get; protected set; }
public string RuntimeId { get; protected set; } = Guid.NewGuid().ToString("N");

protected virtual void EnsureComponentHelper() { … }     // swap in a different helper type
protected virtual void InitializeWorkflowCore() { … }   // per-kind state
public virtual I<Kind>Helper GetHelper() => Helper;
public virtual void InitializeWorkflow() { … }          // idempotent; three guard flags
public virtual void SetHelper(I<Kind>Helper helper) { … }  // uninstalls the old helper
```

⚙ The generated class implements `INodeComponent` (or the Tree/Slot/Link interface), `IWorkflowBindingHost`, and `IRuntimeIdentifiable`; a node also implements `IEngineSignalHandler`. Each generated component exposes `Binding` (`IGraphBinding`), `BindingResolved`, and the `OnBindingCreated` / `OnGraphBindingChanged` partial hooks.

⚙ **`InitializeWorkflow()` is idempotent** — calling it from both a base and a derived constructor is safe.

⚙ **`RuntimeId` has a `protected` setter**, so serialization treats it as a computed member that never reaches JSON; it is regenerated on load.

Commands are generated lazily, one cached field per command:

| Kind | Commands |
|---|---|
| Tree | `CreateNodeCommand`, `SetPointerCommand`, `ResetVirtualLinkCommand`, `SendConnectionCommand`, `ReceiveConnectionCommand`, `SubmitCommand`, `UndoCommand`, `RedoCommand`, `CloseCommand` |
| Node | `MoveCommand`, `SetAnchorCommand`, `SetSizeCommand`, `CreateSlotCommand`, `DeleteCommand`, `ReceiveCommand`, `BroadcastCommand`, `ReverseBroadcastCommand`, `CloseCommand` |
| Slot | `SetChannelCommand`, `SendConnectionCommand`, `ReceiveConnectionCommand`, `DeleteCommand`, `CloseCommand` |
| Link | `DeleteCommand`, `CloseCommand` |

⚙ **`CloseCommand` is on all four, and it comes from `IWorkflowComponent`.** It terminates that component's in-flight tasks and is what a view's closing path runs.

Each command forwards to a `protected virtual Task Xxx(object?, CancellationToken)` handler you may override; the default forwards to the helper.

⚙ **The generated handlers are `virtual`.** You override them; there is no separate declaration to fill in.

### Declaring slots on a node

Two shapes, and the compiler tells you which is which:

```csharp
[VeloxProperty] public partial SlotDefaultViewModel InputSlot { get; set; }              // one slot
[VeloxProperty] public partial SlotEnumerator<SlotDefaultViewModel> OutputSlots { get; set; }  // a fan-out set
```

⚙ **A slot property is written as `[VeloxProperty] public partial T X { get; set; }`.** The generator synthesises the backing field as `_camelCase` and `InitializeWorkflowCore` references that exact name.

⚙ The setter carries the lifecycle: assigning a slot runs `OnSlotComponentRemoved(old)` / `OnSlotComponentAdded(value)`, and assigning a `SlotEnumerator` uninstalls the old one and installs the new one against the node.

`InitializeWorkflowCore` registers each slot property against the node by its **backing field**, because the node is not in a tree yet.

⚙ **`InputSlot` and `OutputSlots` are the item template's two default implementations.** They are ordinary slot properties: remove them, rename them, or add more — see [Ports: the model ↔ view correspondence](view-layer.md#ports-the-model--view-correspondence) for the per-slot registration.

## The ViewModel / Helper split

⚙ **The ViewModel holds state; the Helper holds behaviour.** A node's ViewModel is generated; its Helper is the class you write, and `ReceiveAsync` is where the node computes.

⚙ `Helper.Component` is the back-reference (`protected set`). `NodeHelper<T>.ReceiveAsync` returns `null` by default; a node that forwards data downstream overrides it and returns the value. The edge gate is the generated `OnCompileValidateEdge` / `OnRuntimeValidateEdge` partials.

`Install` / `Uninstall` bind the helper to its component; `GetStandardCommands()` gives a helper the command set it locks, clears and unlocks on `Closing` / `CloseAsync` / `Closed`.

## Signals and free mode

⚙ **`NodeHelper<T>` implements `INodeFreeMode`; a helper is never an `IEngineSignalHandler`.** The free-mode entries are `ValidateEdgeAsync`, `ResolveRedirectAsync`, `GetRouteTableAsync`, `ResolveRouteKeyAsync`, `GetJoinPolicy`, `GetLoopPolicy` and `OnPipelineObservedAsync`. The framework reaches them through `NodeHelperSignalAdapter`; `ReceiveAsync` is always reported handled, and a free-mode entry returning `null` means "no opinion".

⚙ **Resolution is component first, helper second.** `DefaultEngineSignalPort` asks the addressed component's `IEngineSignalHandler` first; a handled response — including a handled `null` — wins, and the helper is consulted only when the component is not a handler or returns `NotHandled`. `ICompensator` follows the same rule: `node as ICompensator ?? node.GetHelper() as ICompensator`.

## Slots

```csharp
[Flags] public enum SlotChannel
{
    None = 0,
    OneTarget = 1, OneSource = 2, OneBoth = OneTarget | OneSource,
    MultipleTargets = 4, MultipleSources = 8, MultipleBoth = MultipleTargets | MultipleSources
}
```

*Target* counts outgoing connections from this slot, *Source* incoming ones. Per direction the rule is `Multiple > One > None`.

⚙ **The two default slot implementations differ.** A generator-created slot body defaults to `SlotChannel.MultipleBoth`; the shipped `SlotDefaultViewModel` defaults to `SlotChannel.OneBoth`. A node type inherits the default of the slot class it declares.

⚙ **`One*` channels clean up on connect.** Connecting to a slot whose channel is `OneTarget`/`OneSource`/`OneBoth` removes the conflicting existing links first; `Multiple*` keeps them. The "clean the opposite direction too" case is gated on `HasFlag(OneBoth)`.

`SlotState` is a **flags** enum with five members: `StandBy` (1), the two drag-time preview bits `PreviewSender` (2) / `PreviewReceiver` (4), and the two established bits `Sender` (8) / `Receiver` (16). The established pair is **derived from `Targets` and `Sources`** by `StandardUpdateState`. The preview pair belongs to the **connection drag**: `StandardUpdateState` computes the established bits and ORs the two preview bits back in, so a connection completing or being removed mid-drag keeps the sender's / candidate's highlight. `StandardSendConnection` sets `PreviewSender`; `WorkflowInput` sets and clears `PreviewReceiver` as the pointer moves across candidates. `State` is an ordinary observable property — `ISlotComponent` raises `PropertyChanged`, so a view that needs a reaction subscribes to it.

### Connecting two slots

```csharp
tree.GetHelper().SendConnection(senderSlot);
tree.GetHelper().ReceiveConnection(receiverSlot);
```

The drag is two phases: the sender is checked when the drag starts, the receiver when the pointer is released. The new link is one undoable action; a `One*` channel's cleanup of the replaced links is a separate one.

⚙ **Validation is split.** `SendConnection` checks that the slot may send and arms the preview without touching links. `ReceiveConnection` runs, in order: can this slot receive → `ITreeEvents.Connecting` (the per-drag host veto) → reject same-node → `tree.GetHelper().ValidateConnection(sender, receiver)` → collect sender, same-direction and receiver capacity cleanup → create the link; the cleanups and the new link are submitted as one `ActionPair`.

⚙ **`TreeHelper.ValidateConnection` is virtual and returns `true`.** It is the single user-supplied connection predicate — override it for connection rules. `tree.StandardCheckConnection(sender, receiver)` is the pure form of the whole rule set (direction, same-node, then this predicate); use it to ask "would this connect?" before a drag starts.

⚙ **A slot must be attached to a tree**, and same-node connections are always refused.

### The connection preview

The drag preview runs the same rule set the completed connection will run, so the green rubber band and the finished link agree. Everything is in `VeloxDev.WorkflowSystem` (`WorkflowInput`, `ConnectionCheck`, `SlotHitTestEx`, `IConnectionPreviewLink`), plus the tree extensions in `VeloxDev.WorkflowSystem.StandardEx` (add that `using` before calling `StandardSetPreviewReceiver` and friends).

| Type | Members |
|---|---|
| `ConnectionCheck` | `readonly struct`: `IsValid`, `Reason` (`ConnectionRejectReason`), `Message`; `ConnectionCheck.Valid`, `ConnectionCheck.Rejected(reason, message)` |
| `ConnectionRejectReason` | `None`, `SenderCannotSend`, `ReceiverCannotReceive`, `SameNode`, `RejectedByRule`, `RejectedByHost` |
| `ConnectionPreviewState` | `None`, `Started`, `ValidTarget`, `InvalidTarget` |
| `IConnectionPreviewLink` | optional capability of the virtual link: `Preview` and `SetPreview(state)`; `LinkDefaultViewModel` implements it |

```csharp
// Pure: no events, no state changes. Direction, same-node, then the helper's rule.
ConnectionCheck check = tree.StandardCheckConnection(senderSlot, receiverSlot);
if (!check.IsValid) Console.WriteLine(check.Reason);   // RejectedByRule / SameNode / …
```

⚙ **Channel capacity is not a rejection.** A passing check means "acceptable, possibly after the cleanup the channel specifies"; the cleanup happens on release.

⚙ **`StandardCheckConnection` covers direction, same-node and `ValidateConnection`.** The release-time `Connecting` veto is asked again when the pointer is released.

`WorkflowInput.For(tree)` owns the drag state; [input.md](input.md#workflowinputs-state) lists its members. The two a view paints are `PreviewState` and `PreviewCheck`: an **invalid** candidate still carries a check, so the red band has a reason.

⚙ **The preview tightens.** `PreviewValidating` runs for a candidate the framework already accepts, and a subscriber's `e.Reject(message)` replaces that candidate's check with `RejectedByHost` **for this preview only**. The release-time decision is unchanged.

⚙ **The same candidate is not re-validated every frame.** Reporting the same slot again is a cheap reference comparison. Call `tree.StandardRefreshConnectionPreview()` after an asynchronous verdict lands — it forces the check for the candidate already under the pointer (and is a no-op when no drag is in progress). Start that asynchronous work from `PreviewValidating`.

⚙ **Passing the sender itself means "no candidate".** The drag starts with the pointer on the sender; reporting it would paint the just-started drag red.

#### What the adapter feeds, and what your view paints

The rubber band covers the whole surface, so the platform view under the pointer is usually the surface itself. Adapters therefore hit-test **slot anchors**, not the visual tree:

```csharp
// On every pointer move while the virtual link is visible:
tree.StandardSetPreviewReceiver(
    SlotHitTestEx.HitTest(tree, x, y));   // nearest measured slot within 12 units, NaN anchors skipped
```

`SlotHitTestEx.HitTest(tree, x, y, radius = 12)` is in `VeloxDev.WorkflowSystem`, works in the same collapsed frame as `slot.Anchor`, and costs O(nodes × slots) only for the duration of the drag.

| Adapter | Where the candidate is reported |
|---|---|
| WPF | `WorkflowSurfaceBehavior.OnPreviewMouseMove`, while `VirtualLink.IsVisible` |
| Avalonia | `WorkflowSurfaceBehavior.OnPointerMoved` |
| WinUI | `WorkflowSurfaceBehavior.OnPointerMoved` |
| Jalium | `WorkflowSurfaceBehavior.OnMouseMove` |
| MAUI | `WorkflowSlotConnectionBehavior.UpdatePointer` |
| WinForms | `WorkflowSurfaceBehavior` (pointer move reports the receiver; `WorkflowSlotConnectionBehavior` completes on release) |
| Razor | `WorkflowSlotConnectionBehavior.OnSlotConnectionMove` (`[JSInvokable]`) |

A link view paints the stage by reading the virtual link, not by deciding anything:

```csharp
if (DataContext is IConnectionPreviewLink link)
{
    // Started / ValidTarget / InvalidTarget
    var stage = link.Preview;
}
```

⚙ **The stage is published on the tree's `VirtualLink`.** `LinkDefaultViewModel` implements `IConnectionPreviewLink` and raises `PropertyChanged` for `Preview`; a custom virtual link may implement the same interface. Subscribe the link's `INotifyPropertyChanged` (what the demos do) or `WorkflowInput.PreviewChanged`; both describe the same snapshot. A link view reads the component it is bound to, because pooled views are rebound.

### Conditional slot sets

For a node with a variable number of ports (a python worker whose ports depend on the script):

```csharp
[VeloxProperty]
[SlotSelectors(typeof(MyPortProvider))]   // your own ISlotProvider — declare it on your side
public partial SlotEnumerator<SlotDefaultViewModel> InputSlots { get; set; }
```

`SlotEnumerator<TSlot>` holds `Items` (`ConditionalSlot<TSlot>` — a name, a value and a slot), a `SelectorType` and a `CurrentValue`. `SetSelector` (the model-side method; the Agent tool that reaches it is `SetEnumSlotCollection`) accepts three shapes: an `enum` or `bool` `Type`, a fully-qualified type-name `string`, or an `ISlotProvider` returning named `SlotDefinition`s. `[SlotSelectors]` and `[AgentContext]` are in `VeloxDev.AI`; `[Archivable]` is in `VeloxDev.Serialization`.

⚙ **One undo entry per `SetSelector`; changing the value inside a selector type is live state, not a timeline point.**

⚙ **`[SlotSelectors]` properties are patched with `SetEnumSlotCollection`.** The Agent's `PatchNodeProperties` refuses them and points at its dedicated tool. The selector change posts the node's property notification to the synchronization context so container generation has finished first.

⚙ **A non-enum `[SlotSelectors]` type is `[Archivable]`.** The Agent rebuilds the provider *from JSON*, and the archive format is a closed world: a type the generator compiled no reader for cannot be read back, so `SetEnumSlotCollection` fails with "no archive reader". A provider is neither a component nor a `[VeloxProperty]` holder, so it says so itself:

```csharp
[Archivable(typeof(MyPort))]              // ← this is what makes the Agent's route work
[AgentContext(AgentLanguages.English, "…")]
public class MyPortProvider : ISlotProvider { … }
```

`GetTypeSchema` reports `jsonReadable`, and the tool names `[Archivable]` in its refusal.

⚙ **An enum used as a selector carries `[AgentContext]`.** Naming it in `[SlotSelectors]` puts a *reference* into the compiled context tree, not a resolvable type entry, and `AgentTypeResolver` resolves through type entries. A member-typed enum gets an entry for free; one that is only ever named by `[SlotSelectors]` does not. The same description can live in the project's `*.agentcontext.xml` resource instead — both forms feed the same compiled entry; see the `veloxdev-drive-workflow-with-ai` skill's `agent-context` practice.

⚙ **Re-setting a provider selector rebuilds the ports; re-setting an enum selector restores its remembered state.** The remembered-state cache is keyed by selector *type*, which fits an enum (its slots come from the type, and its wiring survives a switch away and back). A provider is a *value* — its port table lives on the instance — so a second `SetSelector` with a fresh provider replaces the ports.

## Links

```csharp
// The factory you override to use your own Link ViewModel:
public virtual ILinkComponent CreateLink(ISlotComponent sender, ISlotComponent receiver)
    => new LinkDefaultViewModel() { Sender = sender, Receiver = receiver };
```

⚙ **Connecting uses the two-phase `SendConnection` / `ReceiveConnection` protocol.** It is also what the GUI drag uses.

⚙ **Override `CreateLink` on your `TreeHelper`** to put your own link type into every connection the user makes.

⚙ `Link.DeleteCommand` submits a symmetric pair; the link is removed from `Links`, `LinksMap` and both slots' `Targets`/`Sources` in one undo step.

## The tree

```csharp
public TreeHelper()                                      { useVirtualization = false; }   // virtualization OFF
public TreeHelper(double cellSize)                       { useVirtualization = true; … }  // ON; static prefetch 0 (disabled)
public TreeHelper(double cellSize, double prefetchRange) { useVirtualization = true; … }  // ON; explicit range
```

⚙ **The parameterless `TreeHelper` keeps virtualization off.** The `cellSize` overload turns it on and starts the `"TreeHelper"` loop; the defaults are `DefaultCellSize = 200` and `DefaultPrefetchRange = 0` (a single-argument constructor leaves the static prefetch range disabled).

⚙ **Virtualization prefetches outside the viewport.** A non-zero `prefetchRange` widens every query region by that fixed margin on all four sides; during a canvas pan the surfaces keep a half-viewport strip ahead in the movement direction (`PrepareVirtualizePanPrefetch`) and during minimap drag they add the landing viewport (`RequestVirtualizePrefetch`) until release (`ClearVirtualizePrefetch`). The default static range is `0` (disabled); `SetVirtualizePrefetch(range)` enables a fixed margin. Pan/minimap targets still widen their specific regions when the static range is `0`. `VisibleItems` can therefore contain off-screen items; use `QueryNodes` for an exact geometric selection.

⚙ **An item-template canvas needs a virtualizing helper.** The adaptive surface views bind `Helper.VisibleItems`, which is populated only by the `cellSize` constructor. Declare the tree helper with that constructor and name it in the attribute:

```csharp
using VeloxDev.WorkflowSystem;

[WorkflowBuilder.Tree<MyTreeHelper>]
public partial class MyTree
{
    public MyTree() => InitializeWorkflow();
}

public class MyTreeHelper() : ContainerTreeHelper<MyTree>(200) { }
```

`ContainerTreeHelper<T>(cellSize)` keeps the container-aware forwarding surfaces; `TreeHelper<T>(cellSize)` drops them to plain OOP behaviour (see [dependency injection](dependency-injection.md)). A non-generic `[WorkflowBuilder.Tree]` uses the parameterless `ContainerTreeHelper`, so its `VisibleItems` stays empty. `TreeDefaultViewModel` is built the same way; call `tree.SetHelper(new ContainerTreeHelper(200))` before mounting nodes when you use that class directly.

⚙ **For a helper installed off the UI thread,** `TreeHelper<T>.WithSynchronizationContext(uiContext)` posts the dirty virtualization pass back to that context; passing `null` runs it inline on the tick thread.

`TreeHelper<T>` owns:

| Member | Meaning |
|---|---|
| `Viewport` | the visible region, **canvas-local**; writing it virtualizes synchronously |
| `MarkDirty()` | request a deferred `Virtualize(Viewport)` + `BroadcastVisibleItemLayout()` at the next tick |
| `VisibleItems` | the realized set |
| `NodeAdded` / `NodeRemoved` / `LinkAdded` / `LinkRemoved` | structural events |
| `Submit` / `Undo` / `Redo` / `ClearHistory` | thin forwards to the `StandardEx` layer |
| `LayoutSolver` | the tree's auto-layout solution (see [layout.md](layout.md)) |

⚙ The deferred loop runs at **10 fps** (`[Tick(channel: nameof(TreeHelper), fps: 10, Weak = true, ThreadMode = TickThreadMode.Background)]`) and only when dirty. `SetAnchor`/`SetSize`/`Move`, the scale tracker and node/link collection changes call `MarkDirty` for you.

⚙ `BroadcastVisibleItemLayout()` re-raises `Anchor` and `Size` on every visible node. The getters are computed, so views re-read them after a re-virtualization.

## Undo and redo

```csharp
public readonly struct ActionPair(Action redo, Action undo)
```

⚠ **Redo comes first.** The first constructor argument is the redo action and the second is the undo action.

```csharp
tree.SubmitCommand.Execute(pair);       // from a GUI or an agent
tree.GetHelper().Submit(pair);
tree.UndoCommand.Execute(null);
tree.RedoCommand.Execute(null);
tree.GetHelper().ClearHistory();
```

`Submit` runs `Redo` **immediately**; only on success does it discard the redo branch and push the pair onto the undo stack. `Undo` / `Redo` move the top pair only after its body succeeds; an empty stack is a no-op.

⚙ **Each tree has its own history**, kept in a static `ConditionalWeakTable` keyed by the tree object. It is runtime state: **never serialized**, so a tree restored from JSON starts with an empty timeline.

⚙ **A body exception propagates to the caller and leaves both stacks unchanged.** Through `SubmitCommand` / `UndoCommand` / `RedoCommand` it becomes the command's `Failed` event / `CommandOutcome.Failed`. Never call a submitting operation from inside an `ActionPair` body.

Undoable (one step each): create node, create/delete slot, connect (same-direction + sender/receiver cleanup + new link together), delete node, delete link, `SetSelector`, Fork, group delete, layout apply, pointer drags (single node and group, committed at gesture end by `NodeMoveGesture` / the shared selection drag), and `SetChannel` only when it disconnects links (channel write + removals together).
Runtime state with no undo entry: pure `SetChannel`, `SetAnchor`/`SetSize`/`Move`/`MoveBy`/`NodeGroup.Move` called directly, `SetPointer`, `ResetVirtualLink`, property edits, `Submit`/`Undo`/`Redo` themselves.

## Serialization

It lives in **`VeloxDev.Core`**, namespace `VeloxDev.Serialization` (`ViewModelSerializer`, backed by `VeloxJsonSerializer`). No extra package.

```csharp
using VeloxDev.Serialization;

await tree.GetHelper().CloseAsync();                       // flush in-flight work (closes the components too)
var json = tree.Serialize();
await writer.WriteAsync(json);

var restored = json.Deserialize<MyTreeViewModel>();        // your own Tree ViewModel; TryDeserialize never throws
restored.Layout.UpdateCommand.Execute(null);               // recompute ActualSize / ActualOffset
// Hand the restored tree to the surface; notification-driven adapters re-bind.
// On WinForms, also call WorkflowSurfaceBehavior.Refresh(view) after a wholesale change.
```

⚙ **The world is closed.** A type takes part in the document when the generator compiled a writer for it: a workflow component, a type carrying `[VeloxProperty]` / `[VeloxCommand]` / `[Archivable]`, or a type reachable from one of those along a member's *declared* type. A plain POCO that nothing declares cannot be written — it throws `MissingWriter`. A type you want in the file therefore carries `[Archivable]` or is declared from something that is already in. `[Archivable(typeof(A), typeof(B))]` names further types to pull in with the same declaration.

⚙ **`[Archive]` is the per-member switch.** `[Archive(ArchiveOptions.KeepProperty)]` writes a computed property (it is never read back — there is no setter); `KeepField` writes a field no property corresponds to; `IgnoreField` leaves the member out entirely; `[Archive(ArchiveOptions.ReName, "name")]` writes it under another name; `[Archive(ArchiveOptions.EnumName)]` writes an enum member by name rather than by number.

⚙ **`[JsonIgnore]` counts too**, with its `System.Text.Json` meaning: `Always` (the default) drops the member, `Never` opts it back in, and `WhenWritingNull` / `WhenWritingDefault` write it only when it holds something.

⚙ **Only writable members are written.** A `{ get; private set; }` property is runtime state the document never sees.

⚙ **The JSON stores world coordinates**, not collapsed ones: `Anchor`/`Size` expand to world when written and collapse again when read.

⚙ `SlotEnumerator` re-resolves its selector type from the serialized `SelectorTypeName` on read — the constructor's default does not survive.

⚙ **The saved viewport comes back with the tree.** The surface restores `Layout.ViewportOffset` when the tree is handed to it; the adapter persists `Layout.ViewportOffset` with `ViewportOffsetFromScroll` and restores it with `ViewportRestoreScroll` / `HasViewportRestore`. The host supplies `Layout.UpdateCommand`, the binding that delivers the tree, and `Refresh` on WinForms after a wholesale change.

### Compiled plans

`VeloxDev.Extensions.Execution` adds `CompiledGraphEx`:

```csharp
using VeloxDev.Serialization;

var json = graph.SerializeCompiledGraph(includeTree: false);
var restored = json.DeserializeCompiledGraph();
```

The default is a **snapshot**: the plan (`GraphPlan`: nodes, node plans, edges, loop regions) plus each node's state. It cannot be fed back into a run as an equivalent live tree because restored nodes have no `Parent`. `includeTree: true` keeps the outward references (including the tree and connected components) and restores a fresh tree copy that can be put back on a canvas. `CompiledOutline.Of(graph)` (in `VeloxDev.Core`) flattens the plan for a list view.
