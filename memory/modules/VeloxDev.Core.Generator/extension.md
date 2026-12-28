# VeloxDev.Core.Generator — 扩展

> 代码：`Src/Generators/VeloxDev.Core.Generator/`。**本文件里不写全路径的文件名都指这个目录**（`Base/Analizer.cs`、`Writers/MVVMWriter.cs`、`Theme.cs` …）。
> 架构与流向见 [architecture.md](architecture.md)。

---

## 一、先分类：你要加的是哪一种

| 你想做的事 | 去哪一节 | 一次要动几处 |
|---|---|---|
| A. 让一个新的**特性**触发 `Filters.Targets` 管线的代码生成 | §二·A | **至少 3 处**（候选清单 + writer + 生成器类），详见 §五 |
| B. 给已有生成器加一种**产物形状**（多生成一个成员/多写一份文件） | §二·B | 1–2 处 |
| C. 加一个**全新生成器**（新的一类契约） | §二·C | 4 处 |
| D. 加一个**特性元数**（如 `ThemeConfigAttribute\`8`） | §二·D | 2 处 |
| E. 改「谁算 AOP 类」之类的**判定** | §二·E | 1 处，但会静默改变行为 |

**判据**：先问「这个新能力是哪些类会被处理变了，还是处理出来的东西变了」。走 `Filters.Targets` 的生成器，前者必须动 `Base/Analizer.cs` 的 `TriggerAttributes`；后者才动 writer。**只动 writer 不动清单 = 新特性永远不触发，且不报错。**（`Theme`、`AIContextTree`、`VeloxJson`、`LanguageVersionCheck` 不走该清单，见 architecture §二。）

---

## 二、扩展点逐个说

### A. 加一个新的触发特性

三个位置，缺一不可：

1. **`Base/Analizer.cs` 的 `TriggerAttributes`**（`readonly string[]`）—— 加一条**元数据名**（`Namespace.Type+嵌套名`，泛型特性带 `` `1 `` 这类元数后缀，照表里 `WorkflowBuilder+TreeAttribute\`1` 与无泛型 `WorkflowBuilder+TreeAttribute` 的写法）。这是**所有走 `Filters.Targets` 的生成器共用的同一张表**。
2. **写或复用 writer**：实现 `Base/ICodeWriter.cs` 的成员（`Initialize` / `CanWrite` / `Write` / `GetFileName`），或继承 `Writers/WriterBase.cs` 只实现它的抽象成员。
3. **一个生成器类**：`[Generator(LanguageNames.CSharp)]` + `IIncrementalGenerator`，`Initialize` 写 `context.RegisterSourceOutput(Analizer.Filters.Targets(context).Combine(context.CompilationProvider), GenerateSource)`，`GenerateSource` 走 `Filters.Resolve` → `new writer` → `CanWrite()` → `AddSource(writer.GetFileName(), writer.Write())`。照 `MVVM.cs` 的 `Initialize`/`GenerateSource` 抄最短。

**候选闸门也是硬性的**：`Base/Analizer.cs` 的 `IsCandidateClass` 要求类是 **`partial`**。不 `partial` ⇒ 该类型不进入流程，**没有诊断**。

### B. 给已有生成器加一种产物形状

