# Interop and diagnostics

## Interoperating with another MVVM framework

The generator detects the host framework and adapts the setter:

| Host | Detected by | Setter path | Also calls `OnPropertyChanged`? |
|---|---|---|---|
| CommunityToolkit.Mvvm / Prism | `[ObservableObject]`; or an `INotifyPropertyChanged` class with a base exposing `SetProperty(ref T, T, string)` (covers deriving from `ObservableObject` and `BindableBase`) | `SetProperty(ref field, value, nameof(X))`; no equality guard; `OnXChanging` before, `OnXChanged` inside the success branch | No — `SetProperty` raises the event |
| ReactiveUI | implementing `IReactiveObject` | `RaiseAndSetIfChanged(ref field, value, nameof(X))`; `OnXChanged` after | Yes |
| Caliburn.Micro | a base with `NotifyOfPropertyChange(string)` | equality guard, field assignment, `NotifyOfPropertyChange(nameof(X))`; `OnXChanging` before, `OnXChanged` after | Yes |
| No framework | — | equality guard, direct assignment, `OnPropertyChanging` / `OnPropertyChanged` | Yes — the generated method raises the event |

⚙ **Hook order on framework paths.** On the `SetProperty` path, `OnPropertyChanging`, `OnXChanging`, collection unsubscribe and `OnItemRemovedFromX` run before `SetProperty`; the post-assignment steps run only when `SetProperty` returns `true`. On the ReactiveUI path, `OnXChanging` and the collection unsubscribe/`OnItemRemovedFromX` step are not called: the order is `OnPropertyChanging`, `RaiseAndSetIfChanged`, `OnXChanged`, `OnPropertyChanged`. Caliburn and the default path follow the order in [properties.md](properties.md).

⚙ **A member already carrying `[ObservableProperty]` or `[Reactive]` from CommunityToolkit, ReactiveUI, Prism or Caliburn is skipped by design.**

⚙ **`OnXChanged` runs on every path.** On the `SetProperty` path it runs only when `SetProperty` returns `true` (the value changed); on the other paths the equality guard or `RaiseAndSetIfChanged` decides before it.

## Diagnostics

| ID | Severity | Condition |
|---|---|---|
| `VELOX_MVVM_CMD001` | Error | A `[VeloxCommand]` method cannot be turned into a command; that method is skipped. |
| `VELOX_MVVM_PROP001` | Error | Conflicting property declaration: two fields map to one property name; a non-field, non-property member on the type occupies the backing-field name; or an existing field cannot back the property (static; const or read-only when the property is writable; or a different type). |
| `VELOX_MVVM_PROP002` | Warning | A `[VeloxProperty]` field name yields no usable identifier (for example `_` or `_1x`); the property is skipped. |
| `VELOX_MVVM_PROP003` | Warning | A `[VeloxProperty]` property is not `partial`, so its accessors cannot be completed; also reported for an indexer. |
| `VELOX_LANGVERSION001` | Warning | The project's `LangVersion` is below C# 12, which the generated code needs. |
| `VELOXCFG0001` | Warning (MSBuild target) | The host's Roslyn major version is below 4; source generators are disabled. The generator package is built against Roslyn 4.8.0. |

## Generator output and shared state

⚙ **The MVVM, command and tick generators include the namespace segment in the generated file name**, so two classes with the same name in different namespaces do not collide. The workflow generator names its file `{ClassName}.g.cs` without a namespace; [pitfalls/mvvm.md](../pitfalls/mvvm.md) records the collision and its fix.

⚙ **The generator adds code to the partial class; it never modifies your source.** Generated files are not written by default: set `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` (or pass `-p:EmitCompilerGeneratedFiles=true`), then read `obj/<Configuration>/<tfm>/generated/VeloxDev.Core.Generator/`.

When a property, command or collection hook does not appear or does not behave, read [pitfalls/mvvm.md](../pitfalls/mvvm.md).
