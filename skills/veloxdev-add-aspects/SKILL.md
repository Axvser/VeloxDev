---
name: veloxdev-add-aspects
description: Add aspects to VeloxDev classes with compile-time proxies — mark members with [AspectOriented], reach them through Aop(), and hook behaviour before, instead of, and after the member runs, without editing the member's own body. Use when you need to log, veto, replace or react to an existing member's execution without changing that member.
---

## Responsibility

Wrap behaviour around an existing member — log it, veto it, replace it, react to it — **without editing that member's code**. The mechanism is a compile-time proxy: source generators write a mirror interface, a proxy class and an `Aop()` extension while the project builds, and `Aop()` hands you one cached proxy per instance.

## What it is

⚙ **Compile-time.** The generators emit ordinary C# into your own assembly, so an intercepted call costs no reflection lookup and a trimmed or NativeAOT-published app can use it.

⚙ **The proxy exposes public properties and methods, plus fields that carry both an MVVM attribute and `[AspectOriented]`.** A privately marked property or method, or a field with only `[AspectOriented]`, produces no proxy member.

⚙ **Calls must go through `Aop()` to be intercepted.** The mechanics, including the `AOP_…` marker-method pattern for internal calls, are in [marking-and-proxies.md](references/practices/marking-and-proxies.md#calling-through-the-proxy).

⚙ Constructors and events cannot carry the attribute (`AttributeUsage` is `Method | Property | Field`). A public static method is collected but cannot be called through the generated proxy. A field is a way to mark the property the MVVM generator creates from it — the property is what gets intercepted.

## Which package

`VeloxDev.Core` — no GUI adapter is involved, and the feature is identical on every GUI.

```powershell
dotnet add package VeloxDev.Core
```

⚙ The AOP runtime is wrapped in `#if NET`. The package ships it in its `net5.0` and `net8.0` assets, so a `net5.0`-or-later project resolves a compatible asset. A `netcoreapp3.0`, `netstandard2.0` or `netframework4.6.1` target does not define `NET` and gets neither the attribute nor the runtime types.

⚙ `AspectOrientedAttribute` and the hook types live in `VeloxDev.AspectOriented`; `IAspectOriented` is the marker every generated interface inherits. The generator is a separate analyzer package. A NuGet reference to `VeloxDev.Core` brings it into the build; a `ProjectReference` does not carry analyzers. Add `VeloxDev.Core.Generator` in the project that declares the aspects when the project references a checkout or the analyzer is missing — as a package, or as a `ProjectReference` with `OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"`.

⚙ The toolchain floor is Roslyn 4.0+ / VS 2022 17.0+ / .NET SDK 6+ (`VeloxDev.Core.Generator.targets`, which runs when the generator package is referenced directly). That target reports `VELOXCFG0001` only when the host injects `RoslynVersion` and its major version is below 4; when the SDK injects no `RoslynVersion` (some .NET Framework TFMs on a modern host), the check is skipped. The analyzer's `LanguageVersionCheck` warns `VELOX_LANGVERSION001` when `LangVersion` maps below C# 12. Set `LangVersion` to `12` or `latest`; that option needs Roslyn 4.8 or later, so the practical floor is a .NET 8 SDK (or VS 2022 17.8+).

## Where to read next

| You are about to… | Read |
|---|---|
| Mark a field, property or method, and reach the proxy | [references/practices/marking-and-proxies.md](references/practices/marking-and-proxies.md) |
| Install the three hooks and read their return values | [references/practices/hooks.md](references/practices/hooks.md) |
| Call through the proxy, including from inside the class | [references/practices/marking-and-proxies.md](references/practices/marking-and-proxies.md#calling-through-the-proxy) |

## Pitfalls

| Symptom | Read |
|---|---|
| The aspect is installed but nothing fires | [references/pitfalls/aop.md](references/pitfalls/aop.md) |
| A call bypasses the proxy | [references/pitfalls/aop.md](references/pitfalls/aop.md) |
| The generated code fails to compile after marking a member | [references/pitfalls/aop.md](references/pitfalls/aop.md) |
| Replacing a member's return value does not work | [references/pitfalls/aop.md](references/pitfalls/aop.md) |

## Reference

⚙ Source-checkout references: optional, and absent when only `skills/` is present.

⚙ `Examples/AOP/WPF/Demo` and `Examples/AOP/Avalonia/Demo` — two runnable demos: fields and methods marked for interception, a getter hook, a setter hook, a method that is vetoed, and handlers extended into a collection's add and remove.

⚙ `Src/Core/VeloxDev.Core/AspectOriented/` — the runtime: `ProxyMembers`, `ProxyHandler`, `AspectHooks`, `IAopHookTarget`, `ProxyEx.SetProxy`, `Aop` (`Map` / `GetTarget`, the weak reverse map), and `AopCache`. The proxy class itself is generated code. `IAspectOriented` is in `Src/Core/VeloxDev.Core/Interfaces/AspectOriented/IAspectOriented.cs`.

⚙ `Src/Generators/VeloxDev.Core.Generator/` — `AopSurface.cs` (interface + proxy), `AopProxy.cs` and `Writers/AopWriter.cs` (the `Aop()` extension), `Base/AopNames.cs` (the one naming algorithm).

⚙ `Src/Test/Unit/Core/VeloxDev.Core.Test/AspectOriented/` — `AopFixture.cs` and `AopProxyTests.cs` pin stage order, replacement, caching/collectability and the error paths.