- **多生成一个成员**：改对应 writer 的 `GenerateBody()`，或改 `Base/Analizer.cs` 里那组 `MVVM*` 类（它是 MVVM 侧绝大多数模板的所在地：`SetterMode` 的 setter 体在 `MVVMPropertyFactory.GetSetterBodyLines()`、集合订阅与 `Enumerate{名}Items` 合成在 `GenerateCollectionMembers()`；setter 的相等判据分支在 `MVVMPropertyFactory.EqualityComparison()`；自举通知的静态 EventArgs 缓存与 `switch` 在 `Writers/MVVMWriter.cs` 的 `BuildNotificationMethodDeclaration` / `BuildNotificationCacheFields`；集合 handler 的精确类型/完整路径依赖 `MVVMWriter.Initialize` 回填给工厂的 `HasBaseCollectionNotificationInfrastructure` / `OwnerIsSealed` / `OwnerTypeDisplay` / `HasUserCollectionHooks` / `UseWorkflowSlotCollectionLifecycle`；是否追踪集合统一由 `MVVMPropertyFactory.IsCollectionTracked` 判定。volatile 支持由 `IsVolatileBackingStorage`（字段路读 `IsVolatile`，属性路在 `ResolveBackingStorage` 复用字段时读 `existing.IsVolatile`）与 `MVVMWriter.ResolveVolatileSyncGateFieldName` 组装的共享锁字段实现。注意槽位生命周期**不在**这里：`GenerateWorkflowSlotMembers()` 只返回 `string.Empty`，三件套由 `Writers/MVVMWriter.cs` 的 `GenerateBody` 落笔）。
- **多写一份文件**：照 `Writers/AopWriter.cs` 的第二产物写法 —— 额外的 `GetExtensionFileName()` / `WriteExtension()` 对**不在 `ICodeWriter` 接口里**，是在生成器类里直接调（`AopProxy.cs` 的 `AddSource`）。**加第二份产物必须自己保证 hint name 不与第一份撞。**（`AopSurface.cs` 更进一步：接口与代理两个产物由同一个生成器各 `AddSource` 一次。）
- **加基础类型/接口**：`GenerateBaseTypes()` 或 `GenerateBaseInterfaces()` 返回数组即可，`Writers/WriterBase.cs` 的 `GetBaseTypes` 把它们并入用户原有基类型后 `.Distinct()`。
- **改修饰符**：只能改 `Writers/WriterBase.cs` 的 `FormatModifiers` —— `partial` 必须排在最后，不排在最后时生成的声明与原声明被视为不同而报重复定义。

### C. 加一个全新生成器

在一个类里做四件事：`[Generator(LanguageNames.CSharp)]` + `IIncrementalGenerator` → `Initialize` 注册 → `GenerateSource` 里循环（或照 `LanguageVersionCheck.cs` / `AIContextTree.cs` 订阅 `CompilationProvider`）。**不要写 `ISourceGenerator`**。

**引用点不用改**：`VeloxDev.Core.Generator.csproj` 把 `bin\$(Configuration)\$(TargetFramework)\$(AssemblyName).dll` 整包进 `analyzers/dotnet/cs` 的那个 `None` 项，新增的生成器类自然进包。

**同一个 `None` 项也决定了打包顺序。** 它指的是 `bin/` 下的成品，干净工作区里直接 `dotnet pack` 会在该 DLL 生成之前解析文件列表，NuGet 报 `NU5019: File not found: '…/bin/Release/netstandard2.0/VeloxDev.Core.Generator.dll'`。出包必须先 `dotnet build -p:GeneratePackageOnBuild=false`，再 `dotnet pack --no-build`；`Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` 同样带 `GeneratePackageOnBuild=true`，有同样顺序问题，发布脚本按这个顺序走（`.github/workflows/publish.yml` 的 `Build and pack the generator` 与 `Pack Core against the published generator` 两步）。

### D. 加一个特性元数（以 Theme 为例）

