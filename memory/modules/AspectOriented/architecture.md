# AspectOriented — 架构

> 代码：`Src/Core/VeloxDev.Core/AspectOriented/`，契约在 `Src/Core/VeloxDev.Core/Interfaces/AspectOriented/IAspectOriented.cs`。
> 生成器：`Src/Generators/VeloxDev.Core.Generator/`（`AopSurface.cs`、`AopProxy.cs`、`Writers/AopWriter.cs`、`Base/AopNames.cs`、`Base/AnalizeHelper.cs`、`Base/Analizer.cs`）。

---

## 一、这个模块是什么，不解决什么

**是什么。** 给一个**已经写好的 partial 类**加一层「成员的实现可以被换掉」的入口，不改成员自身代码。手段是**编译期生成一对类型**：一个镜像接口，和一个实现它的代理类；调用方从 `Aop()` 拿到代理，代理转调真身。

**代理是消费者程序集里的普通生成代码**：`AopSurface` 直接写 `internal sealed class`，成员体里是写死的 `_target.X(...)`；构造函数收 `_target`，无绑定器、无 `Reflection.Emit`、无 `dynamic`。

**两个半场，缺一不成**：

| 半场 | 位置 | 产物 |
|---|---|---|
| 编译期 | `AopSurface.cs`（镜像接口 + 代理实现，自身是 `IIncrementalGenerator`）+ `AopProxy.cs` / `Writers/AopWriter.cs`（扩展方法类） | `<类>_<ns段>_Aop`（接口）、`<类>_<ns段>_AopProxy`（代理类）、`<类>_<ns段>_AopExtensions`（扩展类） |
| 运行期 | `Aop.cs` / `AopCache.cs` / `AspectHooks.cs` / `ProxyEx.cs` | 代理的创建与缓存、钩子表、代理→真身反查 |

**不解决什么：**

| 你以为在模块内 | 实际 |
|---|---|
| 拦截构造函数 / 字段 / 静态成员 / 事件 | **不支持**。`AspectOrientedAttribute` 的 `[AttributeUsage]` 只有 `Method \| Property \| Field`，字段那条只让生成器为它**生成出来的属性**挂钩 |
| 拦截「类内部对自身的调用」 | **不拦截**。代理是**另一个对象**，`this.Foo()` 直接走真身。写法见 `Examples/AOP/WPF/Demo/TeamViewModel.cs` 的 `OnMemberAdded` → `this.Aop().AOP_OnMemberAdded(...)` |
| 拦截未标记的成员 | 生成器只收**带标记且满足可见性**的成员（`AopSurface.GenerateSource` 的字段 / 属性 / 方法三个过滤分支）；跨 partial 声明由 `AnalizeHelper.Members(classSymbol)` 合并 |
| 非 public 成员 | **静默跳过**：类仍被判为 AOP 类（`AnalizeHelper.IsAopClass`），接口里没有该成员，`Aop()` 照常返回 |
| 重载方法 / 表达式体属性 | **生成代码编译失败**（CS0102 / CS0548），见 §七 |
| 在 `netstandard2.0` / `net461` 上降级 | **不存在**。运行期文件全包在 `#if NET` 里；`VeloxDev.Core.csproj` 的 `TargetFrameworks` 含这两个 TFM，其上命名空间不编译 |
| 静态类 / 结构体 | 结构体不进 `Analizer.Filters.IsCandidateClass`（只取 `ClassDeclarationSyntax`）；`partial static class` 会进入生成器，但生成的代理以它为字段/实例类型，编译失败 |

**Core 与适配器都不消费它**：`Src/Adapters/` 下没有引用 `VeloxDev.AspectOriented`；使用场景在 `Examples/AOP/WPF`、`Examples/AOP/Avalonia` 与 `skills/veloxdev-add-aspects/SKILL.md`。

---

## 二、产物、一次遍历、一个命名算法

**产物一：镜像接口**，命名空间 `VeloxDev.AopInterfaces`（`AopNames.InterfaceNamespace`），基接口是 `IAspectOriented`（空标记）与 `IAopHookTarget`（带 `SetHooks(string, AspectHooks?)`）。

**产物二：代理实现类**，`internal sealed class <接口名>Proxy : <接口>`，与接口同命名空间；持有 `_target`，以及每个可挂钩成员一个 `AspectHooks?` 字段。

**产物三：扩展方法类**，命名空间 `VeloxDev.AspectOriented`，`Aop()` 一个方法（`AopWriter.WriteExtension`）。

### 接口与代理是同一次遍历的两个渲染

