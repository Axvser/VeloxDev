---
name: veloxdev-add-aspects
description: Add aspects to VeloxDev classes with compile-time proxies — mark members with [AspectOriented], reach them through Aop(), and hook behaviour before, instead of, and after the member runs, without editing the member's own body. Use when you need to log, veto, replace or react to an existing member's execution without changing that member.
---

## Responsibility

Wrap behaviour around an existing member — log, veto, replace or react — **without editing its code**. Source generators emit a mirror interface, a proxy class and an `Aop()` extension at build time; `Aop()` returns one cached proxy per instance.

## What it is

⚙ **Compile-time.** The proxy is ordinary C# in your own assembly: no reflection lookup, and it works under trimming and NativeAOT.

⚙ **The proxy exposes public properties and methods, plus fields that carry both an MVVM attribute and `[AspectOriented]`.** A privately marked property or method, or a field with only `[AspectOriented]`, produces no proxy member.

⚙ **Calls must go through `Aop()` to be intercepted.** The mechanics, including the `AOP_…` marker-method pattern for internal calls, are in [marking-and-proxies.md](references/practices/marking-and-proxies.md#calling-through-the-proxy).

⚙ Constructors and events cannot carry the attribute (`AttributeUsage` is `Method | Property | Field`). A public static method is collected but cannot be called through the generated proxy. A field marks the property the MVVM generator creates from it — the property is what gets intercepted.

## Which package

`VeloxDev.Core` — no GUI adapter is involved, and the feature is identical on every GUI.

```powershell
dotnet add package VeloxDev.Core
```

⚙ The AOP runtime is wrapped in `#if NET`. The package ships it in its `net5.0`, `net10.0` and `net11.0` assets, so a `net5.0`-or-later project resolves a compatible asset. A `netcoreapp3.0`, `netstandard2.0` or `netframework4.6.1` target does not define `NET` and gets neither the attribute nor the runtime types.

⚙ `AspectOrientedAttribute` and the hook types live in `VeloxDev.AspectOriented`; `IAspectOriented` is the marker every generated interface inherits. The generator is a separate analyzer package. A NuGet reference to `VeloxDev.Core` brings it into the build; a `ProjectReference` does not carry analyzers. Add `VeloxDev.Core.Generator` in the project that declares the aspects when the project references a checkout or the analyzer is missing — as a package, or as a `ProjectReference` with `OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"`.

⚙ The toolchain floor is Roslyn 4.0+ / VS 2022 17.0+ / .NET SDK 6+. `VeloxDev.Core.Generator.targets` (shipped with the generator package, so it runs when that package is referenced directly) warns `VELOXCFG0001` when the host supplies a `RoslynVersion` whose major version is below 4; with no `RoslynVersion` the check is skipped. `LanguageVersionCheck` warns `VELOX_LANGVERSION001` when `LangVersion` maps below C# 12; set `<LangVersion>12</LangVersion>` or `latest`, which needs Roslyn 4.8+ (a .NET 8 SDK or VS 2022 17.8+).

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

⚙ `Src/Core/VeloxDev.Core/AspectOriented/` — the runtime: `ProxyMembers`, `ProxyHandler`, `AspectHooks`, `IAopHookTarget`, `ProxyEx.SetProxy`, `Aop` (`Map` / `GetTarget`, the weak reverse map), and `AopCache`. `IAspectOriented` is in `Src/Core/VeloxDev.Core/Interfaces/AspectOriented/IAspectOriented.cs`.

⚙ `Src/Generators/VeloxDev.Core.Generator/` — `AopSurface.cs` (interface + proxy), `AopProxy.cs` and `Writers/AopWriter.cs` (the `Aop()` extension), `Base/AopNames.cs` (naming).

⚙ `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/AspectOriented/` — `AopFixture.cs` and `AopProxyTests.cs` cover stage order, replacement, caching/collectability and the error paths.
