# VeloxDev.Core.Generator — 架构

> 代码：`Src/Generators/VeloxDev.Core.Generator/`，按 `Base/`、`Writers/`、`CodeFixes/` 与生成器类分组。
> 打包成 NuGet 分析器包，不产出运行期程序集；`TargetFramework=netstandard2.0`（`VeloxDev.Core.Generator.csproj`）。

---

## 一、这个模块是什么，不解决什么

一个 Roslyn **增量**源生成器包：把「贴了某几个特性、且声明为 `partial` 的类」补写成能编译的完整实现。产物是**消费者项目里的 C# 源文本**（`AddSource`），不是 Core 的一部分，也不进任何 DLL。

它服务**七个消费模块**，一包一份实现：

| 消费模块 | 贴的特性 | 生成器 |
|---|---|---|
| WorkflowSystem | `WorkflowBuilder+TreeAttribute` / `+NodeAttribute` / `+SlotAttribute` / `+LinkAttribute` / `DefaultAnchorAttribute` / `DefaultSizeAttribute` | `Workflow.cs`（`Writers/WorkflowWriter.cs` + `Writers/SignalHandlerWriter.cs`） |
| MVVM | `VeloxPropertyAttribute` / `VeloxCommandAttribute` | `MVVM.cs` + `Command.cs` |
| TimeLine | `TickableAttribute` | `Tickable.cs` |
| AspectOriented | `AspectOrientedAttribute` | `AopSurface.cs`（接口 + 代理实现）+ `AopProxy.cs`（扩展方法） |
| AI（AIContextTree） | `AgentContextAttribute` 等 Agent 特性 | `AIContextTree.cs` —— **全程序集遍历，一次 `AddSource`**，不被任何特性触发，见 §二「三·四」 |
| DynamicTheme | `ThemeConfigAttribute\`3..\`7` | `Theme.cs` |
| Serialization（VeloxJson） | `ArchivableAttribute` 与成员级 `ArchiveAttribute` | `VeloxJson.cs` —— **全程序集遍历，一次 `AddSource`**，见 §二「三·四」 |

另有两个不属于任何消费模块的生成器/修复器：`LanguageVersionCheck.cs` 在项目 `LangVersion` 低于生成代码所需的 C# 12 时发 `VELOX_LANGVERSION001`（Warning，映射 `latest`/`preview`/`default` 后再比较，逻辑在 `Base/LanguageVersionGuard.cs`）；`CodeFixes/ArchiveConstructorCodeFixProvider.cs` 为 `VELOX_JSON_CTOR001/002/003` 提供 IDE 灯柜。

**七家 GUI 适配器在本模块里是零代码。** 适配器不做特性解析、不写生成逻辑、源码里也不用生成器特性（`Src/Adapters/` 下无 `[Velox*]` 命中），因此都不引用这个分析器包；`[VeloxProperty]` 在七家上生成的东西**逐字相同**：生成器读的是符号语义，从不问平台（`Base/AnalizeHelper.cs` 无平台概念，csproj 无 GUI 引用）。**本模块没有 `adapters/` 子目录。**

**不解决什么：**

| 不在模块内 | 实际归谁 |
|---|---|
| 生成出来的代码**跑起来是什么行为** | 全在 Core。生成器只写声明与转发（例如 `OnSlotComponentAdded` 的**声明**与 `CreateSlotComponent<T>()` 的骨架由 `Writers/MVVMWriter.cs` 写，生命周期归 `WorkflowSystem`） |
| 「哪些类会被处理」 | `Base/Analizer.cs` 的 `TriggerAttributes`（仅 `Filters.Targets` 管线的六个生成器）；`Theme` / `AIContextTree` / `VeloxJson` / `LanguageVersionCheck` 各自订阅 |
| 编译错误 / 诊断 | 生成器自己发一组诊断（`Diagnostics.cs`；MVVM 侧 `VELOX_MVVM_*`，Serialization 侧 `VELOX_JSON_*`，AI 树 `VELOX_AI_TREE*`，语言版本 `VELOX_LANGVERSION001`）；MSBuild 侧另有 `VELOXCFG0001`（`VeloxDev.Core.Generator.targets`） |
| 依赖注入、服务定位、注册表 | 完全不生成 |
| 平台差异 | 零。见上 |
| 版本与发布 | 见 `extension.md` §四 |
| AOT / 裁剪元数据 | 本模块不产出裁剪提示/注解；裁剪是 MSBuild 属性与 TFM 的事，见 §七 |

---

## 二、三个阶段的边界：筛选 → 解析 → 写

除 `Theme.cs`、`AIContextTree.cs`、`VeloxJson.cs`、`LanguageVersionCheck.cs` 外，其余生成器的 `Initialize` 是同一行形状（`MVVM.cs`、`AopProxy.cs`、`AopSurface.cs`、`Command.cs`、`Tickable.cs`、`Workflow.cs`）：

```csharp
context.RegisterSourceOutput(
    Analizer.Filters.Targets(context).Combine(context.CompilationProvider),
    GenerateSource);
```

