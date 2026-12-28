# DynamicTheme — 扩展

> 面向「我要加一个主题 / 一个转换器 / 一个平台」和「我要让这个属性跟着主题动」。架构见 [architecture.md](architecture.md)。
> 下文不带路径的 `Theme.cs` 指 `Src/Generators/VeloxDev.Core.Generator/Theme.cs`（生成的 `Theme` / `InitializeTheme`）。

---

## 一、扩展点在哪

| 扩展点 | 具体成员 / 位置 | 谁实现 |
|---|---|---|
| 声明「哪个属性、哪些主题、什么值」 | `[ThemeConfig<TConverter, TTheme1..Tn>(属性名, [主题1的构造参数], [主题2的...], ...)]`（`ThemeConfigAttribute.cs`，arity 3..8） | 用户 |
| 主题是什么 | 实现空标记 `ITheme`（`Src/Core/VeloxDev.Core/Interfaces/DynamicTheme/ITheme.cs`）；Core 带 `Dark.cs` / `Light.cs` | 用户 / Core |
| 字符串怎么变成值 | `IThemeValueConverter.Convert(Type targetType, string propertyName, object?[] parameters)`（`IThemeValueConverter.cs`） | 适配器 |
| 主题对象的运行期面 | `IThemeObject`（`IThemeObject.cs`）：`InitializeTheme`、`ExecuteThemeChanging` / `ExecuteThemeChanged`、`SetThemeValue` / `RestoreThemeValue`、`GetStaticThemeCache` / `GetActiveThemeCache`；生成器全部实现 | 生成器 |
| 这个平台画得出来吗 | 该家 `Interpolator.CreateScheduler`（返回 `null` = 画不出来） | 适配器 |
| 让平台接缝生效 | `ThemeManager.SetPlatformInterpolator<T>(T)`（`ThemeManager.cs`），remarks 约定每进程一次；代码不阻止重复调用，最后一次赋值胜出 | 用户 |
| 起点的取法 | `ThemeManager.StartModel`（默认 `Cache`） | 用户 |
| 设置当前主题 | `ThemeManager.Current`（默认 `typeof(Dark)`，`internal set`）；公开入口 `ThemeManager.SetCurrent<T>()` | 用户 / Core |
| 运行期覆盖单个属性 | 生成的 `SetThemeValue<T>(propertyName, newValue)` / `RestoreThemeValue<T>(propertyName)` | 用户 |
| 切换的成对回调 | `partial void OnThemeChanging(Type?, Type?)` / `OnThemeChanged(Type?, Type?)`（生成器声明） | 用户实现 |
| 现在该显示什么 | 生成的 `UpdatePropertyToCurrentTheme(string)` / `UpdateAllPropertiesToCurrentTheme()` | 用户调用 |
| 接入主题系统 | 生成的 `InitializeTheme()` | 用户必须调 |

---

## 二、官方做法 vs 看着能编译、但错的捷径

### 1. 忘记调 `InitializeTheme()` ⇒ 对象对切换完全免疫

`ThemeManager.Register` 的生产调用者是生成的 `InitializeTheme()`（字符串在 `Theme.cs` 生成体里；测试 `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/DynamicTheme/ThemeTransitionTests.cs` 的手写 `Subject` 直接调它）。`ThemeCache.RegisterType` 在生产路径同样只由生成的 `InitializeTheme` 懒注册调用（测试 `ThemeCacheIsolationTests` 直接调）。

**错的做法**：写了 `[ThemeConfig<...>]`、编译通过、属性也有值，但切换主题时 `activeThemes` 里没有它。

**官方做法**：在构造/`InitializeComponent()` 完成后调一次（`Examples/Theme/WPF Trimmed/Demo/MainWindow.xaml.cs` 的 `InitializeTheme` 调用）。

### 2. 用动画切换却不调 `SetPlatformInterpolator`

`RunSwitch` 的 `interpolator is null || groups.Count == 0` 分支走 `ApplyImmediately`（`ThemeManager.RunSwitch`）。不调它不报错，只是有动画的切换静默退化为瞬切。

当前调用点：`Examples/Theme/WPF/Demo/App.xaml.cs`、`Examples/Theme/WPF Trimmed/Demo/MainWindow.xaml.cs`、`Examples/Theme/Avalonia/Demo/App.axaml.cs`、`Examples/Theme/Avalonia Trimmed/Demo/Views/MainWindow.axaml.cs`；`Src/Adapters/` 里没有；`Src/` 里测试 `ThemeTransitionTests.cs`。对适配器而言这是用户责任。

