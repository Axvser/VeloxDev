# Declarations and paths

## The target object

`Transition<T>` writes into `T`, and `T` is a reference type (`where T : class`). It is the object whose properties the paths name. When the path needs an index or value that lives elsewhere, make `T` a small model that holds both the control and that value:

```csharp
private sealed class RampTarget
{
    public LinearGradientBrush Brush { get; set; } = new();
    public int Selected { get; set; }
}
```

## Paths

```csharp
Property(t => t.Brush.GradientStops[0].Color, Colors.Gold)
Property(t => ((TranslateTransform)t.RenderTransform).X, 40d)
Property(t => t.Items[i].Width, 120d)
```

⚙ **A path is a member chain rooted at the target.** The declaration parses it once into a property path with lazily compiled accessors; every frame reads and writes through the same path.

⚙ **An index in a path is part of the path's identity.** `Items[0].Opacity` and `Items[1].Opacity` are two different paths that never overwrite each other.

⚙ **One segment cannot carry a path and its own descendant.** Adding both `Foo` and `Foo.Bar` to the same segment throws `TransitionPathConflictException` at declaration time; re-adding the same path overwrites it. Put the conflicting paths on separate segments. Only value paths (`.Property(...)`) are checked; paths registered through `.Interpolator(...)` or options are not.

## Indices

| Written as | Evaluated | Behaviour |
| --- | --- | --- |
| `Items[0]` | compile time | pinned to slot 0 |
| `Items[i]` — `i` captured | **every frame** | follows `i` |
| `Items[t.Selected]` — read from the target | **every frame** | follows the target |
| `Items[PathIndex.Frozen(t.Selected)]` | **once per segment** | anchored to the slot it read |

⚙ **Every frame is the default.** Reach for `PathIndex.Frozen` when the end value must land where it was read from.

⚙ **The deciding question is where the end value must land.** The start value is read when the segment starts and the end value is the one written in the declaration. The live form re-resolves the index every frame; `Frozen` binds it once per segment, including each segment of a multi-segment chain, when that segment starts. See [pitfalls/declarations.md](../pitfalls/declarations.md#an-index-follows-a-slot-that-changed-mid-flight).

⚙ **The index is readable from the target.** `t.Selected` works: `t` is the animated object. An index that lives elsewhere must be reachable from the target, hence the small-model target.

⚙ Arguments are not limited to integers: `Map["player"]`, `Cells[row, column]`, multi-dimensional arrays and custom key types all work the same way.

⚙ `Frozen` may be written anywhere in the chain, and it stays inside the `.Property(...)` argument — the parser recognises it and never executes it.

### Index rules

⚙ **Validate the index before the run, and end on a writable reference member.** A miss is silent at frame time; `Prepare` reports an unreadable start once through `Warn` as `WarnStage.Unreadable`. A get-only indexer is valid as a step on the way to a writable member, not as the last member. A path whose leaf is declared on a value type writes into a copy.

⚙ A value type *earlier* on the path is harmless: a reference reached through it still points at the same object.

When an indexed write appears to do nothing, read [pitfalls/declarations.md](../pitfalls/declarations.md#an-index-write-does-nothing).

## Execution

⚙ `Execute(target)` is the only step with a side effect, and it returns immediately (the pipeline is `async void`). To run code after a run, subscribe to the effect's `Completed` **before** `Execute`; to sequence the next segment of the same declaration, use `AwaitThen`.

⚙ **Mutual by default.** `Execute(target)` supersedes the target's running mutual animation. `Execute(target, CanMutualTask: false)` runs alongside instead; concurrent runs are tracked separately and are not cancelled by a later mutual `Execute`.

⚙ `Execute(target, timeline)` anchors several animations to one `ITimeSourceControl` when they must share one transport. `Pause` / `Resume` / `SetRate` move that shared transport; `Seek` re-anchors only the runs on the given target. The parameter is positional and named `timeline`. The default implementation is `TimeSourceCore` (`VeloxDev.Timing`), and `TimerCore.CreateTimeSource<ITimeSourceControl>()` resolves it. A tick channel's own source comes from `TickManager.Bus(channel)` (null until that channel exists), which is how an animation shares the frame loop's clock.