### 阶段 1：筛选 —— `Base/Analizer.cs` 的 `Targets()`

- 对 `TriggerAttributes` 的每一条逐条 `ForAttributeWithMetadataName`，各 `.Collect()`，再 `.Combine().Select(AddRange)` 折成**一条**流，末尾 `Deduplicate`。
- 候选资格另有一道闸：`IsCandidateClass` **要求类是 `partial`**。非 `partial` 的类即使贴了特性也不会进入流程，且不报错。
- 特性是**按符号**解析而非按名字匹配的（`Targets` 上方的 remarks），全限定写法与 `using` 别名都认。

### 阶段 2：解析 —— `Base/Analizer.cs` 的 `Resolve()`

`GeneratorTarget` 是 `readonly struct`，**刻意不持有 `ISymbol`**，只持三样：`ClassDeclarationSyntax Syntax`、`string TypeKey`、`bool IsClassLevelAttribute`。缓存的 transform 结果里若留着 symbol，输出阶段它指向的是**陈旧的 `Compilation`**；而每个 writer 都要读目标文件之外的语义（基类链、引用程序集）。symbol 一律在 `Resolve` 里对着**当前** `Compilation` 现取，树已经离开编译的目标直接跳过。

**推论：**
- 给某个 writer 加「读更多语义」的逻辑是**安全**的 —— 它拿到的是新鲜 symbol。
- 给 `GeneratorTarget` 加 symbol 字段是**不安全**的，且不会立刻报错，只会在增量场景下偶发错码。要加信息就加 `TypeKey` 这类字符串。

`Deduplicate` **按 `TypeKey` 去重，不按 symbol 去重**：按 symbol 去重会让同一个类型在两条缓存条目持不同 `Compilation` 的 symbol 时进来两次，第二次 `AddSource` 因 hint name 重复被拒。一个类拆成多个 partial、每个 partial 各贴一个触发特性时，只有**一个代表**进入 writer；谁当代表由 `IsClassLevelAttribute` 决定（类级特性优先）。AOP 走符号（`AnalizeHelper.Members` / `IsAopClass`），代表是哪份声明只决定产物文件名；`TickWriter` 也从符号读特性，但只认写在类声明上的那个。

### 阶段 3：写 —— 各生成器的 `GenerateSource`

固定四步：`new XxxWriter()` → `Initialize(syntax, symbol)` → `CanWrite()` 闸门 → 写。闸门是**静默**的：`CanWrite()` 返回 false 就不 `AddSource`，没有诊断、没有空文件。`Writers/MVVMWriter.cs`、`CommandWriter.cs`、`TickWriter.cs`、`AopWriter.cs`、`WorkflowWriter.cs` 的 `CanWrite()` 都是符号判定。

`Theme.cs` **不走 `Targets/Resolve`**（自己按 `ThemeConfigAttribute` 的各元数建流并 `.Combine`），**且只对 `partial` 类发**（`GenerateThemeConfigClass` 里的 `isPartial` 检查），无可用属性注册时返回 `string.Empty` —— 静默无输出。

#### 三·四、`AIContextTree.cs` 与 `VeloxJson.cs`：另两个不走 `Targets` 的生成器

它订阅 `CompilationProvider`，自己走一遍**整个程序集**（`Base/AIContextModel.cs` 的 `EnumerateTypes`），一次 `AddSource` 出全部产物。`Targets` 的 `IsCandidateClass` 只接受 `ClassDeclarationSyntax` 且要求 `partial`，接口与枚举进不来；触发集不含 Agent 特性；而「是不是组件」由实现了哪个接口决定（`I{Node,Tree,Slot,Link}Component`），特性触发表达不了。

两条守卫：`AIContextModelBuilder.Applies` 要求编译引用了 `VeloxDev.AI.AgentContextAttribute`，不满足则不遍历；MSBuild 属性 `VeloxAgentContextTree=false` 可整体关闭。**根由 `VeloxAgentContextTreeRoot` 决定**（Core 设成 `Framework`，其余默认 `Customer`）—— 消费工程要在 `<ItemGroup>` 里用 **`<CompilerVisibleProperty Include="…" />`** 声明它，不声明时分析器读默认值。

它还订阅 `AdditionalTextsProvider`，只收后缀 `.agentcontext.xml`（`Base/AIContextXml.cs` 解析，`Base/AIContextSupplement.cs` 按符号解析），把文字并进目录 —— 资源是**编译期输入**，产物里没有 XML。`.targets` 按 `**/*.agentcontext.xml` 自动收 `AdditionalFiles`；`Src/` 与 `Examples/` 的 `Directory.Build.targets` 为 ProjectReference 构建重复同一条约定。`Base/AIContextPermission.cs` 从编译的 `VeloxDev.AI.Safety.AgentPermissions` 常量解析特性与 XML 的 `permission`；`AIContextModel` 给每个类型/成员计算 `RequiredPermissions`（未标记 `All` 表示不限制，类型默认、成员覆盖，XML 覆盖特性），`None` 的类型/成员在建模阶段剔除，其余写入 `AIContextNode`。资源诊断 `VELOX_AI_TREE002..006` 与其余诊断同一个出口（`Diagnostics.cs` → `AIContextTree.Generate` 的 `notices`）。