`Theme.cs` 里是**多条并列的 `ForAttributeWithMetadataName`**（`ThemeConfigAttribute\`3` … `` `7 ``），`.Collect()` 后逐级 `.Combine(...)`。再加一个元数要改**两处**：新增一条流 + 把新流 `.Combine` 进 `allClasses`。漏掉 Combine 不会报错，只会让该元数的类**永不生成**。

### E. 改「谁算 AOP 类」这类判定

`Base/AnalizeHelper.cs` 里只有 `IsAopClass(INamedTypeSymbol)`（`AopSurface.cs`、`Writers/AopWriter.cs` 都调它），走 `Members(symbol)` 扫**所有 partial 声明**。

判定用的名字是**裸字符串**比较：`HasAspectOriented` 判 `attribute.Name.ToString() == NAME_ASPECTORIENTED`（`NAME_ASPECTORIENTED = "AspectOriented"`）—— **不是全限定名**。任何**恰好叫 `AspectOriented`** 的成员特性（哪怕来自别的命名空间、别的库）都会把类判成 AOP 类。**改用全限定名比较会收紧行为，属于会改变现有输出的改动。**

---

## 三、官方做法 vs 看着能编译、但错的捷径

| 场景 | 官方做法 | 看着能编译、但错的捷径 | 错了会怎样 |
|---|---|---|---|
| 让某个特性触发生成 | 把元数据名加进 `Base/Analizer.cs` 的 `TriggerAttributes` | 只在 writer 里支持该特性 | 类从不进入流程，**不报错、不生成** |
| 让某一家 GUI 生成不同的东西 | **不做** —— 平台差异去改适配器（`Src/Adapters/VeloxDev.<GUI>/`） | 在 writer 里判断平台 / `#if WPF` | 生成器是 `netstandard2.0` 且不引用任何 GUI 程序集，写不出来；就算写出来也违背「契约只写一次」 |
| 把语义信息带进 writer | writer 里用 `Initialize` 收到的**新鲜** `INamedTypeSymbol` 现读 | 给 `Base/Analizer.cs` 的 `GeneratorTarget` 加 symbol 字段 | 增量下 symbol 指向**陈旧 `Compilation`**，偶发生成错码；只改别的文件才复现 |
| 从 writer 里读 `partial` 的其它声明 | `Base/AnalizeHelper.cs` 的 `Declarations`/`Members` | 只看 `Initialize` 拿到的那一份 `ClassDeclarationSyntax` | 拆成多个 partial 文件时**静默少生成**；`Writers/AopWriter.cs` 的注释就是为这条写的 |
| 命名产物 | `GetFileName()` 返回 `{类}_{命名空间}_X.g.cs`，命名空间段走 `WriterBase.NamespaceFileSegment()` | 用 `ToDisplayString().Replace('.','_')` 拼完事 | 全局命名空间会生成出 `{类}_<global namespace>_Aop`；`Writers/WriterBase.cs` 的 `AppendNamespace` 若回退更会写出非法的 `namespace <global namespace>;`。**统一样板是 `Writers/WriterBase.cs` 的 `NamespaceFileSegment()`** |
| 加基础接口 | 返回 `GenerateBaseInterfaces()` 数组 | 在 `GenerateBody()` 或模板串里手写 `: IFoo` | 类型声明由 `Writers/WriterBase.cs` 一处拼出，模板串里写的会出现在类体里 ⇒ 语法错误 |
| 让生成器报错 | 在 `Diagnostics.cs` 加一条 `DiagnosticDescriptor`，照 `CommandWriter.cs` 的 `List<Diagnostic> Diagnostics` + `Command.cs` 那一对（writer 收集，生成器类在 `CanWrite()` **之前**逐条 `ReportDiagnostic`） | 随手 `context.ReportDiagnostic(...)` | 诊断号要按模块+种类命名（`VELOX_MVVM_CMD…` / `VELOX_MVVM_PROP…`；Agent 树 `VELOX_AI_TREE…`；JSON `VELOX_JSON_…`；语言版本 `VELOX_LANGVERSION001`）。`EnforceExtendedAnalyzerRules` 已开；分析器是 `IIncrementalGenerator`，不需要 `SupportedDiagnostics`；RS2008（分析器发布跟踪）要的 `AnalyzerReleases.Shipped.md` / `Unshipped.md` 由 csproj 的 `AdditionalFiles` 纳入 |
| 发版 | 改 `VeloxDev.Core.Generator.csproj` 的 `<Version>` **并且**改 §四那张表的各处引用 | 只改 csproj | Debug 走源码仍是对的，默认 Release **静默**还原旧包（`VeloxDevLocalCore=true` 的本地 Release 除外） |

---

## 四、改这里的代价（版本锁：引用与包版本）

**包版本以 `VeloxDev.Core.Generator.csproj` 的 `Version` 与各处 `PackageReference` / `PackageVersion` 现值为准。** Debug 走 `ProjectReference`，包版本号不参与；默认 Release 才解析 NuGet 上已发布的生成器，即**不含这条线上后续本地改动的那一版**（`VeloxDevLocalCore=true` 时 `Src/Directory.Build.targets` 与 `Examples/Directory.Build.targets` 把 PackageReference 换成工作树的 ProjectReference）。

下面各处引用生成器（`Version=` 以工作区 csproj/props 为准）：