`AopSurface.GenerateSource` 只走一遍成员列表，把结果同时喂给接口声明和 `WriteProxy`。成员来源是 `AnalizeHelper.Members(classSymbol)`（**所有 partial 声明**），签名来自 `Hookable.Signature` / `HookableProperty.Type`，两边结构上一致。字段分支要求同时带 MVVM 特性（属性名文本含 `Observable` 或 `Property`）与 `[AspectOriented]`，产出的是**推导出的属性名**（`_name` → `Name`，`AnalizeHelper.GetPropertyNameByFieldName`）；属性与方法分支只收 `public` + `[AspectOriented]`。

### 命名只有一处算法

接口名、代理名、命名空间段的算法集中在 `Base/AopNames.cs`：`ProxyFor` = `InterfaceFor + "Proxy"`，`Segment` 对全局命名空间返回 `Global`。扩展类名 `WriteExtension` 使用同一个 `AopNames.Segment`。

### 类仍然必须 `partial`

`AopWriter.GenerateBaseInterfaces()` 返回 `[]`；共享管线的 `Analizer.Filters.IsCandidateClass` 只放行 partial 类，于是非 partial 类不生成 `Aop()`，调用方拿到 CS1061「未包含 Aop 的定义」。`AopWriter.Initialize` 用符号调 `AnalizeHelper.IsAopClass`，因此成员分散在多个 partial 文件也能识别。

用户类不实现生成接口，在真身上装切面因此是**编译错误**（`ProxyEx.SetProxy` 的 `where T : IAspectOriented` 过不去）；`IAopHookTarget` 由生成的代理实现。

---

## 三、一次拦截的完整流向

```
调用方
  │  data.Aop()                      ← 生成的扩展方法（AopWriter.WriteExtension）
  ▼
AopCache.Resolve<TClass,TInterface>(instance, factory)          AopCache.Resolve
  │  ConditionalWeakTable<TClass,TInterface> 命中就返回，未命中跑 factory
  ▼ factory（只在首次）
new <接口名>Proxy(x); Aop.Map(p, x)      AopSurface.WriteProxy / Aop.Map
  ▼
调用方持有代理（接口类型）
  │  p.SetProxy(ProxyMembers.X, "成员名", start, coverage, end)
  ▼
ProxyEx.SetProxy<T>                                            ProxyEx.SetProxy
  ├ target is not IAopHookTarget ⇒ 抛 InvalidOperationException
  ├ 键 = "get_" + 名 / "set_" + 名 / 方法名
  └ hookTarget.SetHooks(key, new AspectHooks(start, coverage, end))
  ▼
调用方经代理调用成员
  ▼
生成的成员体（AopSurface.WriteProxy）
  ├ h = 本成员那个 AspectHooks? 字段
  ├ h is null ⇒ 直接 _target.X(...) / return _target.X        ← 快路径
  ├ r0 = h.Start?.Invoke(args, null)
  ├ r1 = h.Coverage is null ? 真身调用 : h.Coverage.Invoke(args, r0)
  └ h.End?.Invoke(args, r1)                                     ← 返回值丢弃
  ▼
返回值 = r1
```

**三个阶段是「替换」而不是「环绕」**：`coverage` 非 null 时真身完全不执行。getter 的 `args` 为 `null`；setter 的 `args` 是 `[value]`，其 `end` 收到 `previous = null`；方法按参数表打包 `object?[]`。

**`SetHooks` 的键是 switch，未知键抛 `ArgumentOutOfRangeException`**（`AopSurface.WriteProxy` 生成的 `SetHooks` 与 `AopFixture` 测试）。

---

## 四、两个弱表，与代理回收

| 表 | 类型 | 键 / 值 | 谁写 |
|---|---|---|---|
| `Aop._proxyToTarget` | `ConditionalWeakTable<object, object>` | 代理 → 真身 | `Aop.Map`（生成的 `Aop()` 调用） |
| `AopCache.Entry<TClass,TInterface>.Instances` | `ConditionalWeakTable<TClass,TInterface>` | 真身 → 代理 | `AopCache.Resolve` 的 `GetValue` |
| 每个成员的 `AspectHooks?` 字段 | 代理实例字段 | 成员键 → 三元组 | 生成的 `SetHooks`（`AopSurface.WriteProxy`） |