产物一份文件里两半：`{程序集名}_AIContextFragment`（只含数据的目录，逐目录一个 `Lazy`）与每组 `{程序集名}_Accessor{i}`（`switch` 加转型，无反射），末尾 `{程序集名}_AIContextRegistration` 的 `[ModuleInitializer]` 自注册（`Writers/AIContextTreeWriter.cs`）。**它复现 `MVVMWriter` 与 `CommandWriter` 的命名规则**（`Base/AIContextNaming.cs`）—— 生成器之间看不见彼此的产物，只能复现规则。

**`VeloxJson.cs` 是第二个全程序集生成器**（归档序列化）。它订阅 `CompilationProvider` 与 `VeloxJsonSerialization` 开关，检查 `VeloxJsonModelBuilder.Applies`（要求编译引用了 `VeloxPropertyAttribute`，不满足则不遍历），受 MSBuild 属性 `VeloxJsonSerialization=false` 关闭。它从**根类型**出发沿成员的声明类型做**传递闭包**（`Base/VeloxJsonModel.cs` 的 `Build`）：根是四个工作流组件接口的实现、贴了 `[Archivable]`、带 `[WorkflowBuilder.*]`、或带 `[VeloxProperty]` 字段的类型；`[Archivable(typeof(A), typeof(B))]` 还能把别的类型点名成额外根（可链式，去重靠 `included`）。闭包比「沿成员声明类型」宽三条：向下展开派生类（`BuildFamilyIndex`）、字典的键类型、根形状开放泛型上的类型参数约束一族。收录的全量清单写在生成文件的文件头注释里。诊断覆盖 `VELOX_JSON_ARCH001`（不可作根的 `[Archivable]`）、`VELOX_JSON_HOOK001/002`（钩子歧义/不可达）、`VELOX_JSON_MEMBER001/002`（成员声明不可用/冲突）、`VELOX_JSON_CTOR001/002/003`（构造器选择，带 `CodeFixes/ArchiveConstructorCodeFixProvider.cs` 灯柜，细节见 `Serialization` 的 pitfalls §四·一）、`VELOX_JSON_GENERIC001`（解析不出的约束）与 `VELOX_JSON_INCLUDE001`（Info，只报没有声明点名过的类型 —— 按 TFM 各跑一次，逐条报就会变成每个 TFM 的每个类型各一条）；全表见 `Diagnostics.cs` 与 `AnalyzerReleases.Unshipped.md`。成员层面由 `[Archive(ArchiveOptions)]` 放行/改名/排除单个成员；生命周期钩子认 BCL 那四个特性（`[OnSerializing]` 等）。

**没有公开无参构造的类型**由 `SelectActivation` 选一个 public 构造器（多个时优先纯赋值）或非 public 无参构造；`VeloxJsonCodeWriter` 的 `Create()` 发 `Activator` + 参数默认值，读侧两段式：成员先进局部变量，`FinishObject` 后先回填构造器初始化过的可写成员。`AnalyzeConstructor` 是语法级纯赋值分类，诊断 `VELOX_JSON_CTOR001/002/003`（Info / Warning / Warning）。

**发工厂调用的生成器都要处理 `required` 成员**：`new T()` 在类型有 required 成员时**编不过**，必须带上对象初始化器。判定与初始化器在 `Base/RequiredMembers.cs`（判据是编译器 API `IsRequired`，**不是** `[RequiredMember]` 特性 —— 后者是 emit 阶段合成的，源码符号上看不到；`Microsoft.CodeAnalysis.CSharp` 因此是 4.8.0）。**诊断由调用方持有而非挂在返回值上** —— `Build` 返回 `null`（这个程序集什么也没产出）常是「被拒的声明」导致的，把 notices 放进返回值会在最需要它的时候丢掉（`VeloxJson.cs` 先报诊断再判空）。产物每个程序集一份 `{程序集名}_VeloxJson.g.cs`，命名空间写死 `VeloxDev.Serialization.Generated`，逐个类型出一个 `{程序集名}_JsonWriter{i}` / `{程序集名}_JsonReader{i}`，末尾 `Register()` 把读写器与容器工厂登记进 `VeloxDev.Serialization.VeloxJsonRegistry`；封闭且外部可见的泛型另发 `[assembly: VeloxJsonGeneratedTypeAttribute]` 标记供消费方去重。

### 产物命名（hint name = 文件名）