| # | 文件 | 形式 |
|---|---|---|
| 1 | `Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` | Debug ProjectReference / 非 Debug PackageReference |
| 2 | `Src/Extensions/VeloxDev.Extensions.Agent/VeloxDev.Extensions.Agent.csproj` | 同上（条件另含 `VeloxDevLocalCore`） |
| 3 | `Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.Test/VeloxDev.Extensions.Test.csproj` | Debug ProjectReference / 非 Debug PackageReference |
| 4 | `Src/Test/Functional/Unit/Extensions/VeloxDev.Extensions.DependencyInjection.Test/VeloxDev.Extensions.DependencyInjection.Test.csproj` | 同上 |
| 5 | `Src/Test/Functional/Unit/Cli/VeloxDev.Cli.Test.Plugin/VeloxDev.Cli.Test.Plugin.csproj` | 同上 |
| 6 | `Examples/Workflow/Directory.Build.props` | 整棵树一次（含各 demo 与 Lib；Avalonia Trimmed 继承它） |
| 7 | `Examples/Workflow/Avalonia Trimmed/Demo/Directory.Packages.props` | CPM 的 `PackageVersion`；`Avalonia Trimmed/Directory.Build.props` 在非 Debug 去掉带版本号的父级 PackageReference 以交由 CPM 管 |
| 8 | `Examples/Theme/Directory.Build.props` | 整棵树一次 |
| 9 | `Examples/AOP/WPF/Demo/Demo.csproj` | 双轨 |
| 10 | `Examples/AOP/Avalonia/Demo/Demo.csproj` | 双轨 |
| 11 | `Examples/MVVM/WPF/Demo/Demo.csproj` | 双轨 |
| 12 | `Examples/MVVM/Avalonia/Demo/Demo.csproj` | 双轨 |
| 13 | `Examples/MVVM/Common/Lib/Lib.csproj` | 双轨 |
| 14 | `Examples/Tick/WPF/Demo/Demo.csproj` | 双轨 |

`Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/VeloxDev.Core.Test.csproj` 不在这张表里：它**不分 Debug/Release**，无条件走 `ProjectReference`（保留程序集引用，供 `CommandSignatureDiagnosticsTests` 直接驱动 `Command` 生成器），另钉 `Microsoft.CodeAnalysis.CSharp` 与 `Microsoft.CodeAnalysis.CSharp.Workspaces` 4.8.0 —— 见 [architecture.md](architecture.md) §五。

**为什么每处都要重复写**：Debug 走 `ProjectReference`、Release 走包，而**分析器不随 `ProjectReference` 传递**（`Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` 的注释：Debug 用本地生成器源码，Release 用包；analyzer 不随 ProjectReference 传递，用到生成器特性的项目都要各自重复这一对）。

**两条引用必须互斥**：同时生效会让生成器执行两次、报重复成员（`Examples/Workflow/Directory.Build.props` 的注释）。改这一对时不要图省事让它们同时生效。

**升版本的完整动作**：`VeloxDev.Core.Generator.csproj` 的 `<Version>` → 上表各处 `Version=` 全改 → 检查默认 Release 会不会静默还原旧包（Debug 看不出问题；Trimmed 的 CPM 版本也要改）。路径基准注意 `Examples/Workflow/Directory.Build.props` 的说法：基准是导入方项目目录，必须走 `MSBuildThisFileDirectory`。

**要拿本地打出来的 `.nupkg` 当包源做验证时，别让一个与 nuget.org 同号的版本进全局缓存。** 缓存键是「包名+版本」：`~/.nuget/packages/veloxdev.core.generator/<版本>/` 一旦存在，**任何**源都会被跳过 —— 还原时不校验、不重取。三条规避路，按省事程度排：

```sh
# ① 首选：验证全程不碰全局缓存（临时目录放仓库外）
dotnet restore --packages <仓库外的临时目录>

# ③ 已经用了同号，就当场收尾 —— 只删这一个包的这一个版本
rm -rf ~/.nuget/packages/veloxdev.core.generator/<版本>
```

② 本地验证用**另一个版本号**（预发布号）：缓存键天然不与真号相撞，也不必记任何收尾命令。**不要**用 `global-packages --clear` 收 ③ —— 那会连带重下全部包。