**官方做法**：`ThemeManager.SetPlatformInterpolator(new Interpolator());`（每家适配器各有一个 `Interpolator`）。

### 3. 让「这个平台画不出这个属性」变成「整个平台画不出主题」

`CreateScheduler` 只返回 `null` 一种「不行」的答案，`RunSwitch` 的处理是**整场退化**（`ThemeManager.RunSwitch` 中 scheduler 返回 `null` 或抛出的分支），不是跳过单个目标。

**错的做法**：为「某家平台没有 Brush 采样器」让 `CreateScheduler` 返回 `null`，结果是该次切换里所有属性、所有目标全部瞬切。表达「画不出」的位置是采样器注册：缺某类型的 sampler 时该属性被 `Prepare` 跳过、由 `ApplyHeldValues` 收尾跳变。各家 sampler 覆盖见 `memory/modules/TransitionSystem/adapters/` 下对应平台文件。

### 4. 手写 `IThemeObject` 而不是用生成器

可以（`ThemeTransitionTests.cs` 的 `Subject`），但要自己补三件生成器代做的事：`ThemeCache.RegisterType(...)`、`ThemeManager.Register(this)`、按 `Current` 写初值。少一件就静默无效。

其余情况用生成器：`[ThemeConfig]` 标在非 partial 类上时 `GenerateThemeConfigClass` 的 `isPartial` 检查返回空串；属性名全部写错时 `configRegistrations.Count == 0` 也返回空串——都是零产物、零诊断。标在继承来的属性上可以：生成器沿 `classSymbol.BaseType` 链找属性（`Theme.cs` 的 `propertySymbol` 查找循环）。

---

## 三、新增一个主题对象的步骤清单

1. 类上标 `[ThemeConfig<TConverter, 主题1, 主题2, ...>(nameof(属性), [主题1的构造实参], ...)]`，**一个属性一行**，可叠加（`AllowMultiple = true`）。最少 1 转换器 + 2 主题（arity 3）；生成器支持到 arity 7，即最多 **1 转换器 + 6 主题**（见 §四·4）。
2. 类必须是 `partial`（`Theme.cs` 的 `isPartial` 检查）。
3. 属性必须是**可读写的实例属性**，且能在类或基类链上找到（`propertySymbol == null` 时该条 `continue`）。
4. 构造后调 **`InitializeTheme()`**。
5. 要用动画：调 `SetPlatformInterpolator(...)`，并按需设 `StartModel`（默认 `Cache`）。
6. 切换：`ThemeManager.Transition<Light>(effect)` 或 `ThemeManager.Jump<Light>()`。`effect` 必须是该平台自己的 `ITransitionEffect<TPriority>` 实例，且切换期间不要改它（`ThemeManager.Transition` 的 `<remarks>`；共享实例见 `memory/modules/TransitionSystem/architecture.md` §七）。
7. 需要切换中/后做事：实现 `partial void OnThemeChanging` / `OnThemeChanged`。
8. 需要局部覆盖：`SetThemeValue<Light>(nameof(属性), value)` / `RestoreThemeValue<Light>(nameof(属性))`；两者都会紧接着调用 `UpdatePropertyToCurrentTheme(propertyName)`。

范本：`Examples/Theme/WPF/Demo/ThemeTile.cs`、`Examples/Theme/WPF Trimmed/Demo/MainWindow.xaml.cs`、`Examples/Theme/Avalonia/Demo/App.axaml.cs` 的 `SetPlatformInterpolator`。

---

## 四、联动清单（改这里 = 必须同步改那几处）

### 1. 加一个转换器（平台侧）

本模块没有 `adapters/` 子目录：转换器这条平台轴只影响「哪些属性类型能被声明」；动画侧平台差异在 `memory/modules/TransitionSystem/adapters/` 下对应平台文件。

| # | 做什么 | 依据 |
|---|---|---|
| 1 | 在该家的 `ThemeValueConverters.cs` 加一个实现 `IThemeValueConverter` 的类（Avalonia 在 `DynamicTheme/`，其余在 `TransitionSystem/`），命名空间 `VeloxDev.DynamicTheme` | 各家同名类各写一份 |
| 2 | **必须有无参构造** | 生成器内联 `Activator.CreateInstance(typeof(...))`（`Theme.cs` 的 `convertExpr`） |
| 3 | 类名要能作为特性泛型实参裸写 | 用户在 `[ThemeConfig<BrushConverter, ...>]` 里写短名，靠 `using VeloxDev.DynamicTheme;` |

