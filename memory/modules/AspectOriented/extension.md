# AspectOriented — 扩展

> 面向「我要加一个新东西」和「我要挂一个切面」。架构见 [architecture.md](architecture.md)。
> 生成器文件在 `Src/Generators/VeloxDev.Core.Generator/`（`AopSurface.cs`、`AopProxy.cs`、`Writers/AopWriter.cs`、`Base/AopNames.cs`、`Base/AnalizeHelper.cs`、`Base/Analizer.cs`）。
> 本模块没有 `adapters/`：不存在平台轴，运行期 .cs 全在 `#if NET` 内，`Src/Adapters/` 下无人引用它。

---

## 一、扩展点在哪

| 扩展点 | 具体成员 / 位置 | 谁调 |
|---|---|---|
| 标记一个成员 | `[AspectOriented]`（`AspectOrientedAttribute` 的 `[AttributeUsage]`），可标方法 / 属性 / 字段 | 用户 |
| 拿到代理 | `Aop()` 扩展方法，由 `Writers/AopWriter.WriteExtension` 生成 | 用户 |
| 安装钩子 | `SetProxy(ProxyMembers, string, start, coverage, end)`（`ProxyEx.SetProxy`） | 用户，拿到代理后 |
| 代理 → 真身 | `Aop.GetTarget<TTarget>(proxy)`（`Aop.GetTarget`） | 用户 |
| 决定「哪些成员进代理」 | `AopSurface.GenerateSource` 的三个分支（字段 / 属性 / 方法） | 生成器作者 |
| 决定「哪种类算 AOP 类」 | `AnalizeHelper.IsAopClass` / `HasAspectOriented` | 生成器作者 |
| 拦截语义（三阶段顺序与返回值） | `AopSurface.WriteProxy` | 生成器作者 |
| 代理的安装面（键 → 槽位） | 生成的 `IAopHookTarget.SetHooks`（`AopSurface.WriteProxy`） | 生成器作者 |

用户侧的调用形状：`ProxyHandler` 是 `object? (object?[]? parameters, object? previous)`（`AspectHooks.cs`）。

---

## 二、官方做法 vs 看着能编译、但错的捷径

### 1. 「我把 `[AspectOriented]` 标上去了，为什么没反应」

| 看着能编译 | 实际 | 依据 |
|---|---|---|
| 在**字段**上只标 `[AspectOriented]` | 接口里没有该成员；字段那条路还要求另一个属性文本含 `Observable` 或 `Property` | `AopSurface.GenerateSource` 的字段过滤分支；`skills/veloxdev-add-aspects/references/practices/marking-and-proxies.md` §Marking members |
| 标 `private` / `internal` 成员 | **静默跳过**；类仍被判为 AOP 类，接口里没有该成员，`Aop()` 照常返回 | `AopSurface.GenerateSource` 属性/方法分支的 `PublicKeyword` |
| 类不是 `partial` | `Aop()` 不生成，调用方报 CS1061；共享管线 `Analizer.Filters.IsCandidateClass` 只放行 partial 类 | `Base/Analizer.cs` |
| 目标是 `struct` | 不在 `ClassDeclarationSyntax` 候选内 | `Base/Analizer.cs` |
| 目标是 `static class` | 会进入生成器，但代理持有静态类型字段并实现实例成员，生成代码编译失败 | `AopSurface.WriteProxy` |

**官方做法**：字段标 MVVM 特性 + `[AspectOriented]`；属性 / 方法标 `[AspectOriented]` 且为 `public`；类保持 `partial`。属性的 getter 与 setter 是两条独立钩子（`get_X` / `set_X`），要分别装。

### 2. 「切面装上了，但调用绕过去了」

| 写法 | 结果 |
|---|---|
| `data.Aop().Name = "x"` | 切面跑 |
| `data.Name = "x"` | **不跑**：没经过代理 |
| 类内部 `this.Reset()` | **不跑**：代理是另一个对象 |

**官方做法**：内部调用改成经代理转发，照抄 demos 的 `AOP_` 标记方法模式（`Examples/AOP/WPF/Demo/TeamViewModel.cs`、`Examples/AOP/Avalonia/Demo/ViewModels/TeamViewModel.cs`）。

在真身上装 `SetProxy` 由编译期 `where T : IAspectOriented` 挡住（用户类不实现生成接口，`AopWriter.GenerateBaseInterfaces()` 返回 `[]`）；手写的 `IAspectOriented` 由运行期 `target is not IAopHookTarget` 守卫抛 `InvalidOperationException`。

### 3. 「我想改返回值，用 `end`」

`end` 的返回值被丢弃；只有 `coverage` 的返回值成为成员返回值。`coverage` 非 null 时真身不执行，要改结果只能写 `coverage` 并自己重放真身逻辑。`start` 的 `previous` 恒为 `null`；getter 的读取值出现在 `end` 的 `previous`；setter 的 `end` 的 `previous` 为 `null`，写入值在 `parameters?[0]`（`AspectHooks` 的 `ProxyHandler` 文档）。