| 生成器 | 文件名模板 | 依据 |
|---|---|---|
| AOP 接口 | `{类}_{命名空间下划线}_Aop.g.cs` | `Base/AopNames.cs` 的 `InterfaceFor`；`AopSurface.cs` 的接口 `AddSource` |
| AOP 代理实现（**与接口同一次遍历产出**） | `{同一个接口名}Proxy.g.cs` | `Base/AopNames.cs` 的 `ProxyFor`；`AopSurface.cs` 的代理 `AddSource` |
| AOP 扩展方法 | `{类}_{命名空间下划线}_AopExt.g.cs` | `Writers/AopWriter.cs` 的 `GetExtensionFileName`；`AopProxy.cs` 的 `AddSource` |
| AI 上下文树（**每个程序集一份**） | `{程序集名}_AIContextTree.g.cs` | `AIContextTree.cs` 的 `AddSource` |
| VeloxJson 归档序列化（**每个程序集一份**） | `{程序集名}_VeloxJson.g.cs` | `VeloxJson.cs` 的 `AddSource` |
| Command | `{类}_{命名空间下划线}_Commands.g.cs` | `Writers/CommandWriter.cs` 的 `GetFileName` |
| MVVM | `{类}_{命名空间下划线\|Global}_MVVM.g.cs` | `Writers/MVVMWriter.cs` 的 `GetFileName` |
| Mono | `{类}_{命名空间下划线}_Tick.g.cs` | `Writers/TickWriter.cs` 的 `GetFileName` |
| Theme | `{类}_{命名空间下划线}_ThemeConfig.g.cs` | `Theme.cs` 的 `AddSource` |
| Workflow | `{类}.g.cs`（不带命名空间段） | `Writers/WorkflowWriter.cs` 的 `GetFileName` |

**全局命名空间的兜底在 `Writers/WriterBase.cs` 的 `NamespaceFileSegment()` 一处**：全局命名空间返回字面量 `"Global"`，真实命名空间返回 `Symbol.ContainingNamespace.ToDisplayString().Replace('.', '_')`。`MVVMWriter`/`CommandWriter`/`TickWriter`/`AopWriter` 都调它，`WorkflowWriter` 只用符号名（`Symbol?.Name + ".g.cs"`）。AOP 的接口名/代理名另走 `Base/AopNames.cs` 的同一算法（代理必须与接口同名同命名空间）。见 §六·1。

---

## 三、`Writers/WriterBase.cs`：所有 writer 的公共骨架

`Write()` 的固定次序：`// <auto-generated>` → `#pragma warning disable` → `#nullable enable` → namespace（`AppendNamespace()`）→ 外层 partial 类（嵌套类才走）→ 当前类声明（修饰符 + 名字 + 类型参数 + 基类型 + 约束）→ `GenerateBody()` → 补外层大括号。

**子类只有这几个扩展点**（`Base/ICodeWriter.cs` 定接口，`Writers/WriterBase.cs` 的抽象成员定实现）：`CanWrite` / `GetFileName` / `GenerateBaseTypes` / `GenerateBaseInterfaces` / `GenerateBody`。

两个不显眼但关键的机制：

1. **基础类型列表是「用户原有 + 生成器要加」去重后的并集**。`GetBaseTypes()` 先放用户原本的接口和基类（基类插在列表头，排在接口前），再 `AddRange(GenerateBaseTypes())` 与 `AddRange(GenerateBaseInterfaces())`，最后 `.Distinct()`。**「生成的类继承了谁」有两处来源。**
2. **`FormatModifiers` 把 `partial` 永远排到修饰符最后**（并对访问修饰符排序）。生成的声明必须与原声明修饰符集合一致，不一致会重复定义。要加新修饰符就改这里，别在模板字符串里手写。

**AOP 的产物由两个生成器分工。** `Writers/AopWriter.cs` 只写**扩展方法**一份：`GetExtensionFileName()` → `WriteExtension()`，出 `namespace VeloxDev.AspectOriented;` 下的 `Aop()` 扩展方法；`GenerateBody()` 返回空串，`CanWrite()` 仅作闸门。**接口与代理实现**由 `AopSurface.cs` 在**同一次遍历**里各 `AddSource` 一次（接口一次、代理一次）—— 两个产物同源，签名天生一致。扩展方法文件名**不在** `ICodeWriter` 接口里，由 `AopProxy.cs` 直接调；给别的生成器加第二份产物时要照这里的写法加自己的方法。

---

## 四、writer 的分工与它们之间的耦合