Jalium 没有 `ThemeValueConverters.cs`；核对以 `Src/Adapters/VeloxDev.Jalium/` 为准。

**主题可声明的类型有界**：平台原生类型的构造（各家 `ThemeValueConverters.cs` 里的具名转换器、资源查找、Brush 特例）＋ 可插值的自定义类型（作者用 `[ThemeConfig<MyConverter, …>]` 指定自己的转换器）。其它类型返回 `null`。各家都用显式转换表，不用 `TypeDescriptor.GetConverter(Type)`（它带 `RequiresUnreferencedCode`；WPF 与 WinForms 的 `ObjectConverter` 注释写明刻意不用）。

### 2. 加一个主题类型（例如 `Solarized`）

| # | 做什么 | 依据 |
|---|---|---|
| 1 | 加一个 `ITheme` 空标记类（`Dark.cs` / `Light.cs` 是范本） | `Src/Core/VeloxDev.Core/Interfaces/DynamicTheme/ITheme.cs` |
| 2 | 该主题要覆盖的每一条 `[ThemeConfig]` 都要改：arity 加 1、补一个构造实参数组 | 泛型参数个数 = 1 转换器 + N 主题 |
| 3 | 主题数 > 6 需要先做 §四·4 | `Theme.cs` 只注册 arity 3..7 |

不需要在 `Theme.cs` 里注册任何东西：主题类型是运行期 `Type` 键，生成器不认识具体主题。`Current` 默认 `typeof(Dark)`；换默认主题改 `ThemeManager.Current` 初始值。

### 3. 加一家平台（主题 + 动画都支持）

1. 该家要有 `Interpolator`（含 `CreateScheduler` 与 sampler 注册）——契约见 `memory/modules/TransitionSystem/extension.md`。
2. 该家要有 `ThemeValueConverters.cs`，覆盖想支持的属性类型。
3. 用户侧调 `SetPlatformInterpolator`。
4. 不要为了「某类型画不出来」让 `CreateScheduler` 返回 `null`（§二·3）。

### 4. 让 arity 8（7 个主题）可用：多处必须同改

Core 已有 `ThemeConfigAttribute<TConverter, TTheme1..TTheme7>`（`ThemeConfigAttribute.cs`），但 `Theme.cs` 的 `Initialize` 只注册 arity `` `3 ``–`` `7 `` 的提供器。补齐位置：

| # | 位置 | 改什么 |
|---|---|---|
| 1 | `Src/Core/VeloxDev.Core/DynamicTheme/ThemeConfigAttribute.cs` | 已存在，无需改 |
| 2 | `Src/Generators/VeloxDev.Core.Generator/Theme.cs` 的 `Initialize` | 加 `ForAttributeWithMetadataName("...ThemeConfigAttribute\`8", ...)` 提供器 |
| 3 | `Theme.cs` 的 `Combine` 链与解构 | 当前是定长嵌套元组 `var ((((classes3, classes4), classes5), classes6), classes7) = combined;`；加提供器要加一层 `.Combine(...)`、改解构并把新集合加进 `allItems` |
| 4 | `Examples/Theme/WPF Trimmed/Demo/MainWindow.xaml.cs` 的注释 | 改掉「at most one Converter plus seven Themes」（代码当前只支持 1 转换器 + 6 主题） |

漏第 3 步是编译错误，不是静默无效。

### 5. 改「一场切换包含哪些属性」

判定在目标生成的 `GetStaticThemeCache()`（返回 `ThemeCache.GetStaticForType(this.GetType())`）、`GetActiveThemeCache()` 与 `ThemeManager.PrepareSamplers` 的过滤条件（起点或终点取不到就跳过；`EndValue is null` 在 `BuildState` 里跳过）。加「某类属性默认不参与」的规则改 `PrepareSamplers`；改「声明出哪些属性」改生成器。

### 6. 与别的模块的联动

- 动画语义、时间轴、scheduler 契约全部在 TransitionSystem；本模块是它的入口 B，见 `memory/modules/TransitionSystem/architecture.md` §三·入口 B 与 `extension.md` 的手工驱动范本。
- 平台是否能动、各家 sampler 覆盖见 `memory/modules/TransitionSystem/adapters/` 下对应平台文件；不要在这里重复七份差异。
- 没有共享转换器缓存：生成器内联 `Activator.CreateInstance`（`Theme.cs` 的 `convertExpr`）；`converterKey` 是赋值后未再引用的局部变量（注释 `only placeholder—converter created inline`）。要做转换器缓存需从这里设计。
