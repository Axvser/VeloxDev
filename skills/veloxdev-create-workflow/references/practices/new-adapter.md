# Supporting a GUI that has no adapter

> The umbrella map of Core's adapter interfaces and shared pipelines is [veloxdev-create-adapter](../../../veloxdev-create-adapter/SKILL.md); read it alongside this page for the pipeline contract.

The model, the canvas math and the execution engine are in `VeloxDev.Core` with **zero UI dependencies**. That is the design decision that makes this a contained job: you are writing a view layer, not porting a framework.

The seven shipped adapters are your reference implementations. Read the one whose host most resembles yours before you start — [view-layer.md](view-layer.md) is the shared contract, `gui/*.md` the divergent part.

## Is a full adapter what you need?

| Situation | Do this instead |
|---|---|
| The GUI is not one of the seven but is XAML-like | A full adapter. Its surface layer is a fixed set of classes — see *Writing the adapter* below for the build order. |
| You only need the model and the engine, no adapter | Reference `VeloxDev.Core` alone — no adapter is involved at all. |
| You want the canvas inside an existing control of your own | Still a full adapter. The surface is not separable from the coordinate host. |
| You could switch to a GUI that already has an adapter | Do that. An adapter is a real cost and the seven cover most .NET GUIs. |

## The seven decisions

Answer these before writing code. Each one has a right answer determined by the host, and each one, answered wrongly, produces a silent misalignment rather than a crash.

| Decision | Question | What it controls |
|---|---|---|
| 1. Coordinate host | does the host own the scroll, or do you? | who writes `Viewport` and `ActualOffset` |
| 2. Scale container | does the framework have a `Viewbox`? | how node content scales |
| 3. Slot anchor function | what frame does a measured centre arrive in? | which of the three `SlotAnchor*` forms |
| 4. Link strategy | is there a surface-size limit? | retained views vs a viewport-sized overlay |
| 5. Zoom hook | which event does the framework actually give you? | the gesture plumbing |
| 6. Priority | does the framework have a dispatcher-priority type? | the scheduler's seventh type argument |
| 7. Change model | push (bindings) or pull (repaint)? | whether callers must `Refresh` |

### 1. Coordinate host

If the host gives you a scroll viewer and a canvas, take them: the surface behaviour resolves them by name, writes `Viewport` from the scroll offsets, and everything downstream is automatic. This is what WPF, Avalonia, WinUI and Blazor do.

If it does not — a surface that places its own children, or a framework with no scroll viewer — **you** own the scroll: compute `scroll − ActualOffset`, write `Viewport` yourself, and clamp with `ClampScrollOffset`. WinForms is the worked example: its `WorkflowSurfaceBehavior` drives its own XAML `ScrollViewer` under one camera matrix, the item templates bind model geometry and each link view publishes its own curve; it is also the only adapter that synthesizes its scroll from `ViewportOffset`.

⚙ Whichever you choose, `Viewport` is written **only by the adapter**, and always in canvas-local coordinates.

⚙ **Two more members are the adapter's, and they come in a pair:** persist `Layout.ViewportOffset` whenever the scroll is measured (`WorkflowSurfaceMath.ViewportOffsetFromScroll`, canvas-local coordinates), and restore the host to it when a tree arrives (`HasViewportRestore` → `ViewportRestoreScroll` → clamp). Without the restore a saved graph opens at the origin; without the persist the file records nothing. Capture the offset **before** your own first refresh: the refresh writes `ViewportOffset` from the control's current position and would erase it. One restore per tree, keyed on the tree reference. Centering a graph with no saved position is the host's call.

### 2. Scale container

`Viewbox` if the framework has one — the three XAML adapters and Jalium all use it, with the node's content pinned to its design size so the factor is exactly `1/Scale`.

If it does not, you have two workable substitutes:

- **measure and resize in code** (MAUI) — scale the row heights and font sizes rather than transforming. Use this when the framework's layout must produce the coordinates the slot behaviour reads; a render transform would break them.
- **a CSS transform** (Blazor) — correct because `getBoundingClientRect()` includes the transform, so measurement still agrees.

⚙ Whichever you pick, the invariant is the same: **the inner content is laid out once at design coordinates and never re-laid-out.** Re-laying it out per zoom reintroduces exactly the measurement drift the three-layer structure exists to prevent.

### 3. Slot anchor function

The single highest-risk choice in the whole adapter. Ask: **what frame is the measured centre in?**

| Your measurement gives you… | Use | Adapters |
|---|---|---|
| a scroll-space centre (it still includes `ActualOffset`), and nothing has applied the canvas pan for you | `SlotAnchorFromVisualCenter` | WPF, Avalonia, Jalium |
| a centre already inside the canvas-local frame (the host applies the pan itself) | `SlotAnchorFromCanvasLocal` | WinUI, MAUI, WinForms |
| no coordinate host at all, and nothing you can measure | compute the centre with `SlotAnchorFromNode` (`node.Anchor` + design-local) | the fallback every shipped adapter uses when its coordinate host is absent |
| a value from outside the process, already canvas-local (e.g. JavaScript) | feed it to the layout pipeline as `CanvasLocal` | Blazor (Razor) |