**症状辨识**：编译器报错位置指向生成的 `VeloxDev.Core.Generator/**/*.g.cs`（典型 `CS0535`：生成的 `…JsonWriterN` / `…JsonReaderN` 不实现 `IVeloxJsonWriter.WriteAsync` / `IVeloxJsonReader.ReadAsync`；只有显式开了 `EmitCompilerGeneratedFiles` 才会在 `obj/` 找到磁盘文件）—— **看着像生成器的锅，实际是本机装着旧生成器**。判据：`…/<版本>/analyzers/dotnet/cs/VeloxDev.Core.Generator.dll` 的哈希对不上 nuget.org 同版本（`https://api.nuget.org/v3-flatcontainer/veloxdev.core.generator/<版本>/veloxdev.core.generator.<版本>.nupkg` 下下来解压比）；同目录 `.nupkg.metadata` 的 `source` 若写着 `…\bin\Debug` 这类**本地目录**，就是留下错位件的那一次。**与 `NuGet.Config` 无关 —— 别去动它。**

> **复核口径**：全仓 grep `VeloxDev.Core.Generator` 的引用点就是上表的 PackageReference/PackageVersion 加对应 ProjectReference（`Src/Core/VeloxDev.Core/VeloxDev.Core.csproj`、`Src/Extensions/VeloxDev.Extensions.Agent/VeloxDev.Extensions.Agent.csproj`、三个测试 csproj、`Examples/Workflow/Directory.Build.props`、`Examples/Theme/Directory.Build.props`、六个 demo/Lib 的 csproj、`Examples/Workflow/Avalonia Trimmed/Demo/Directory.Packages.props`）。`Src/Adapters/*` 源码与 csproj 一律不引用（见 [architecture.md](architecture.md) §一）。

---

## 五、联动清单：加一个特性 / 生成器时要同步动哪里

| # | 位置 | 加什么 | 漏了会怎样 |
|---|---|---|---|
| 1 | `Base/Analizer.cs` 的 `TriggerAttributes` | 新特性的元数据名 | **该特性完全无感**，不生成、不报错 |
| 2 | 新 `Xxx.cs`（生成器类，照 `MVVM.cs` 的 `Initialize`/`GenerateSource`） | `[Generator]` + `IIncrementalGenerator` + `RegisterSourceOutput` | 没有产物 |
| 3 | 新 writer（或复用） | 实现 `Writers/WriterBase.cs` 的抽象成员 | 同上 |
| 4 | 消费项目的引用对 | 若是**新项目**：`ProjectReference`(Debug) + `PackageReference`(Release) 一对 | 默认 Release 下不生成；Debug 正常 ⇒ 本地测不出来 |
| 5 | `memory/modules/<消费模块>/extension.md` | 该特性属于哪个消费模块、生成形状 | 下一个 agent 找不到生成逻辑在 `Src/Generators/` 而不是模块目录里 |
| 6 | 裁剪验证 | 跑一次裁剪/AOT 验证（§六） | 新生成的成员可能在裁剪后消失，而本地 Debug 跑不出来 |

第 1 条漏了静默失效；第 5 条漏了，下一个 agent 会在模块目录里白找一遍。

---

## 六、改生成器或裁剪相关代码后，必须跑裁剪验证

**探针本体不在本仓库**（`git ls-files` 零命中，`VeloxDev.slnx` 里没有 `TrimProbe`）—— 它在仓库外，这里给不出可复核的探针路径。仓库内可复核的输入侧锚点（`IsAotCompatible`、`TargetFrameworks`、Trimmed demo 注释）见 [architecture.md](architecture.md) §七。

**为什么改生成器必须跑它**：生成器改的是「哪些类型/成员存在」，而裁剪删的是「没人引用的类型/成员」—— 两条轴作用在同一个集合上；生成器不产出任何裁剪提示（architecture §六·7），没有任何自动保护。**本地 Debug 构建看不出任何问题。**

**`IsTrimmable=true` 单独用不够**：SDK 10 上它不引 `Microsoft.NET.ILLink.Tasks`，「0 警告」是假象。必须显式 `-p:EnableTrimAnalyzer=true`，且 Core 要一起多目标到 `net10.0`（Core 不多目标到 `net10.0` 时 Extension 的 `net10.0` 构建引用不到它）。仓库内配了裁剪的只有 `Examples/Workflow/Avalonia Trimmed/Demo` 的 Browser / Android 目标。

