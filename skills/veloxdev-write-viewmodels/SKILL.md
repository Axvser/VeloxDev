---
name: veloxdev-write-viewmodels
description: Write ViewModels with VeloxDev's source generators — observable properties with [VeloxProperty], typed and async commands with [VeloxCommand], result channels, collection change hooks, and interoperating with CommunityToolkit/Prism/ReactiveUI/Caliburn. Use when writing a ViewModel, observable properties or commands with the generators.
---

## Responsibility

Write a class that the compile-time generators turn into a full ViewModel — properties that notify, commands with cancellation, a result channel and a semaphore, collection hooks — without hand-writing `INotifyPropertyChanged` plumbing or a `RelayCommand`.

Package: **`VeloxDev.Core`** (runtime, namespace `VeloxDev.MVVM`). The source generator ships as the analyzer-only package **`VeloxDev.Core.Generator`** and comes with Core through NuGet. A `ProjectReference` to a checkout does not carry analyzers, so reference the generator explicitly in the project that declares generated members — as a package, or as a `ProjectReference` with `OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"`. No GUI adapter is needed.

```powershell
dotnet add package VeloxDev.Core
```

⚙ **Verify generation with one member.** `[VeloxProperty] private string _name = "";` plus a read of `Name` compiles only when the generator ran. `dotnet msbuild -getItem:Analyzer` lists the analyzer; `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` writes the generated sources for inspection.

⚙ **The class is `partial`.** The MVVM, command, tick and workflow generators match on the `partial` modifier; the theme generator has its own predicate. A non-partial class produces no file, no warning and no error. A `partial record` or `partial struct` is not a target at all: the MVVM/command pipeline requires a `ClassDeclarationSyntax`, and the theme generator has its own `ClassDeclarationSyntax`-only predicate.

⚙ **A non-partial `[VeloxProperty]` property cannot be completed.** Mark the property `partial` or drop the attribute; this reports `VELOX_MVVM_PROP003`.

⚙ **The generator sees a class only while its file compiles as syntax.** A file excluded from the compilation, or a class behind a false preprocessor branch, is skipped.

⚙ **Language level.** Generated code needs C# 12 (collection expressions); a lower `LangVersion` reports `VELOX_LANGVERSION001`. The `partial`-property form needs C# 13 on top of that.

## The two property forms

```csharp
[VeloxProperty] private string _name = string.Empty;          // field form: generates the property
```

```csharp
[VeloxProperty] public partial SlotDefaultViewModel InputSlot { get; set; }   // property form: generates the backing field
```

The workflow idiom is **fields for plain state, `partial` properties for anything with a lifecycle** — see [the workflow model reference](../veloxdev-create-workflow/references/practices/model.md).

## The command forms

```csharp
[VeloxCommand] private void Save() { … }                                    // → SaveCommand (IVeloxCommand)
[VeloxCommand("Reset")] private Task ResetAsync(CancellationToken ct) { … } // → ResetCommand
[VeloxCommand] private Task<int> AddAsync(int left, int right) { … }        // → IVeloxCommand<int, int, int>
```

## Where to read next

| You are about to… | Read |
|---|---|
| Understand the generated property, naming, setter order and collection hooks | [references/practices/properties.md](references/practices/properties.md) |
| Write a typed, async, cancellable or validating command, and read its result channel or lifecycle | [references/practices/commands.md](references/practices/commands.md) |
| Read diagnostics or framework interop | [references/practices/interop-and-diagnostics.md](references/practices/interop-and-diagnostics.md) |
| Document a property or command for the Agent — with `[AgentContext]` or a `*.agentcontext.xml` resource | [the Agent skill's agent-context practice](../veloxdev-drive-workflow-with-ai/references/practices/agent-context.md) |

## Pitfalls

| Symptom | Read |
|---|---|
| `[VeloxProperty]` / `[VeloxCommand]` does nothing | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| A property never notifies, or a callback fires at the wrong time | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| A command cannot be bound, or a validator never runs | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| A collection hook is missing or a get-only collection fails to compile | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| The generated file collides with another class | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |

## Reference

⚙ Source-checkout references: optional, and absent when only `skills/` is present.

⚙ `Examples/MVVM/Common/Lib/CommandGalleryViewModel.cs` — one method per accepted `[VeloxCommand]` signature: typed, single-parameter (including a tuple), generic-method and `ValueTask` forms. `Examples/MVVM/WPF/Demo/MainWindowViewModel.cs` and `Examples/MVVM/Avalonia/Demo/ViewModels/MainWindowViewModel.cs` add properties, collection hooks, validators and the lock / interrupt / clear lifecycle.

⚙ `Src/Generators/VeloxDev.Core.Generator/Writers/` — `MVVMWriter.cs`, `CommandWriter.cs`.

⚙ `Src/Generators/VeloxDev.Core.Generator/Base/` — `Analizer.cs` (the property/setter factory) and `AIContextNaming.cs`; `Diagnostics.cs` sits in the generator root.

⚙ `Src/Core/VeloxDev.Core/MVVM/` and `Src/Core/VeloxDev.Core/Interfaces/MVVM/` — the runtime types, including `CommandArities.cs` and `ObservableCollectionTracker.cs`.

⚙ `Src/Test/Unit/Core/VeloxDev.Core.Test/MVVM/` — the behavioural contract, including `CommandSignatureTests`, `CommandArityTests`, `TypedCommandEventTests`, `VeloxCommandLifecycleTests`, `VeloxCommandCompletionTests`, `CommandSignatureDiagnosticsTests` and `CommandAllocationTests`.
