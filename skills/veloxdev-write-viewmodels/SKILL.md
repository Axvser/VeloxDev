---
name: veloxdev-write-viewmodels
description: Write ViewModels with VeloxDev's source generators — observable properties with [VeloxProperty], typed and async commands with [VeloxCommand], result channels, collection change hooks, and interoperating with CommunityToolkit/Prism/ReactiveUI/Caliburn. Use when writing a ViewModel, observable properties or commands with the generators.
---

## Responsibility

Compile-time generators turn a `partial class` into a ViewModel: notifying properties, commands with cancellation, a result channel and a semaphore, and collection hooks.

Package: **`VeloxDev.Core`** (runtime, namespace `VeloxDev.MVVM`). The source generator is the analyzer-only package **`VeloxDev.Core.Generator`**, a transitive dependency of `VeloxDev.Core` on NuGet. No GUI adapter is needed.

```powershell
dotnet add package VeloxDev.Core
```

⚙ **Consuming Core as a `ProjectReference`.** The project that declares generated members also references the generator, split by configuration the way the repository does: Debug uses a `ProjectReference` with `OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"`; Release uses the `VeloxDev.Core.Generator` package at Core's version (same-version package references dedupe with the one Core brings). Do not use an unconditional analyzer `ProjectReference`: in Release it can load two generator instances and emit duplicate members (`CS0101` / `CS0111` / `CS0102` / `CS0756`).

```powershell
dotnet add package VeloxDev.Core.Generator   # Release, or any configuration when not using the local generator
```

```xml
<!-- Debug, when using the local generator source -->
<ProjectReference Include="path/to/VeloxDev.Core.Generator/VeloxDev.Core.Generator.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false"
                  Condition="'$(Configuration)' == 'Debug'" />
```

⚙ **Verify generation with one member.** `[VeloxProperty] private string _name = "";` plus a read of `Name` compiles only when the generator ran. `dotnet msbuild -getItem:Analyzer` lists the analyzer; `<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>` writes the generated sources for inspection.

⚙ **The class is `partial`.** The MVVM, command, tick and workflow generators target `partial class` declarations; the theme generator has its own predicate. A non-partial class, `partial record` or `partial struct` produces no file, warning or error: the target predicate requires a `ClassDeclarationSyntax` with the `partial` modifier.

⚙ **A non-partial `[VeloxProperty]` property is not completed.** Its accessors cannot be generated; unless it carries a competing `[ObservableProperty]` or `[Reactive]` attribute, the generator reports `VELOX_MVVM_PROP003` (also reported for an indexer).

⚙ **Only classes in the compilation are seen.** A file excluded from the compilation, or a class behind a false preprocessor branch, is skipped.

⚙ **Language level and compiler.** Generated code needs C# 12 (collection expressions; .NET Framework targets default to C# 7.3); a lower `LangVersion` reports `VELOX_LANGVERSION001`. A `partial` property needs C# 13. The generator package is built against Roslyn 4.8.0 (the compiler .NET 8 ships): an older compiler fails with `CS1705`, and its MSBuild targets report `VELOXCFG0001` when the host Roslyn major version is below 4.

## Which member to write

| You want | Write | Read |
|---|---|---|
| Plain state | `[VeloxProperty] private T _name` — the field form generates the property | [properties.md — the two forms](references/practices/properties.md#the-two-forms) |
| A property with a lifecycle | `[VeloxProperty] public partial T Name { get; set; }` — the property form generates the backing field | [properties.md — the two forms](references/practices/properties.md#the-two-forms) |
| A command | `[VeloxCommand]` on the method | [commands.md — accepted signatures](references/practices/commands.md#accepted-signatures) |
| A typed or result-returning command | `[VeloxCommand] private Task<TResult> M(TParam p)` | [commands.md — typed commands and the result channel](references/practices/commands.md#typed-commands-and-the-result-channel) |

The workflow idiom is **fields for plain state, `partial` properties for anything with a lifecycle** — see [the workflow model reference](../veloxdev-create-workflow/references/practices/model.md).

A complete ViewModel puts all three in one `partial class`; [properties.md](references/practices/properties.md#a-complete-viewmodel) has a compilable minimal one.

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
| A property never notifies | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| A `[VeloxProperty]` declaration is skipped with `VELOX_MVVM_PROP001` / `PROP002` / `PROP003` | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| A command cannot be bound | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| The validator does not compile, or throws on a null parameter | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| A collection hook never fires on a `sealed` class | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| The generated setter raises `PropertyChanged` twice | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| Two commands collapse to one name, or a generated file collides with another class | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| Duplicate generated members (`CS0101` / `CS0111` / `CS0102` / `CS0756`) | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |
| A low `LangVersion` reports `VELOX_LANGVERSION001` | [references/pitfalls/mvvm.md](references/pitfalls/mvvm.md) |

## Reference

⚙ Source-checkout references: optional, and absent when only `skills/` is present.

⚙ `Examples/MVVM/Common/Lib/CommandGalleryViewModel.cs` — one method per accepted `[VeloxCommand]` signature: typed, single-parameter (including a tuple), generic-method and `ValueTask` forms. `Examples/MVVM/WPF/Demo/MainWindowViewModel.cs` and `Examples/MVVM/Avalonia/Demo/ViewModels/MainWindowViewModel.cs` add properties, collection hooks, validators and the lock / interrupt / clear lifecycle.

⚙ `Src/Generators/VeloxDev.Core.Generator/` — `Writers/MVVMWriter.cs`, `Writers/CommandWriter.cs`, `Base/Analizer.cs` (the property/setter factory), `Base/AIContextNaming.cs` and `Diagnostics.cs`.

⚙ `Src/Core/VeloxDev.Core/MVVM/` and `Src/Core/VeloxDev.Core/Interfaces/MVVM/` — the runtime types, including `CommandArities.cs` and `ObservableCollectionTracker.cs`.

⚙ `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/MVVM/` — the behavioural contract for properties, collections and commands.