代理与真身一起被回收：没有静态强引用表。回归钉在 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/AspectOriented/AopProxyTests.cs` 的 `AProxyIsCollectableOnceItsTargetIs`。

---

## 五、不变量

1. **`SetProxy` 必须在代理上调用**。运行期守卫是 `target is not IAopHookTarget` ⇒ 抛；对生成代理这一条由编译期约束挡住。运行期那半针对手写的 `IAspectOriented`（空标记接口谁都能实现）。
2. **`IAopHookTarget` 是安装面，由生成的代理实现**，经 `ProxyEx.SetProxy` 抵达。
3. **键是「裸成员名」加前缀**：属性 `get_X` / `set_X`，方法用方法名原文。Getter 与 Setter 是两条独立注册。
4. **三阶段在生成的成员体里同步执行**：`start` 收到 `previous = null`；`end` 收到 `R1`，返回值被丢弃。
5. **`coverage` 为 null 才调真身**；非 null 时真身不执行，setter 的 coverage 分支也不写 `_target`。
6. **钩子是每代理一份、可覆盖不可叠加**：`SetHooks` 是赋值；传 `null` 清除该成员全部切面。
7. **`Aop.Map` 用 `Add`**：同一代理被 Map 两次抛 `ArgumentException`。生成的工厂只在缓存未命中时跑。
8. **每个成员一个专属字段**，字段名由成员键推导（`AopSurface.WriteProxy` 与 `Slot`）；重载成员因此撞槽。
9. **`AopCache` 的 `TInterface` 带 `DynamicallyAccessedMembers(PublicParameterlessConstructor)`**：只用于满足 `ConditionalWeakTable<TKey,TValue>` 的裁剪标注，实际走带工厂的 `GetValue`，不调用 `GetOrCreateValue`。

---

## 六、入口：我要改 X，先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 「哪些成员会出现在代理上」（可见性、字段→属性、接口形状） | `Src/Generators/VeloxDev.Core.Generator/AopSurface.cs`（`GenerateSource` 的字段 / 属性 / 方法三个过滤分支） |
| 生成出来的成员体（三阶段、快路径） | 同上 `WriteProxy` |
| 「哪个类算 AOP 类」 | `Src/Generators/VeloxDev.Core.Generator/Base/AnalizeHelper.cs`（`IsAopClass`、`HasAspectOriented`、`Members`） |
| `Aop()` 扩展方法 | `Src/Generators/VeloxDev.Core.Generator/Writers/AopWriter.cs`（`WriteExtension`） |
| 接口 / 代理 / 命名空间段的名字 | `Src/Generators/VeloxDev.Core.Generator/Base/AopNames.cs` |
| 三阶段顺序与返回值语义 | `AopSurface.WriteProxy`（属性 getter 块、属性 setter 块、方法块） |
| 成员名 → 键 | `ProxyEx.SetProxy` 的 switch 与生成的 `SetHooks` switch 必须成对 |
| 代理缓存与复用 | `AopCache.cs`（`Entry<,>`、`Resolve`） |
| 代理→真身 | `Aop.cs`（`Map`、`GetTarget<TTarget>`） |
| 「特性标上去没反应」 | 依次查 `AopSurface.GenerateSource` 的可见性/特性过滤、`AnalizeHelper.HasAspectOriented` 的文本匹配、类是否 partial（`Analizer.Filters.IsCandidateClass`） |

---

## 七、陷阱（带依据）

1. **重载成员 = 生成代码编译失败**。两个同名方法推导出同名槽位 `_hooks_{名}`（`AopSurface.WriteProxy` / `Slot`），CS0102；`SetHooks` 的 switch 也会重复 `case`。报错落在 `obj/…/AopSurface/*.g.cs`。重载方法不可标。
2. **表达式体属性 = 生成代码编译失败**。`AopSurface.GenerateSource` 的属性分支在 `property.AccessorList` 为 null 时 `hasGetter`/`hasSetter` 均为 false，生成 `{ }`（CS0548）。写成 `{ get; }` 或 `{ get; set; }`。
3. **字段只标 `[AspectOriented]` 不生效**。字段过滤还要求另一个属性文本含 `Observable` 或 `Property`（`[VeloxProperty]`、`[ObservableProperty]` 都算）；不满足时接口里没有该成员，且无诊断。
4. **字段那条路的接口访问器恒为 `{ get; set; }`**（`AopSurface.GenerateSource` 的 `accessorList(get: true, set: true)`）——接口上有 setter 不等于真身可写；属性那条路按真身的 public 访问器生成。
5. **成员标记用语法文本，目标类触发用符号**。`Analizer.Filters.Targets` 的触发特性清单含 `VeloxDev.AspectOriented.AspectOrientedAttribute`（符号匹配）；`AnalizeHelper.HasAspectOriented` 与 `AopSurface` 的过滤用 `attribute.Name.ToString() == "AspectOriented"`（简单名文本匹配）。别名、带命名空间全称的写法不保证命中；另一个同简单名叫 `AspectOriented` 的特性也会命中。
6. **裁剪/AOT**：`AopCache` 的 `TInterface` 标注只是为让 `ConditionalWeakTable` 的 IL2091 满足，不要求具体接口有公共无参构造（见 `AopCache.Resolve` 的 remarks）。代理是普通生成代码，AOT 发布不依赖 `Reflection.Emit`。
7. **没有 `AopInterface` / `ProxyInstance` 文件**；接口、代理由 `AopSurface.cs` 产出，扩展由 `AopWriter.cs` 产出。