| writer | 职责 | 它读的配置 | 需要注意 |
|---|---|---|---|
| `Writers/WorkflowWriter.cs` | `TreeAttribute/NodeAttribute/SlotAttribute/LinkAttribute` 四种模型；`WorkflowType` 1..4 分派；另支持**没贴特性、只重声明节点默认值**与**只实现 `ICompileEntryPoint`** 两条子类路径（都要求基链上有生成的 workflow 基类） | 四个特性（均无构造参数）；`[DefaultAnchor]`/`[DefaultSize]` | 节点布局/尺寸/`RuntimeId` 初始化代码都在这里；`ICompileEntryPoint` 在 `InitializeWorkflowCore` 发 `CompileEntryPointRegistry.Register(this)`；节点（含派生）的 `IEngineSignalHandler` 实现由 `Writers/SignalHandlerWriter.cs` 发射（根写 `virtual`、派生写 `override`，partial 钩子为私有可选实现） |
| `Writers/MVVMWriter.cs` | 属性的 setter 体、通知事件、集合订阅、Workflow 槽位生命周期 | `VeloxPropertyAttribute` + `DetectSetterMode()` 探测基类 | 见下 |
| `Writers/CommandWriter.cs` | 懒建 `IVeloxCommand` 属性/访问器 + 可选 `CanExecute{名}Command` partial 钩子 | `VeloxCommandAttribute`，**位置参数先读、具名参数覆盖**；名字为 `"Auto"` 时取方法名去掉 `Async` | 构造选择 `BuildSpec` + `CommandConstruction` 枚举，结果通道与无 token 入口都并入其中 |
| `Writers/TickWriter.cs` | `InitializeTickable` / `CloseTickable`、显式 `ITickable`/`ITickableOrder`/`ITickableLifecycle` 成员、多个 `partial void` 钩子（`Awake`/`Start`/`Update`/`LateUpdate`/`FixedUpdate`/`FixedBatch`/`Exit`） | `TickableAttribute` 的 `(channel, fps, weak, order, threadMode, fixedMode)` | `InitializeTickable` 总是先发 `TickManager.SetFixedUpdateMode(TickFixedMode.<Step\|Batch>, "{Channel}")`（`ParseFixedMode` 读命名参数 `FixedMode`，未知值回落 `Step`），再发可选的 `SetTargetFPS`，最后调 `RegisterGeneratedBehaviour[Weak]`；`CloseTickable` 调 `UnregisterGeneratedBehaviour`（`[Experimental("VELOXTICK001")]`，生成文件用 `#pragma warning disable VELOXTICK001` 包裹）。`InvokeFixedUpdate` 与 `InvokeFixedBatch` 都经 `ITickable` 显式实现并各自转发到同名 `partial void`，生成类同时声明两者；**只实现、不调用** —— 只贴特性而不调 `InitializeTickable()` 等于什么都没发生 |
| `Writers/AopWriter.cs` | 只出 `Aop()` 扩展方法（接口与代理在 `AopSurface.cs`） | — | 见 §三 |
| `AopSurface.cs` | AOP 接口**与代理实现**（`VeloxDev.AopInterfaces` 命名空间） | — | 不在 `Writers/` 下（`Theme.cs`、`AIContextTree.cs`、`VeloxJson.cs` 也把生成逻辑写在生成器类里）；两个产物从同一次遍历渲染 |
| `Theme.cs` | `IThemeObject` 实现、主题缓存、`SetThemeValue<T>` 一族 | 各个 `ThemeConfigAttribute` 元数 | 只对 `partial` 类发 |

**两处会咬人的耦合：**

1. **`TriggerAttributes` 是多个消费模块共用的同一张表。** 加一条会影响**所有**走 `Filters.Targets` 的生成器对「哪些类进入流程」的判断；`MVVM.cs` 与 `Command.cs` 对同一个类**都**会产出（各自再靠 `CanWrite()` 过滤），给 MVVM 加特性时两个生成器都会被喂到。见 `extension.md` §四。
2. **`Writers/MVVMWriter.cs` 的 `IsWorkflowComponent` 让 MVVM 生成器为 Workflow 类补 `CreateSlotComponent<T>()` / `OnSlotComponentAdded` / `OnSlotComponentRemoved` 三件套** —— 生成侧在 MVVM writer 里，语义侧在 WorkflowSystem；找「工作流槽位生命周期为什么长这样」不能只看 `Writers/WorkflowWriter.cs`。

**返回类型决定「值怎么变成 `Task`」，形参决定「走哪个构造入口」，两件事分开判**：

| 返回类型 | 生成物 | 说明 |
|---|---|---|
| `Task` / `Task<T>` | 方法组或结果 lambda | `Task<T>` 现在走 `*Result*` 构造入口把值接进结果通道；`Task` 靠方法组/协变绑定委托 |
| `void` | 方法组/lambda | 绑定 `Action` / `Action<object?>` / `Func<Task>` 等主构造 |
| `ValueTask` / `ValueTask<T>` | **`.AsTask()` 转换 thunk** | 既不能隐式转 `Task`，也不像 `Task<T>` 那样能靠协变（结构体），必须显式 thunk |

### 不支持的形态发 `VELOX_MVVM_CMD001`

判定失败时**报诊断并跳过该方法**，不落进产物：

- 报的是 `VELOX_MVVM_CMD001`（Error），位置是**用户那一行**，消息里点名方法并说明改法。
- 跳过：产物**注定编不过**。全部方法都被拒时 `CanWrite()` 为假，**整个文件都不生成**。

被拒的：**类型参数不出现在参数类型里的**泛型方法、返回类型不认识、前导形参多于 **15 个**、`void` 带 `CancellationToken`；情形 2 的泛型方法撞上「接口已声明非强类型命令属性」；`{名}Command` 已被同名成员占用；以及强类型属性命中声明类型的接口/基类命令属性但无法上转（`CommandWriter.CanUpcastTo`）。`DiagnosticDescriptor` 在 `Diagnostics.cs`；`CommandWriter.Diagnostics` 收集，`Command.cs` 用 `context.ReportDiagnostic` 报出去。