---

## 七、容易误判的钩子

| 东西 | 位置 | 现状 |
|---|---|---|
| `GenerateBaseTypes()` | `Writers/AopWriter.cs`、`Writers/CommandWriter.cs`、`Writers/TickWriter.cs`、`Writers/MVVMWriter.cs`、`Writers/WorkflowWriter.cs` 都返回 `[]` | 当前没有任何 writer 添加基类；生成接口走 `GenerateBaseInterfaces()`（`MVVMWriter` / `TickWriter` / `WorkflowWriter` 有非空实现） |
| `VeloxDev.Core.Generator.targets` 的版本门槛 | `VeloxDev.Core.Generator.targets` 的 `VeloxDevCheckRoslynVersion` | **活着，但条件刻意放宽**：`RoslynVersion` 为空时**跳过检查**（现代宿主上的 netframework TFM 拿不到该属性，跳过以免误报）。这条警告（`VELOXCFG0001`）不会在每个项目上都出现 |
| `LanguageVersionCheck.cs` | 独立生成器，订阅 `CompilationProvider` | 不属于任何消费模块；项目 `LangVersion` 低于 C# 12 时发 `VELOX_LANGVERSION001`（Warning），不阻塞生成 |

---

## 八、消费方要满足什么，生成器才用得上

**「能不能用源生成」看的是谁在编译，不是编译给哪个框架。** 生成器跑在编译器进程里，程序集是 netstandard2.0 —— 与消费方 TFM 无关。实测：一个 **net40** 工程照样加载生成器、产出、编译、运行（`Environment.Version` 报 4.x 的 CLR、`mscorlib` 是 4.0.0.0）。

| # | 判据 | 取决于 | 不满足时 |
| --- | --- | --- | --- |
| ① | 生成器 API 的世代 | 消费方编译器的 Roslyn：`IIncrementalGenerator` ≥ **4.0** | 🔇 静默不生成；包 targets 的 `VeloxCheckRoslynVersion` 争取发 `VELOXCFG0001` 警告（`RoslynVersion` 已知时） |
| ② | 分析器程序集版本 ≤ 编译器 | 生成器编译时引用的 `Microsoft.CodeAnalysis.CSharp`（本仓库是 **4.8**；代码修复另引 Workspaces 4.8） | `CS1705`「引用的程序集版本高于…」 |
| ③ | **产物**编不编得过 | 消费方的 `LangVersion` 与 BCL 面 | 报错落在**生成文件**里；另有生成器的 `VELOX_LANGVERSION001` 警告指出 `LangVersion` 过低 |
| ④ | **产物**调不调得到库 | 被生成的那个库有没有该 TFM 的资产 | 类型找不到，且 **NuGet 不报兼容性错误** |
| ⑤ | 该生成器启不启用 | 它的触发条件（特性能否解析、MSBuild 开关） | 🔇 **静默**不生成 |

**目标框架只影响 ③④**，不影响 ①②。

**③ 的账单**：产物用到文件范围内的命名空间（C# **10**）、可空引用类型（8）、`is { }` / `is not null`（8/9）、集合表达式 `[...]`（**12**）⇒ 消费方 `LangVersion` 下限 **12**，而 **.NET Framework 目标默认 7.3**（`CS8370`）；`LanguageVersionGuard` 映射 `latest`/`preview`/`default` 后比较并发 `VELOX_LANGVERSION001`。另外产物用 `[ModuleInitializer]`，**包里不自带那个 polyfill** —— 仓库内看不出来：`Src/Core/VeloxDev.Core/ModuleInitializerAttribute.cs` 自己带着（同理还有 `IsExternalInit.cs`）。

**④ 的账单**：`VeloxDev.Core` 的 NuGet 包只带它自己声明的 TFM 资产；挂到不兼容的 TFM 上时 NuGet **还原成功、不报兼容性错误**，只是不给编译资产 —— `CS0246` 出现在消费方**自己那行 `using`** 上。**序列化生成器的产物直接调用引擎**（`VeloxJsonSerializer` / `VeloxJsonRegistry`），它不可能脱离 Core 单独支持某个 TFM。