⚙ **Getting this wrong offsets every link in the graph by a constant** — by `−ActualOffset` in the visual-centre/identity mix-up. There is no exception, no log and no visual clue other than the offset.

⚙ Write the decision down in a comment at the call site, the way the shipped adapters do.

### 4. Link strategy

Ask whether your renderer has a hard coordinate or size limit.

- **No limit** → retained views bound to `Sender.Anchor` / `Receiver.Anchor`, or immediate-mode drawing on a canvas-spanning overlay. WPF, Avalonia, WinForms and Blazor all do the first or the second.
- **A limit** → keep the drawing surface independent of world size:
  - a **viewport-sized overlay** that lives outside the growing canvas (MAUI — Win2D's ~16k texture cap),
  - an **offset frame**: bake the pan into the geometry and position the element at `−ActualOffset` so the geometry always lands in `[0, ActualSize]` (WinUI),
  - or **self-bounding**: keep each element on its own curve bounding box and bake back in `OnRender` (Jalium — the renderer culls by layout box).

⚙ **The rule behind all three**: never hand a renderer an unbounded absolute coordinate or a whole-world canvas size. This is the single most likely way to end up with links that vanish at deep zoom and work fine at 100%.

⚙ Draw the same cubic Bézier as everyone else, and start the render with `link.IsRenderReady()` (or an equivalent `IsVisible` + finite-anchor check).

### 5. Zoom hook

Take whatever the framework actually provides, and expect it to be different from the last one:

| Framework | Hook |
|---|---|
| WPF | `ScrollViewer.PreviewMouseWheel`, gated on `Ctrl` |
| Avalonia | `AddHandler(PointerWheelChangedEvent, …, RoutingStrategies.Tunnel)` |
| WinUI | `Canvas.AddHandler(PointerWheelChangedEvent, h, handledEventsToo: true)` |
| MAUI | `PinchGestureRecognizer` + a platform wheel hook |
| WinForms | `MouseWheel` **plus** `Application.AddMessageFilter` on `WM_MOUSEWHEEL` |
| Blazor | a non-passive JS `wheel` listener |
| Jalium | `ScrollViewer.PreviewMouseWheel` with a Ctrl gate, like WPF |

⚙ **Wheel-up is zoom-in, and zoom-in divides `Scale` by 1.1.** `Scale` is a collapse factor; writing `delta > 0 ? 1.1 : 1/1.1` inverts the gesture.

⚙ **Clamp `Scale` to `[0.1, 10]`** in the gesture, as every shipped adapter does.

⚙ Then follow the commit chain in [canvas-math.md](canvas-math.md#zoom--the-commit-chain) exactly: pivot, scale, cover, relayout, `PivotCenterScroll`, clamp. Three of the seven adapters have compressed or reordered variants; if your host is a plain scroll viewer, use the canonical order and **clamp the final scroll to the reachable range** — growth is what makes a camera drift near an edge.

### 6. Priority

Use the framework's dispatcher-priority type when it has one, and `NonPriority` when it does not.

| | `TPriorityCore` |
|---|---|
| WPF, Avalonia, Jalium | `DispatcherPriority` |
| WinUI | `DispatcherQueuePriority` |
| MAUI, WinForms, Blazor | `NonPriority` |

⚙ The priority type appears in **two** places and they must agree: the seventh type argument of `Transition<T>`, and the type `CreateScheduler` tests the effect against. Getting the second wrong makes a theme switch fall back to instant switching, silently.

### 7. Change model

Push is better. If the framework has bindings, bind the node's position and size to the collapsed `Anchor`/`Size` and let the binding re-evaluate; the only thing you must remember is re-raising those two properties after a re-virtualization — which Core's `BroadcastVisibleItemLayout()` already does for you.

Pull is survivable but costly: the caller must refresh after every mutation, and you need a synchronous escape hatch when a value must be correct in the same frame. WinForms chose a notification-driven visual tree instead: the generic visual `ViewPool` subscribes `VisibleItems`, each template binds model geometry, and `Refresh(surfaceRoot)` only re-pushes viewport offsets and relayout after a wholesale change. A new adapter should prefer bindings or subscriptions over a per-pass pull.

## Writing the adapter

A workable order, bottom-up — each step is verifiable on its own:

1. **`UIThreadInspector`** — `ThreadFor`, `IsCurrentThread`, `PostCore`. This is the only class needing real platform knowledge; copy the shipped one closest to your host.
2. **Samplers** — one `ISampler` per framework-owned value type (brush, colour, transform, thickness). Core already covers the primitives. Register them in a static constructor.
3. **`Interpolator`** — an `InterpolatorCore` subclass that registers those samplers and implements `CreateScheduler`. This is also what makes a theme switch animate on your platform.
4. **State, interpreter, scheduler** — only if your framework's value types need their own write path.
5. **The surface behaviour** and the named-part resolution.
6. **The node, slot and link behaviours** — drag, connect, slot measurement, and translating the platform's pointer and keys into the standard input route (`WorkflowInput.For(tree).Route(...)`, resolving the target with `HitTestVisibleLinks`; the route, the handle and the argument types are in [input.md](input.md), the link-hit rules in [view-layer.md](view-layer.md#how-the-surface-picks-a-link)). Three details belong here:
   - **The connection preview feed.** On every pointer move while `tree.VirtualLink.IsVisible`, report the slot under the pointer: `tree.StandardSetPreviewReceiver(SlotHitTestEx.HitTest(tree, x, y))`. Find the candidate from the **measured slot anchors**, not the visual tree — the rubber band covers the surface. Keep hover routing off during the drag; otherwise every link the pointer crosses lights up. See [model.md](model.md#the-connection-preview).
   - **The wheel and its scroller.** Take the non-Ctrl wheel from the platform, route it as `PointerWheelEventArgs`, and then apply the platform's default scroll yourself unless a subscriber set `PreventDefault`. Register an `IWorkflowSurfaceScroller` at `WorkflowInput.For(tree).Scroller` when the surface attaches and clear it (only if it is still yours) when it detaches. Its `ScrollBy(deltaX, deltaY)` takes wheel deltas and converts them to this platform's step.
   - **The navigator.** Implement `IWorkflowSurfaceNavigator` on the same object and register it at `WorkflowInput.For(tree).Navigator`, again clearing only your own on detach. `CenterOn(localX, localY)` places that canvas-local point at the viewport center: compute the target with `WorkflowSurfaceMath.CenterScroll`, and when it falls outside the current extent grow the canvas by the excess (`ClampScrollOffset` with `extendRatio: 0`), force the layout pass, re-read the extent and then apply the scroll. A surface that cannot grow clamps instead. `WorkflowNavigationEx`'s `node/slot/link.Locate()` is the host-facing side.
   - **The connection candidate on the seven shipped adapters** is reported from the surface behaviour on WPF/Avalonia/WinUI/Jalium/WinForms and from the slot-connection behaviour on MAUI/Razor. Match whichever shape your host has.
7. **The grid decorator and minimap**, implementing Core's `IWorkflowGridDecorator` / `IWorkflowMinimapOverlay`.

⚙ **Core supplies the link hit test and the input route.** The adapter translates the platform's events in; the hover highlight and the Delete command belong to the host/view, which subscribe to the link's own input events. The link context menu is the same split — the entries are yours (a menu resource, a fragment, or a build hook) and the adapter opens it and suspends the input router while it is open (see [view-layer.md](view-layer.md#the-link-context-menu)).

Steps 1–4 are the "adapter" in the transition-system sense too: the sampler and `CreateScheduler` contracts in full — including `PostCore`'s honesty rule and the colour, size and transform conventions — are in [the animation skill's adapter reference](../../../veloxdev-create-animation/references/practices/adapter.md).

## Verifying it

Build the demo before building the template pack — the demo is where the behaviour gets settled, and the pack is derived from it afterwards.

⚙ **Copy the shape of `Examples/Workflow/<GUI> Trimmed/Demo`**: a window hosting the surface, the seven view roles, a node the user can drag, a connection the user can make, and a payload the automation can read. It is the minimum that proves the adapter works.

⚙ What must actually work, end to end: drag a node; drag a slot onto another slot and get a link; pan and zoom with the point under the pointer staying put; the ruler and minimap track; and a graph round trip through `Serialize()` / `Deserialize()` that restores positions correctly.

⚙ **Test at a deep zoom, not at 100%.** Every adapter bug in this repository's history — vanished links, detached links, drifting cameras — is invisible at 100% and obvious at 40%.

## Optionally, wrap the views as a template pack

If you are going to build this GUI more than once, wrap the seven views as a `dotnet new` item pack after the demo works — the pack is then a mechanical transcription of it, and [templates.md](templates.md) gives the CLI surface.

⚙ **Name the symbols and defaults exactly as the seven shipped packs do** — `nodeBackground`, `slotColor`, `linkColor`, `gridSpacing` and so on. The names are a cross-GUI contract, and a developer who has used one pack expects the command line to carry over. Each item carries two files: `.template.config/template.json` declares the symbol with its default and replacement token, and `.template.config/dotnetcli.host.json` declares its short alias under `symbolInfo.shortName`. The alias is **in the host file**; a pack without it accepts only the long name.

⚙ **Wire every option, or declare it as accepted for cross-GUI parity.** An option that is declared and documented is a contract; an option that disappears silently is a missing colour. The shipped packs use that pattern, and the generated file says which value is inert.

⚙ If you are only building this GUI once, skip the pack entirely and hand-write the seven views from the demo. A pack pays for itself on the second project.
