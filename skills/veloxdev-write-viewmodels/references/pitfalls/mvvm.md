# Pitfalls — MVVM generators

Failures the repository has actually hit. Each entry names the symptom, the rule it violates, and the fix. The correct rules are in [properties.md](../practices/properties.md) and [commands.md](../practices/commands.md).

## `[VeloxProperty]` / `[VeloxCommand]` does nothing

**Symptom:** no generated member, no warning, no error.

**Cause:** the class is not `partial`; it is a `partial record` / `partial struct` (not a target); the file is excluded or behind a false preprocessor branch; or the analyzer is missing.

**Fix:** make it a `partial class`; include the file in the compilation; add `VeloxDev.Core.Generator` as an analyzer when consuming Core by `ProjectReference`.

## A property with an initializer never notifies

**Symptom:** the field is set, but no `PropertyChanged`.

**Cause:** the `[VeloxProperty]` property is not `partial`; the generator only completes accessors of partial properties and reports `VELOX_MVVM_PROP003`.

**Fix:** write `[VeloxProperty] public partial T X { get; set; }`; the generator adds the accessors.

## A `[VeloxProperty]` field is silently skipped because the property name already exists

**Symptom:** the field's property is not generated — no member, no warning, no error.

**Cause:** the property name derived from the field already exists on the class itself or on a base class. The generator drops that field before any diagnostic is produced.

**Fix:** make the existing member the attributed partial property instead — `[VeloxProperty] public partial T Name { get; set; }` — or rename the field so it derives a different property name.

## A property is skipped with `VELOX_MVVM_PROP001`

**Symptom:** the generated property is missing or the build reports a conflict.

**Cause:** two fields map to one property name; a non-field, non-property member on the type occupies the backing-field name; or an existing field cannot back the property — static, const or read-only when the property is writable, or a different type.

**Fix:** rename one member, remove the competing member, or give the field a compatible writable declaration.

## A property is skipped with `VELOX_MVVM_PROP002`

**Symptom:** a field name produces no usable identifier.

**Cause:** the name is `_`, starts with a non-letter (e.g. `_1x`), or otherwise cannot form a property.

**Fix:** rename the field.

## A collection hook never fires on a `sealed` class

**Symptom:** on a `sealed` class, a collection property is not tracked — the getter returns the field directly, no `OnItem…` hooks are emitted, and a defining-only `partial void OnItemAddedTo…(...)` declaration compiles but never runs.

**Cause:** collection tracking is elided when the class is `sealed`, declares no hook implementation with a body in any partial declaration, and has no matching `OnCollectionChanged<T>` on the class or a base.

**Fix:** implement at least one hook with a body (an empty `{ }` body counts), declare a matching `OnCollectionChanged<T>` on the class or a base, or make the class non-sealed.

## A command cannot be bound

**Symptom:** the generated member is `GetMCommand<T>()`, not a property.

**Cause:** the method is generic. A generic method cannot carry `T` on a command instance, so it produces a method.

**Fix:** bind a non-generic command, or call `GetMCommand<T>()` in code.

## The validator does not compile

**Symptom:** `CS8826` for a signature mismatch, or `CS8795` for a missing implementation.

**Cause:** the `private partial bool CanExecute{Name}Command(...)` declaration does not match the generated signature, or `canValidate: true` was set without implementing it.

**Fix:** copy the generated signature exactly — parameter types and names follow the source method; a method with no leading parameter gets `object? parameter`. A generic method's validator repeats its type parameters and constraints.

## A validator throws on a null parameter

**Symptom:** a null-reference exception during layout or `CanExecute`.

**Cause:** WPF asks `CanExecute(null)` for a button without a `CommandParameter`; the pipeline passes null to a reference-typed validator.

**Fix:** null-check the parameter in the validator. A non-nullable value-typed parameter never reaches the predicate; a nullable value-typed one does, with `null`.

## A command parameter type is `internal`

**Symptom:** `CS0053` on the generated property.

**Cause:** a typed command names its parameter type in a public signature.

**Fix:** make the parameter type public, or force the property back to plain `IVeloxCommand` through an interface/base declaration.

## Two commands collapse to one name

**Symptom:** `CS0102` in the generated file.

**Cause:** `Auto` removes every `Async`, so `Save` and `SaveAsync` both become `SaveCommand`.

**Fix:** give one method an explicit name (`[VeloxCommand("SaveNow")]`).

## The generated setter raises `PropertyChanged` twice

**Symptom:** UI work runs twice per change.

**Cause:** the generated setter's path depends on the framework. On CommunityToolkit and Prism the `SetProperty` path already raises, and the generator does **not** also call `OnPropertyChanged`; a double raise there means your own code calls it again. On ReactiveUI and Caliburn the generated setter calls both the framework's raise and `OnPropertyChanged`, so those paths raise twice by design.

**Fix:** on CommunityToolkit/Prism, remove your manual `OnPropertyChanged` call. On ReactiveUI/Caliburn, react in the generated `OnXChanged` partial (it runs once) instead of subscribing to `PropertyChanged`.

## A `[VeloxProperty]` member is ignored in favour of another generator

**Symptom:** the property is not generated.

**Cause:** the member carries `[ObservableProperty]` or `[Reactive]` from another MVVM framework.

**Fix:** remove one of the two attributes. The two generators are not designed to share a property.

## Generated members are duplicated (`CS0101` / `CS0111` / `CS0102` / `CS0756`)

**Symptom:** the compiler reports duplicate type or member definitions in generated files, or the generator runs twice.

**Cause:** an analyzer `ProjectReference` to `VeloxDev.Core.Generator` is active in a Release build where Core already brings the generator package, or both a package and a project reference are active.

**Fix:** make the two mutually exclusive by configuration: `ProjectReference` analyzer in Debug, `PackageReference` in Release. Same-version package references dedupe with the transitive one.

## Two workflow classes with the same name collide

**Symptom:** a generated-file collision for workflow components.

**Cause:** the workflow generator names its file `{ClassName}.g.cs` without a namespace segment; the MVVM/command/tick generators include one.

**Fix:** give the workflow classes distinct names, or split them into separate compilations.

## A low `LangVersion` reports `VELOX_LANGVERSION001`

**Symptom:** the generated code does not compile, or the warning appears.

**Cause:** generated code needs C# 12; the `partial`-property form needs C# 13.

**Fix:** set `LangVersion` to `12` / `latest` for C# 12 code, and to a C# 13-capable SDK for `partial` properties.