**形参这一维**：前导形参支持 **0..15 个**（`Writers/CommandWriter.cs` 的 `MaxLeadingParameters = 15`），末尾可再跟一个 `CancellationToken`。生成物按 `isTyped` 分两路：

| 前导形参 | 生成物 |
|---|---|
| 0 个 | 方法组/lambda 原样绑定（`Func<Task>` / `Action`），或 `() => Foo().AsTask()` thunk |
| 1 个 `object?` | 方法组/lambda 绑定（非强类型），或 `parameter => Foo(parameter).AsTask()` thunk |
| 1 个其它类型 `T` | 强类型属性 `IVeloxCommand<P>`；lambda 形参直接用 `value` |
| ≥2 个（全强类型） | arity 族 `VeloxCommand<...>` 属性（facade 与管线之间按 `ValueTuple` 打包），产物走结果通道 |

**多形参走 arity 族**（`Src/Core/VeloxDev.Core/MVVM/CommandArities.cs`）：调用方传实参，打包成元组藏在 facade 之后，公开面保持无元组。多形参、无返回值时只能包一层 `async` lambda 从结果入口走（arity 族没有无返回体的公开入口）。

**强转是运行期的**：传错类型变成一次 `Failed` 执行，`Exception` 是 `InvalidCastException`。强类型属性派生自非强类型 `IVeloxCommand`，基接口的 `object?` 重载始终可达。`ATypedParameterOfTheWrongType_FailsTheExecutionInsteadOfSilentlyDoingNothing`（`Src/Test/Unit/Core/VeloxDev.Core.Test/MVVM/CommandSignatureTests.cs`）钉住这个代价。

**thunk 的形参个数同时决定绑到哪个构造入口**（下表是非强类型那一路的 ValueTask thunk；强类型那一路走 `Typed*` / `TypedResult*` 构造）：

| 形参 | thunk | 构造入口 | `_isCtsNeeded` |
|---|---|---|---|
| `()` | `() => Foo().AsTask()` | `UntypedMainCtor`（绑 `Func<Task>` 主构造） | false |
| `(object?)` | `parameter => Foo(parameter).AsTask()` | `UntypedParameterOnlyFactory` | false |
| `(CancellationToken)` | `ct => Foo(ct).AsTask()` | `UntypedTokenOnlyFactory` | **true** |
| `(object?, CancellationToken)` | `(parameter, ct) => Foo(parameter, ct).AsTask()` | `UntypedMainCtor` | **true** |

`(object?)` 走单参 lambda 才能绑 `UntypedParameterOnlyFactory`；若发双参 lambda 就只能绑主构造，`ValueTask (object?)` 每次执行会白建一个命令体看不到的 `CancellationTokenSource`（72 B），与 `Task (object?)` 不一致。`AParameterOnlyBody_GetsNoCancellationTokenSource_ForEitherReturnType`（`CommandSignatureTests.cs`）钉住这个对称性。

- thunk 产出 `Func<object?, CancellationToken, Task>` —— **这个签名在四个 TFM 上都存在**，生成代码不依赖运行时的 ValueTask 入口，`netstandard2.0` / `net461` 的生成目标照样编得过；生成器不需要 TFM 感知或 MSBuild 属性管线。
- **不要**把 `Foo(...)` 提到 lambda 外面再 `AsTask()`：`IValueTaskSource` 只能消费一次，第二次执行会抛 `InvalidOperationException`。
- 零参形态 `() => Foo().AsTask()` 无二义性：绑 `Func<Task>`，命令体被 await，`_isCtsNeeded = false`。

### 全局命名空间：`ContainingNamespace` 有两个陷阱

`Symbol.ContainingNamespace.ToDisplayString()` 在全局命名空间下返回字面量 `"<global namespace>"` —— 尖括号与空格既是非法文件名字符也是非法标识符字符。两处会因此炸，报错都指向别处：

1. **文件名**（`GetFileName`）—— 拼进 hintName 会让生成器整个抛 `ArgumentException`，宿主只报 `CS8785 生成器"Command"未能生成源`。`WriterBase.NamespaceFileSegment()` 统一兜底成 `"Global"`；各调用点（`CommandWriter`/`MVVMWriter`/`AopWriter`/`TickWriter`）都用它。
2. **生成文件内容**（`WriterBase.Write`）—— 无条件写 `namespace {ContainingNamespace};` 会产出 `namespace <global namespace>;`，非法语法。`WriterBase.AppendNamespace()` 在全局命名空间时什么都不写。

AOP 还有第三处：接口与代理实现的**类型名**里也拼命名空间片段 —— 走 `Base/AopNames.cs` 的 `Segment()`（算法等价，同样把全局命名空间写成 `"Global"`）。代理类必须与接口**同名同命名空间**，AOP 这套名字只能有一个算法。

回归守卫：`Src/Test/Unit/Core/VeloxDev.Core.Test/MVVM/GlobalNamespaceCommandViewModel.cs` 故意不写命名空间，它一存在，上面两处任何一处回退都会让构建失败。

### 外层类必须原样带上类型形参