### 4. 「我懒得装了，直接 new 一个实现类塞过去」

镜像接口的实现类由生成器产出为 `internal sealed class <接口>Proxy`。手写实现可以编译，但 `AopCache.Resolve` 以真身实例为键，缓存与 `Aop.Map` 只认生成的代理；手写实例不会被缓存路径返回。

---

## 三、给一个现有类加切面：步骤清单

1. **标记成员。** 字段：`[VeloxProperty][AspectOriented] private string _name;`。属性 / 方法：`[AspectOriented]` + `public`。
2. **确认类是 `partial`。** 共享管线的 `Analizer.Filters.IsCandidateClass` 只放行 partial 类。
3. **构建。** 产物在 `VeloxDev.AopInterfaces` / `VeloxDev.AspectOriented` 命名空间下：`<类>_<ns段>_Aop.g.cs`（接口）、`<类>_<ns段>_AopProxy.g.cs`（代理）、`<类>_<ns段>_AopExt.g.cs`（扩展）。查看落盘文件要加 `-p:EmitCompilerGeneratedFiles=true`，路径为 `obj/<配置>/<TFM>/generated/VeloxDev.Core.Generator/VeloxDev.Generators.{AopSurface,AopProxy}/`；文件不在那里不等于生成器没跑。
4. **构造后装钩子。** `var p = obj.Aop(); p.SetProxy(ProxyMembers.Getter|Setter|Method, nameof(类.成员), start, coverage, end);` 代理按实例缓存（`AopCache.Resolve`）；重复装同一成员是替换（生成的 `SetHooks` 赋值），传 `null` 清除。
5. **内部自调用走代理**（若切点会被类自己调用）。照抄 demos 的 `AOP_` 转发方法。
6. **不要标记重载方法或表达式体属性**（见 architecture.md §七）。

模板位置：`Examples/AOP/WPF/Demo/`（`TeamViewModel.cs`、`MainWindow.xaml.cs` 的 `ConfigureAOP`）与 `Examples/AOP/Avalonia/Demo/ViewModels/TeamViewModel.cs`。

---

## 四、联动清单（改这里 = 必须同步改那几处）

生成器与运行期各有自己的「成员种类」概念，只在编译产物层面相遇。漏一处不会报错，而是静默少一个能力。

### 1. 加一种可拦截的成员种类（例如索引器、事件）

| # | 文件 | 要加什么 | 漏了的后果 |
|---|---|---|---|
| 1 | `Src/Generators/VeloxDev.Core.Generator/AopSurface.cs` | 新分支，把成员的接口形状与代理实现一起产出（同一次遍历，见 `Hookable` / `HookableProperty`） | 接口里没有它，钩子无处可挂 |
| 2 | `Src/Core/VeloxDev.Core/AspectOriented/ProxyEx.cs` 的 `ProxyMembers` 枚举 + `SetProxy` 的键推导 `switch` | 新枚举值 + 一个 `case` | 键算错，生成的 `SetHooks` 抛 `ArgumentOutOfRangeException` |
| 3 | `AopSurface.cs` 的 `Slot` / `WriteProxy` | 新键推导出不重复且合法的字段名 | 两个成员撞槽，生成代码 CS0102 |
| 4 | 生成的 `SetHooks` switch（`AopSurface.WriteProxy`） | 新增 `case` | 装了不生效，被 `default` 抛出 |
| 5 | `Src/Generators/VeloxDev.Core.Generator/Base/AnalizeHelper.cs` 的 `HasAspectOriented` | 若新种类带新特性名，要一并认 | 整类被判为「无 AOP 成员」 |

槽名由成员键推导（`Slot`），键不重复与字段不重复是同一件事。

### 2. 加一个触发整个生成管线的特性

`Base/Analizer.cs` 的 `TriggerAttributes` 是硬编码清单（`VeloxDev.AspectOriented.AspectOrientedAttribute` 在其中）。新特性不进去，`Filters.Targets` 从不命中该类。该表由所有生成器共用，改它会影响其它生成器；其它落点见 `memory/modules/VeloxDev.Core.Generator/`。

### 3. 改接口 / 代理 / 命名空间段的拼接方式

只改 `Base/AopNames.cs`。接口名与代理名由 `InterfaceFor` / `ProxyFor` 派生，扩展类名使用同一个 `Segment`（`AopWriter.WriteExtension`）。不要在任何一处重新手写拼接；三者必须对同一个类给出一致名字。

### 4. 回归位置

`Src/Adapters/` 没有 AOP 使用者，回归依靠 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/AspectOriented/` 与 `Examples/AOP/` 目录下的两个 demo。