`WriterBase.Write()` 生成嵌套类时会重写外层类声明，由 `OuterClassHeader()` 带上 `TypeParameterList` 与 `ConstraintClauses`。漏掉类型形参会把 `partial class Outer<T>` 写成 `partial class Outer` —— 两者 arity 不同，不会合并；编译器另造一个空的 `Outer`，内层类的方法全成了「当前上下文中不存在该名称」（CS0103），报错指向生成文件，极难反推。泛型类本身与普通嵌套类都没问题，只有「泛型外类 + 嵌套类」组合会坏。

**泛型方法只在「类型参数不出现在参数类型里」时才拒绝**：那种情况下生成的方法组 `Foo` 无法从 `(object?, CancellationToken)` 推断出 `T`（CS0411 + CS0029）。`M<T>(T value)` 支持 —— 生成访问器 `Get{名}Command<T>()`，见 [MVVM 架构](../MVVM/architecture.md) §六。

---

## 五、引用这个包：Debug/Release 双轨

`Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` 把规则写成了注释：

> `Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` 的注释：Debug 用本地生成器源码，Release 用包；analyzer 不随 ProjectReference 传递，用到生成器特性的项目都要各自重复这一对。

配对形状（`Debug` 走 `ProjectReference` + `OutputItemType="Analyzer" ReferenceOutputAssembly="false"`，非 Debug 走 `PackageReference`）。`Src/Directory.Build.targets` 与 `Examples/Directory.Build.targets` 在 `VeloxDevLocalCore=true` 时把 Release 的 `PackageReference` 换回 `ProjectReference`（发布前本地验证用）；`VeloxDev.Extensions.Agent.csproj` 在自己的条件里也直接认 `VeloxDevLocalCore`。**哪些项目要维护这对引用见 `extension.md` §四。**

`Src/Test/Unit/Core/VeloxDev.Core.Test/VeloxDev.Core.Test.csproj` 不分 Debug/Release：它测的是生成器源码本身，无条件走 `ProjectReference`；它要直接驱动 `Command` 生成器断言诊断（`CommandSignatureDiagnosticsTests`），**保留程序集引用**（`OutputItemType="Analyzer"`，`ReferenceOutputAssembly` 默认 true）；它另钉 `Microsoft.CodeAnalysis.CSharp` 与 `Microsoft.CodeAnalysis.CSharp.Workspaces` 4.8.0。

**「两者必须互斥」是注释写下的硬约束**（`Examples/Workflow/Directory.Build.props`）：同时生效会**生成器执行两次、报重复成员**。路径基准是导入方项目目录，必须走 `MSBuildThisFileDirectory`。

NuGet 消费侧与 ProjectReference 相反：发布包把生成器列为 `VeloxDev.Core` 的依赖，`ResolvePackageAssets` 会把它解析进 `ResolvedAnalyzers`，只引用 Core 或某个适配器包的项目也会运行生成器；nuspec 依赖上的 `exclude="Build,Analyzers"` 没有阻止这条路径（实测 Core 包 + SDK 10.0.401）。显式引用生成器包只在 checkout 的 `ProjectReference`、或生成器确实没被解析时必要。

---

## 六、陷阱（带依据）

1. **全局命名空间有三条守卫，走错一条等于没有。**
   - **文件名段**：继承 `WriterBase` 的 writer 都走 `Writers/WriterBase.cs` 的 `NamespaceFileSegment()`（全局命名空间返回 `Global`）。
   - **`namespace` 声明那一句**另有守卫（`Writers/WriterBase.cs` 的 `AppendNamespace()`）：全局命名空间时整个 namespace 块不写。
   - **AOP 不走上面两条**，走 `Base/AopNames.cs` 的 `Segment`（同样返回 `Global`）—— 代理实现类必须与接口同名同命名空间。
   `INamespaceSymbol.ToDisplayString()` 对全局命名空间返回 `"<global namespace>"`，尖括号与空格都是非法字符，新产物名只能走上面三种之一。
2. **特性名拼错、类忘了写 `partial`（`Base/Analizer.cs` 的 `IsCandidateClass`）、`CanWrite()` 为 false、`Theme.cs` 没注册属性 —— 这四种情况仍是「编译通过、什么都没生成」，不报错。** 生成器只对「已进入流程却被拒的声明」发诊断（不支持的 `[VeloxCommand]` 签名、冲突的 `[VeloxProperty]`、Agent 树歧义重载、JSON 声明/构造器问题）；`TriggerAttributes` 之外的东西、没写 `partial` 的类根本进不了流程。生成物默认只在编译器内存中，**不在 `obj/` 下**；要落盘需显式 `-p:EmitCompilerGeneratedFiles=true`（见 `Serialization` 的 architecture §六），别用文件时间戳判断生成器跑没跑。
3. **`TriggerAttributes` 硬编码且条目固定**（`Base/Analizer.cs` 的 `TriggerAttributes`）。新特性不进去，`Filters.Targets` 对该类型**完全无感且不报错**。
4. **`AopSurface.cs` 一个生成器连着两次 `AddSource`**（接口一次、代理一次）；`AopProxy.cs` 只一次。加第三份产物必须自己保证 hint name 不撞。
5. **`Theme.cs` 只对 `partial` 类发**（`GenerateThemeConfigClass` 里的 `isPartial` 检查），且无属性注册时返回空串（`configRegistrations.Count == 0` 分支）。
6. **`Writers/WriterBase.cs` 的 `FormatModifiers` 修饰符重排是「不报重复定义」的依赖**，不是格式化洁癖。
7. **裁剪/AOT 元数据与本模块无关。** 全部 writer 都不产出 `IsTrimmable` / `IsAotCompatible` / trim 注解；引擎侧也没有生成任何 `DynamicDependency` 之类的裁剪提示。裁剪开关在 csproj 与 MSBuild 属性上，见 §七。
8. **「另一个生成器加上的接口」要在每个地方各自兜底，漏一处就是一整条功能坏掉，而且不报错。** `[WorkflowBuilder.Slot<T>]` / `Node<T>` / `Link<T>` 类型的 `I*Component` 是 Workflow 生成器在**同一编译趟**注入的，另一个生成器扫 `AllInterfaces` 时看不见它 —— 生成器之间看不见彼此的产物。凡是「这个类型算不算组件/槽」的判断，都不能只查接口，要**同时认作者写下的那个特性**。已有的三处：

   | 判据 | 在哪 | 认什么 |
   |---|---|---|
   | `RootReason` | `Base/VeloxJsonModel.cs` 的 `RootReason` | `[WorkflowBuilder.*]`（任一）—— 决定闭世界的根 |
   | 槽类型兜底 | `Writers/WorkflowWriter.cs` 的 `CreateSlotComponent` 生成段 | 沿基类链找 `[WorkflowBuilder.SlotAttribute]` |
   | `ComponentKindOf` / `IsSingleSlotType` | `Base/AIContextModel.cs`，共用 `AIContextModelBuilder.WorkflowBuilderComponentKind` | 四个特性 → 四个目录段 / `"Slots"` |

   漏了的代价：`IsSingleSlotType` 漏了，消费方声明的槽属性拿不到 `AIContextFlags.IsSingleSlot`，`ListSlotProperties` 不列它、`BuildSlotPropertyMap` 不认它、`AgentPropertyPatcher`（经 `WorkflowPropertyPatchPolicy`）也不拒绝对它直接赋值。`ComponentKindOf` 漏的是**整类组件**：只写了 `[WorkflowBuilder.Node<T>]` 的节点类型不进目录，`CreateNode` / `GetTypeSchema` 对它一律答「不在目录里」。详见 [`AI/architecture.md`](../AI/architecture.md) §七·五、§七·六 与 [`WorkflowSystem/architecture.md`](../WorkflowSystem/architecture.md)。

   写这条判据时**按包含类型判、不按名字前缀**：`WorkflowBuilder.Slot<T>` 是泛型嵌套特性，`ToDisplayString` 把嵌套类型渲染成 `.` 而不是元数据里的 `+`，前缀匹配永远匹配不上。新增这类判据时先 grep 上面这张表，照着已有那处的写法写。

---

## 七、验证线在哪（以及它不在哪）

**裁剪/AOT 的验证探针不在本仓库**：`git ls-files` 对 `TrimProbe` 零命中，`VeloxDev.slnx` 里也没有它 —— 它在仓库外，本记忆给不出可复核的路径。

仓库内能锚住的只有这条轴的**输入侧**：

| 事实 | 依据 |
|---|---|
| `VeloxDev.Core` 把 `net10.0` / `net11.0` 两档声明为 AOT 兼容 | `Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` 的 `<IsAotCompatible Condition="'$(TargetFramework)' == 'net10.0' Or '$(TargetFramework)' == 'net11.0'">true</IsAotCompatible>` |
| `VeloxDev.Extensions.Agent` 同样只在 `net10.0` / `net11.0` 上声明 AOT 兼容 | `Src/Extensions/VeloxDev.Extensions.Agent/VeloxDev.Extensions.Agent.csproj` 的 `TargetFrameworks`（`netstandard2.0;net10.0;net11.0`）与 `IsAotCompatible` |
| `VeloxDev.Core` 声明**这组** TFM | `Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` 的 `TargetFrameworks`（`netstandard2.0;netframework4.6.1;netcoreapp3.0;net5.0;net10.0;net11.0`） |
| 裁剪 demo 不显式 root `VeloxDev.Extensions.Agent` | `Examples/Workflow/Avalonia Trimmed/Directory.Build.props` 的注释：反射面已改走编译期的 Agent 上下文树与归档序列化器，没有 trim 警告，再 root 只会保留没人读的元数据 |

`IsAotCompatible` 使 Core 的 `net10.0` / `net11.0` 编译产物带 `[assembly: AssemblyMetadata("IsTrimmable", "True")]`。如何跑裁剪验证（探针、`EnableTrimAnalyzer`、SDK 10 的 `Microsoft.NET.ILLink.Tasks` 缺口）见 [`extension.md`](extension.md) §六。
