# AI — 架构

> 代码：`Src/Core/VeloxDev.Core/AI/`。**目录名 `AI`，命名空间是 `VeloxDev.AI`** —— 两者不同名，`grep VeloxDev.AI` 会连带命中消费方。
> **零元数据反射**：助手读编译期目录 `AIContextTree`（§七），动作经每类型生成的 `IAIContextAccessor` 落地（`AgentContextReader` / `AgentTypeResolver` / `AgentCommandDiscoverer` / `AgentMethodInvoker` / `AgentPropertyAccessor`）。标注特性只在生成器里有读取点。
> **依赖**：Core 同程序集内引用 `VeloxDev.MVVM`（`IVeloxCommandCompletion`）、`VeloxDev.Serialization`（`VeloxJsonValue` / `VeloxJsonSerializer`）与 `System.Windows.Input.ICommand`；不引用 Extension，也不引用 `VeloxDev.WorkflowSystem` 类型 —— 仅一处提及是 `SlotSelectorsAttribute.cs` 的 XML 注释 `cref`。无 GUI 依赖，没有 `adapters/`。
> 消费方：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/` 与根目录 `AgentEx.cs`（命名空间同为 `VeloxDev.AI.*`）；`Compat/` 是两个 polyfill，`VeloxDev.Extensions.Execution` 的 `CheckpointEx.cs` / `CompiledGraphEx.cs` 不属本模块。**依赖方向单向：Extension → Core**。

---

## 一、这个模块是什么，不解决什么

一组**无状态静态助手 + 标注特性 + 一组事件 DTO/接口**，把任意 .NET 对象上「Agent 能调的东西」（`ICommand` 属性、公开方法、公开属性、类型/成员上的自然语言说明）**枚举出来、读出来、写进去、调起来**。一句话：**`object` → 描述符列表；描述符 + 字符串 → 调用**。

**不解决什么**：

| 你以为在这里 | 实际在哪 |
|---|---|
| 工具怎么变成 `AITool`、工具名/描述/JSON 参数长什么样 | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/AgentObjectToolkit.cs`（`CreateTools`）、`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs`（`BuildToolRegistrations`） |
| 调用上限、拒绝、埋点、事件流水线 | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/Pipelines/`（`AgentPipeline`/`ToolPipeline`）。Core 的 `AgentToolCallEventArgs` 是**事后**通知，带 `AgentToolOutcome`（`Succeeded`/`Refused`/`Failed`/`Cancelled`）；`Refused` 不触发 `IAgentToolCallNotifier` |
| 弹窗、用户点「同意/拒绝」的 UI | 各 demo，例如 `Examples/Workflow/WPF/Demo/Views/Workflow/WorkflowView.xaml.cs`（`ShowConfirmationDialogAsync`）。Core 只给 `AgentConfirmationEventArgs`/`AgentSelectionEventArgs` 两个 DTO |
| 「等用户点完」的异步握手 | **不在 Core**。`EventHandler` 是同步的；`IAgentConfirmationNotifier` / `IAgentSelectionNotifier` 未实现，并已标 `[Obsolete]`；实际做这件事的是消费方的 `Func<..., Task>` / `IAgent*Handler` 形状（`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/Scope/WorkflowAgentScope.InteractionAndPermissions.cs` 的 `SetSelectionHandler` / `SetConfirmationHandler`） |
| 线程编组 | **不在 Core**。目录读写与访问器调用都在**调用方线程**上跑；`AgentObjectToolkit` 明说它刻意不注册编组（`Src/Extensions/VeloxDev.Extensions.Agent/Agent/AgentObjectToolkit.cs` 的 `Tools` 注释「It registers no thread marshalling on purpose」） |
| 语言包 / 翻译 | 只有 `AgentLanguages` 枚举与码表，**没有一条文案**。文案由作者写在 `[AgentContext]` 或 `*.agentcontext.xml` 上（§七·十四） |
| 类型 schema（属性列表、枚举值、默认实例） | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/Functions/TypeIntrospector.cs`（`GetTypeSchema`）；Core 的 `AgentTypeResolver` 只做「字符串 → `Type`」 |

### 命令与属性写入只有一条引擎

消费方复用本模块的特性类型、纯读助手、事件 DTO 与 §七 的目录面（`AIContextDirectory`/`AIContextTreeRegistry`/`IAIContextAccessor`）。**命令发现/执行与属性补丁只有 Core 的一条引擎**：

| 问题 | 实现 | 调用者 |
|---|---|---|
| 命令怎么被列出/执行 | `Src/Core/VeloxDev.Core/AI/Commands/AgentCommandExecutor.cs` 的 `ExecuteAsync` / `ExecutePreparedAsync`，目录由 `AgentCommandDiscoverer.DiscoverCommands` 提供 | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/AgentObjectToolkit.cs` 的 `ListCommands` / `ExecuteCommand`；`.../Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Introspection.cs` 的 `ListComponentCommands`、`.../Toolkit/WorkflowAgentToolkit.StateAndCommands.cs` 的 `ExecuteCommandOnNode` / `ExecuteCommandById` |
| 属性怎么被批量写 | `Src/Core/VeloxDev.Core/AI/Patching/AgentPropertyPatcher.cs` 的 `Apply` | `AgentObjectToolkit` 的 patch 路径；`WorkflowAgentToolkit` 的 `PatchNodeProperties` / `PatchComponentById` 传 `WorkflowPropertyPatchPolicy.Instance` |
| JSON → CLR | `Src/Core/VeloxDev.Core/AI/Commands/AgentJsonConverter.cs` 的 `Convert` | 两个引擎共用 |
| 错误契约 | `Src/Core/VeloxDev.Core/AI/Errors/`（`AgentToolError` / `AgentToolException` / `AgentToolErrorCodes`）、`Src/Core/VeloxDev.Core/AI/AgentToolOutcome.cs` | 工具体抛 `AgentToolException`，包装器输出标准错误信封 |

`AgentCommandDiscoverer` 的同步 `Execute` 只是 `AgentCommandExecutor.ExecutePreparedAsync` 的兼容包装；`AgentCommandDescriptor` 是顶层的命令描述符。**枚举参数**经 `AgentJsonConverter` 统一认名字或底层整数（见 §五·2）。

---

## 二、标注特性 vs 读它们的代码（本模块的主轴）

| 特性 | 声明位置 | Core 里谁读它 | 消费方谁读它 |
|---|---|---|---|
| `AgentContextAttribute` | `AgentContextAttribute.cs` 的 `AgentContextAttribute` | **只有生成器**（`Src/Generators/VeloxDev.Core.Generator/Base/AIContextModel.cs` 的 `ReadTexts`）。运行期没有读取点：说明在编译期渲染成 `AgentText` 存进目录，`AgentTextSelection.Select`（`AgentText.cs`）承载语言与回退规则，`AgentContextReader` 按 `DeclaringType` + `Name` 查节点后转调它 | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/AgentContextCollector.cs` 的 `GetAgentContext`（转调 Core）、`.../Workflow/Functions/TypeIntrospector.cs` 的 `GetTypeSchema` |
| `AgentCommandParameterAttribute` | `AgentCommandParameterAttribute.cs` 的 `AgentCommandParameterAttribute` | **只有生成器**（`AIContextModelBuilder.ReadCommandParameterType`），存成节点上一条 `AIContextRefKind.CommandParameterType` 引用 | 运行期由 `AgentCommandDiscoverer.DiscoverCommands` / `AgentCommandExecutor` 经访问器的 `ParameterType(commandName)` 取 `typeof` 字面量，用于反序列化参数 |
| `SlotSelectorsAttribute` | `SlotSelectorsAttribute.cs` 的 `SlotSelectorsAttribute` | **没有。Core 一处都不读它**（生成器读，存成 `SlotSelectorType` 引用 + `HasSlotSelectors` 标志） | `.../Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Slots.cs` 的 `ListSlotProperties`（展示白名单）、`SetEnumSlotCollection` 的校验（`.../WorkflowAgentToolkit.Helpers.cs` 的 `IsEnumTypeAllowed`）；`.../Agent/Workflow/Functions/Patching/WorkflowPropertyPatchPolicy.cs` 的 `RejectProperty`（拒绝直接 patch） |

**结论**：`SlotSelectorsAttribute` 住在 Core/AI，但语义属于消费方的 Workflow 工具箱（`SlotEnumerator<TSlot>` 的校验白名单）；Core 只提供编译期常量容器。动它的语义 = 动 Extension，Core 无感。

说明文字有两条来源：`[AgentContext]` 特性与 `*.agentcontext.xml` 资源文件，在 `AIContextModelBuilder.ReadTexts` 合并（格式与匹配规则见 §七·十四）。

### `[AgentContext]` 的四条硬规则

1. **说明不沿继承链或接口下沉。** 类型/成员上的 `[AgentContext]` 在编译期落到它自己那个目录节点上，运行期没有「继承」这一步：`AgentContextReader.EntryFor(member)` 按 `member.DeclaringType` 查节点，继承来的成员读的是**基类**那条说明，派生类型不会多出一份；普通属性/方法也不扫接口。**例外只有 `ICommand` 属性**：生成期按同名属性回查接口补齐（见下）。
2. **有语言回退，且是「整目标、全有或全无」。** 规则集中在 `AgentTextSelection.Select`（`AgentText.cs`）：先取 `Language == language` 的；若**一条都没有**且请求的不是 `English`，则整体改取 `English` 的那些；`English` 自身无处可退。测试 `Src/Test/Unit/Core/VeloxDev.Core.Test/AI/AgentContextReaderTests.cs`：`..._FallsBackToEnglish`、`..._FallbackIsAllOrNothing`、`..._EnglishRequestNeverFallsBack`、`..._NoEnglishEither_ReturnsEmpty`。各助手走 `AIContextMembers.DescriptionsFor(node, language)`（`AIContextMembers.cs`），按 `MemberInfo`/`Type` 进来的走 `AgentContextReader`，两条都只转调 `Select`。
3. **`HasAgentContext` 不看语言**（`AgentContextReader.HasAgentContext`）：只要有任何语言的标注就为 true，与 `GetContexts` 的选取无关。
4. **一个语言可写多条，全部返回且保序**（`AllowMultiple = true`，`AgentContextAttribute.cs` 的 `AttributeUsage`）；`Context` 默认空串：`[AgentContext(AgentLanguages.English)]` 合法但什么都不说明。

### 权限标注与节点可见性

`[AgentPermission(AgentPermissions.X)]` 与 `*.agentcontext.xml` 的 `<Type permission="...">` / `<Member permission="...">` 在生成期写入 `AIContextNode.RequiredPermissions`。未标记为 `All`，类型权限是成员默认值，成员标注覆盖；XML 覆盖特性；`AgentPermissions` 枚举在 `VeloxDev.AI.Safety`。`None`（0）在 `AIContextModelBuilder` 阶段剔除类型/成员，节点与访问器都不生成。`AIContextNode.IsVisibleTo(granted)`：`required` 或 `granted` 为 `None` 即 false；`required == All`（未标记的默认值，表示不限制）时只要 `granted != None` 即 true；其余要求 `(granted & required) == required`。`AIContextDirectory.List/Entry/Members/MembersAcross/MemberAcross/Member/Resolve`、`AgentContextReader`、`AgentPropertyAccessor`、`AgentCommandDiscoverer`、`AgentMethodInvoker`、`AgentCommandExecutor`、`AgentPropertyPatcher` 均接受可选 `AgentPermissions permissions = All` 过滤（`AgentPropertyAccessor.CopyScalarProperties` 除外）。XML `permission` 支持 `|`、`,`、空白组合、`All`、`None` 与 `AgentPermissions.` 前缀；非法值报 `VELOX_AI_TREE002`。

**只有 `ICommand` 允许接口上的特性算数。** 运行期不扫描接口：`AgentCommandDiscoverer.DiscoverCommands` 直接遍历目录里的 `Commands` 节点，去重交给 `AIContextDirectory.MembersAcross` 的 `seen` 集合。「接口上的标注才算数」前移到生成期 —— `AIContextModelBuilder.InterfaceCommandProperty`（`AIContextModel.cs`，在 `BuildProperty` 与 `BuildPromotedCommand` 里只对命令调用）按同名属性回查接口，把 `[AgentContext]`/`[AgentCommandParameter]` 复制到实现类的命令节点上。对**方法**与**普通属性**没有对应的接口回查。命令标注范本是 `Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Components/ITreeComponent.cs` 的 `CreateNodeCommand` 那一族。

---

## 三、一次发现 / 调用经过谁

```
调用方（Extension）                    Core/AI                                            返回
──────────────────────────────────────────────────────────────────────────────────────────────────
DiscoverCommands(obj, lang)      ─── AIContextDirectory.MembersAcross(类型, "Commands") ─→ IReadOnlyList<AgentCommandDescriptor>
                                     ParameterType ← 节点上的 CommandParameterType 引用
                                     ParameterClrType ← accessor.ParameterType(name)
                                     CanExecute ← accessor.CanExecuteCommand(实参恒为 null)
DiscoverMethods(obj, lang)       ─── MembersAcross(类型, "Methods") + 参数子节点 ───→ IReadOnlyList<MethodDescriptor>
DiscoverProperties(...)          ─── MembersAcross(类型, "Properties") ───────────→ IReadOnlyList<PropertyDescriptor>

ExecuteCommand(obj, "Delete")    → AgentCommandExecutor.ExecuteAsync
                                     → Resolve：NormalizeCommandName → "DeleteCommand" → 节点 → 声明类型的访问器 TryGet → ICommand
                                     → ParseParameter：AgentJsonConverter.Convert(json, accessor.ParameterType(name))
                                     → IVeloxCommandCompletion.ExecuteAndWaitAsync 或 command.Execute(parameter)
                                     → AgentCommandInvocationResult / AgentToolException
InvokeMethod(obj, "Add", [3,7])  → AgentMethodInvoker.Invoke → 节点 → 访问器 TryInvoke：按**实参个数**分派重载
                                     （缺的尾部可选参数由生成代码省略实参，编译器补默认值）→ InvokeResult
SetProperty(obj, "Name", v)      → AgentPropertyAccessor.SetPropertyValue → 节点（CanWrite 标志）→ 访问器 Set
                                     → AIContextConvert → SetResult
```

**共同的形状**：先用 `AIContextMembers.TypeNameOf(target)` 或 `AIContextTreeRegistry.FindAccessor` 确定类型全名（拿不到 = 不在目录里，闭世界，返回空/拒绝），再用 `MembersAcross` 枚举**该类型 + 基类链**上的成员节点，最后用 `AIContextMembers.AccessorFor(node)` 取**声明该成员的那个类型**的访问器 —— 继承来的成员由基类访问器执行，派生类型的访问器里没有它的 `case`。

**支线**：`FindBackingCommand`（属性名 → `Set{X}Command` / `{X}Command`，`AgentCommandDiscoverer.cs`）给消费方的 patcher 判断属性该走 setter 还是命令（只读 `Type.FullName` 查目录）；`AgentTypeResolver.ResolveType` 给「字符串类型名 → `Type`」（查访问器注册表，闭世界）；`AgentContextReader` 只服务类型/成员的说明文字。

**这里没有「谁拥有状态」的问题，只有「谁有副作用」的问题。** 全是静态类和每次调用新建的 DTO，**静态可变状态为零**（`AIContextTreeRegistry` 的 `_fragments` / `_accessors` 只在模块初始化时写一次；`AgentLanguagesExtensions.LanguageCodeMap`，`AgentLanguages.cs`，初始化后再无写者）；长期持有的状态只在消费方。有副作用的入口：`AgentCommandExecutor.ExecuteAsync`/`ExecutePreparedAsync`、`AgentCommandDiscoverer.Execute`、`AgentMethodInvoker.Invoke`、`AgentPropertyAccessor.SetPropertyValue`/`SetProperties`/`CopyScalarProperties`、`AgentPropertyPatcher.Apply`。

---

## 四、不变量

1. **`CanExecute` 只被报告，从不拦截。** `AgentCommandDiscoverer.Execute`、`AgentCommandExecutor` 与消费方工具都不查 `CanExecute` —— `AgentObjectToolkit.ListCommands` 把 `CanExecute` 放进输出，`ExecuteCommand` 经 `AgentCommandExecutor` 直接执行。要拦只能由工具层自己拦。**生成器那条闸不存在**：`WriteTryExecuteCommand` **不**发 `if (!c.CanExecute(parameter)) return false;`。守卫：`Src/Test/Unit/Core/VeloxDev.Core.Test/AI/AgentCommandDiscovererTests.cs` 的 `CanExecute_IsReportedAndNeverEnforced`。
2. **`AgentCommandDescriptor.CanExecute` 的实参恒为 `null`**（`AgentCommandDiscoverer.DiscoverCommands` 传 `null`），命令的 `ParameterType` 不参与 —— 需要非空参数才返回 `true` 的命令被报成 `canExecute: false`。`AgentCommandDiscoverer.CanExecuteCommand` 转发调用方给的 `parameter`（默认 `null`）。
3. **命令名规范化单向且大小写敏感**：`name.EndsWith("Command") ? name : name + "Command"`（`AgentCommandExecutor.NormalizeCommandName`）。发现时给的是**原始属性名**（`"SaveCommand"`），执行时 `"Save"` 与 `"SaveCommand"` 都行，但 `"savecommand"` 会被拼成 `"savecommandCommand"` 然后找不到。
4. **`[AgentContext]` 的语言参数占了位置参数第一位**（`AgentContextAttribute.cs` 的 `AgentContextAttribute` 构造），写不出 `[AgentContext("说明")]`。官方写法是 `[AgentContext(AgentLanguages.Chinese, "说明")]`，例 `Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Common/IWorkflowComponent.cs` 的接口级 `[AgentContext]`。
5. **确认题的默认答案是「拒绝」**：`AgentConfirmationEventArgs.Result` 初值 `Deny`（`AgentConfirmationEventArgs.cs`），处理器忘了赋值 = 拒绝。结果只有 `Deny` / `AllowOnce`，无会话级批准缓存。
6. **`AgentLanguages.Chinese` 与 `ChineseSimplified` 是同一个值**（`AgentLanguages.cs` 的 `Chinese = ChineseSimplified`，值 1）。**未定义值会抛** `ArgumentOutOfRangeException`（`ToLanguageCode`/`GetDisplayName` 两处 switch 的 `_ => throw`），例如 `(AgentLanguages)99`。
7. **码表方向不对称**（`AgentLanguages.cs` 的 `LanguageCodeMap`）：`no`/`nb`/`nn` 都 → `Norwegian`，回程只回 `no`；`zh`/`zh-hans`/`zh-cn`/`zh-sg` → `ChineseSimplified`，回程只有 `zh-Hans`；`zh-hant`/`zh-tw`/`zh-hk`/`zh-mo` → `ChineseTraditional`，回程只有 `zh-Hant`。`TryParseLanguageCode` 先把 `_` 换成 `-`（`normalizedCode`），失败后再按第一个 `-` 切首段重试（`separatorIndex` 分支）—— 重试只取第一段，命中不了 `zh-hk` 这类两段码：`zh-HK-x-foo` 退到 `zh`（→ `ChineseSimplified`），要命中 `zh-hk` 必须原样写 `zh-HK`。`AllLanguages` 从码表派生。

---

## 五、反直觉（带依据）

1. **重载解析按实参个数，不按类型。** 生成期把同一名字的方法排成 `switch (args.Length)`（`AIContextTreeWriter.ArityPlan`）：精确元数优先，其余元数由「必填数 ≤ 个数 < 总数」的那个重载接手（尾部缺的参数由生成代码**省略实参**，编译器补默认值；目录里只存 `Optional` 标志）。**同元数的重载谁赢取决于声明顺序**，`Add(int)` 与 `Add(string)` 仍无法区分。
2. **枚举参数能进去。** 生成的转换走 `AIContextConvert.ToEnum<TEnum>`（按名字 `ignoreCase: true`，或底层值 `Enum.ToObject`，`AIContextConvert.cs`）。
3. **`GetPropertyValue` 对「不可读」与「不在目录里」都回 `null`，不抛。** `CanRead` 是「有**公开** getter」，`{ private get; set; }` 走「不可读」。
4. **`CopyScalarProperties` 转调访问器的 `CopyScalarFrom`**，搬的是目标可写成员中源访问器能读到的那些（`(T)value!` / 转换表）；**零生产调用者**。属性补丁走 `AgentPropertyPatcher`。
5. **`SetProperties` 的 `rejected` 是按名字精确比对的 `ISet<string>`** —— 没有通配、没有前缀规则。
6. **`AgentMethodInvoker` 没有静态面**：没有 `InvokeStatic` 与 `DiscoverMethods(includeStatic:)`，没有 `MethodDescriptor.IsStatic` 与 `ParameterDescriptor.DefaultValue`。静态**方法**不进目录；静态属性/字段仍会带 `AIContextFlags.Static` 进目录，但访问器的 `TryGet`/`Set` 跳过它们。
7. **参数类型只来自 `[AgentCommandParameter]`**（`[VeloxCommand]` 方法也回查接口），目录里没有按方法名猜参数类型的启发式。
8. **`DiscoverCommands` 的顺序是声明顺序**（目录保序）。**同名不同元数的方法在目录里只能留一个节点**（`AIContextTreeRegistry.List` 按名字去重），`DiscoverMethods` 于是一个方法名只报一条 —— 但 `Invoke` 仍按实参个数支持全部重载。
9. **Core/AI 零元数据遍历**，裁剪/AOT 契约开在 `net10.0` / `net11.0` 两档（`Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` 的 `TargetFrameworks` 与 `IsAotCompatible`）；AI 工具面两侧仅有的反射实现是测试工程的 `ReflectionContextOracle`。

---

## 六、入口：我要改 X，先打开哪个文件

| 想改的东西 | 先打开 |
|---|---|
| 命令怎么被执行（名字规范化、错误文本） | `Src/Core/VeloxDev.Core/AI/Commands/AgentCommandExecutor.cs`（`NormalizeCommandName` / `ExecuteAsync` / `ExecutePreparedAsync`）；`AgentCommandDiscoverer.cs` 只做目录与同步包装 |
| **哪些成员算命令、叫什么名字、说明与参数类型从哪来** | **不在本模块** —— 生成期：`Src/Generators/VeloxDev.Core.Generator/Base/AIContextModel.cs`（`BuildProperty` / `BuildPromotedCommand` / `InterfaceCommandProperty`） |
| 方法重载怎么挑、实参怎么补/转 | 生成期：`Src/Generators/VeloxDev.Core.Generator/Writers/AIContextTreeWriter.cs` 的 `ArityPlan` / `WriteInvokeBody`；转换表在同文件的 `RenderConversion` + `AIContextConvert.cs` |
| 属性读写与类型转换规则 | `AgentPropertyAccessor.cs`（发现与拒绝文案）；转换在生成代码里，同上 |
| 类型/成员的继承链怎么走 | `AIContextDirectory.MembersAcross`（`AIContextDirectory.cs`）—— 渲染器与各助手都转调它 |
| 说明文字怎么取（语言、回退、多值） | `AgentTextSelection.Select`（`AgentText.cs`）；节点侧入口 `AIContextMembers.DescriptionsFor`，`MemberInfo`/`Type` 侧入口 `AgentContextReader`（§二表） |
| 语言枚举与码表 | `AgentLanguages.cs` 的 `AgentLanguages`、`LanguageCodeMap`、`AllLanguages`、`ToLanguageCode`/`GetDisplayName` |
| 确认 / 选择 / 工具调用的事件负载 | `AgentConfirmationEventArgs.cs`、`AgentSelectionEventArgs.cs`、`AgentToolCallEventArgs.cs` |
| `SlotSelectors` 的行为 | **不在本模块** —— `.../Functions/Toolkit/WorkflowAgentToolkit.Slots.cs` 的 `ListSlotProperties` / `SetEnumSlotCollection`、`.../WorkflowAgentToolkit.Helpers.cs` 的 `IsEnumTypeAllowed`、`.../Functions/Patching/WorkflowPropertyPatchPolicy.cs` 的 `RejectProperty` |
| 工具面的整体装配 | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/AgentObjectToolkit.cs`（通用对象）、`.../Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs` 的 `BuildToolRegistrations`（工作流） |

---

## 七、AIContextTree：编译期静态目录

`AIContextTree` 把「Agent 面是什么」与「怎么对一个对象动手」前移到编译期，让整套东西在 NativeAOT 下工作。Core 助手与 Extension 的 `AgentContextCollector`、`TypeIntrospector`、`WorkflowAgentScope`、工具箱全部读目录；`…ByReflection` 只在测试工程里当 parity 的 oracle。

### 两半

| | 装什么 | 为什么 |
|---|---|---|
| `AIContextTree`（目录） | 字符串、枚举、整数、数组。**没有** `Type` / `MemberInfo` / 委托 | 模型被**告知**什么；不 root 元数据，可裁剪 |
| `IAIContextAccessor`（访问器） | 每个类型一个生成的类，含 `TargetType => typeof(T)` 与成员操作 | 对对象**做**什么；`typeof` 字面量裁剪安全，并 root 访问器实际碰到的成员 |

目录只装数据；**类型身份全由访问器承担**。一个只以字符串出现在目录里的类型（如 `[SlotSelectors("Some.Type")]`），由它自己那个访问器 root。

### 一个「引用」是 `(kind, path, declaredName)` 三元组

`AIContextRef`（`AIContextTree.cs`）不装结点、不装委托（委托会让裁剪行为依赖委托构造）。当前生成器发出的引用（`BaseInterface` / `MemberType` / `BaseType` / `SlotSelectorType` / `CommandParameterType`）都是**空 `Path` + `DeclaredName`**；`AIContextDirectory.Resolve` 对空 `Path` 走 `PathFor(DeclaredName)`（注册表里一次字典查找）。`DeclaredName` 是源码写的名字，`[SlotSelectors("…")]` 允许写编译期不存在的名字，那种引用解析为 `null`。

### 目录的形状

```
Framework/                          ← Core 自己产的分片（VeloxAgentContextTreeRoot=Framework）
  Components/{Nodes,Slots,Links,Trees}/<类型全名>/{Properties,Fields,Commands,Methods}
  Interfaces/<类型全名>/Properties     Enums/<类型全名>/Members     Data/<类型全名>/…
Customer/                           ← 每个消费者程序集一个分片（默认根）
  …同上
```

`Components` 下四分不是发明的：`WorkflowAgentScope` 的自动发现本来就按这几个接口分类。默认视图模型、框架枚举/接口/数据也都在 `Framework/` 里；`SetAutoDiscovery` 只按目录列举，没有手维护的 `Type[]`。

### 惰性：一个目录一个 `Lazy`

生成器**逐目录**产出 `Lazy<AIContextNode[]>`，`ChildrenOf(path)` 是按路径字符串分派的 `switch`。列一个目录只构建那个目录；解析一个 `Ref` 是独立调用，没有任何遍历会为了它走进子目录。类型名索引同样首次访问时才建字典。

### 生成器：`Src/Generators/VeloxDev.Core.Generator/AIContextTree.cs`

**它不套用 `Analizer.Filters.Targets`**：那套管线的 `IsCandidateClass` 只收 `ClassDeclarationSyntax` 且要求 `partial`，触发集不含 Agent 特性，也表达不了「实现了哪个接口」这种组件身份。它走一次编译级遍历，一次 `AddSource`。两条守卫：`AIContextModelBuilder.Applies` 要求编译引用了 `VeloxDev.AI.AgentContextAttribute`；`VeloxAgentContextTree=false` 可整体关闭。根由 `VeloxAgentContextTreeRoot` 决定（默认 `Customer`，Core 设为 `Framework`），该属性经 `<CompilerVisibleProperty>` 才能被分析器读到。

**框架分片必须在 Core 内部生成。** 目录要收录带 `[VeloxProperty]` 的**私有实例字段**（`AIContextModelBuilder.ReadMembers` 的 `BuildPromotedProperty`）以及只带 `[AgentContext]`/资源点名的私有字段（`BuildDescribedOnlyField`），而 Roslyn **引用程序集里没有私有成员** —— 消费者侧去读引用程序集符号会静默丢掉这些字段行。

### 三条坑

1. **生成器之间看不见彼此的产物。** 目录里的 `Channel` 是 MVVM 生成器写出来的属性，`SaveCommand` 是 CommandWriter 写出来的 —— `AIContextTree` 生成器**看不到它们**，只能复现命名规则。规则抽在 `Base/AIContextNaming.cs`；`MVVMFieldAnalizer`（`Analizer.cs`，转调点 `GetPropertyNameFromFieldName`）与 `CommandWriter.ReadCommandConfig` 都转调它。改一处漏一处会让目录命名不存在的成员，报错落在消费方编译里；`AgentContextReader.EntryFor(MemberInfo)` 靠同一命名习惯把 `FieldInfo` 认回提升条目，只认目录里已存在的名字。
2. **`[VeloxCommand]` 方法在实现类里普遍是 `private`。** 生成出来的命令属性是公开的，命令收录**不能按方法可见性过滤** —— 按 `Public` 过滤会把整个命令面漏掉（`SlotDefaultViewModel` 的命令全是 private）。
3. **访问器够不着别的类型的 `private` 成员。** 提升属性靠生成出来的公开属性（同一个类里，编得过），不是字段本身。

### 明确不在目录里的东西

泛型类型定义与泛型方法、静态类（`(Static)target` 编不过）、`private`/`protected`/`file` 类型、编译器生成的名字、`object` 的四个成员（`ToString`/`GetHashCode`/`Equals`/`GetType`，生成器的 `IsObjectMember` 滤掉）。同元数的重载只留一个，并报 `VELOX_AI_TREE001`。

### 生成器开销

代价集中在 Core（分片是最大的程序集），消费方的增量代价落在噪声里；关闭方式是 `-p:VeloxAgentContextTree=false`。

### 验证在哪

- `Src/Test/Unit/Core/VeloxDev.Core.Test/AI/AIContextTreeTests.cs` —— 注册、目录列举、条目查找、访问器读写与执行，含反向对照（未标注类型查不到路径也没有访问器）。
- `Src/Test/Unit/Core/VeloxDev.Core.Test/AI/AIContextTreeGeneratorTests.cs` —— 用 `GeneratorProbe` 驱动生成器，断言提升名、命令名、重载诊断、无 Agent 面时不产出。
- `Src/Test/Unit/Extensions/VeloxDev.Extensions.Test/Agent/Workflow/AgentContextTreeParityTests.cs` —— 遍历 `Framework/` 下每个类型条目 × English/ChineseSimplified，目录渲染与 `ReflectionContextOracle` 逐字对比。它只验 Framework 根，oracle 自身不在 parity 校验范围内。

裁剪/AOT 的验证方式见 [`VeloxDev.Core.Generator/extension.md`](../VeloxDev.Core.Generator/extension.md) §六。

### Extension 侧的对象面

**`SetAutoDiscovery` 是目录列举**：`WorkflowAgentScope.SetAutoDiscovery` 读 `Customer/{Enums,Interfaces,Data}` 与 `Customer/Components/{Nodes,Slots,Links,Trees}`，每个名字经 `AgentTypeResolver.ResolveType` 换成 `typeof` 字面量再进 `Customer*` 集合；`Framework/` 不被读作 customer 类型。没有 `GetTypes()` + 成员深扫。

**泛型的两条路**（目录不收泛型类型，访问器够不着 `SlotEnumerator<TSlot>`）：

1. `VeloxDev.WorkflowSystem` 的非泛型视图 —— `IConditionalSlotProvider`（`Parent`/`SelectorTypeName`/`SelectorType`/`CurrentValue`/`Slots`/`TrySelect`/`SetSelector`）与 `IConditionalSlot`（`Name`/`Value`/`Slot`），`SlotEnumerator<TSlot>` / `ConditionalSlot<TSlot>` 显式实现。Toolkit 直接转型读取。
2. `IAIContextAccessor` 的 `MemberType(member)` 与 `ParameterType(commandName)` —— 每处都是 `typeof` 字面量（与 `TargetType` 同源），让成员类型以裁剪安全的方式离开访问器。

**值类型也能 `Create`**（`IsRefLikeType` 除外）；`defaultJson_runtimeOnly` 对在存档闭世界内的 struct 同样成立。

**标志**：`Optional`(2048) / `IsValueType`(4096) / `IsSlotCollection`(8192) 等由目录生成器写出。`IsSlotEnumerator` 认 `SlotEnumerator` 与 `IConditionalSlotProvider` 本身及其实现者，不只是 `SlotEnumerator<T>`。

### Core 助手的 API 形状

`PropertyDescriptor.PropertyType` / `MethodDescriptor.ReturnType` / `ParameterDescriptor.ParameterType` 是 `string`，`DiscoverProperties` / `DiscoverMethods` 的 `filter` 是 `Func<string,bool>`。没有 `InvokeStatic`、`includeStatic:`、`MethodDescriptor.IsStatic`、`ParameterDescriptor.DefaultValue`，`CopyScalarProperties` 没有 `skip` 形参（访问器的 `CopyScalarFrom` 接不了它）。`AgentMethodInvoker.Invoke` 有带 `AgentPermissions` 的重载。

**行为事实（都不在 parity 覆盖范围内）：**

- 工具 JSON 里的类型名是目录全名形状（`Int32` → `System.Int32`，泛型带实参）；`AgentObjectToolkitTests.TheListTools_ReportTheTypeNamesTheTreeCarries` 锁住。
- 闭世界：`AgentObjectToolkit` 只对生成器收录过的类型有效 —— 带 `[AgentContext]`/`[AgentPermission]`（自己或成员）、带 `[VeloxProperty]`/`[VeloxCommand]`/`[SlotSelectors]` 的成员、是四个组件接口或 `[WorkflowBuilder.*]` 的实现、或是被某成员声明类型捎带进目录的第二趟类型。其他 POCO 仍会拿到全部工具，但每个都答「不在目录里」；写在 `AgentObjectToolkit` 的 XML 注释里。

### AOT / 裁剪状态

`VeloxDev.Core` 与 `VeloxDev.Extensions.Agent` 的 `net10.0` / `net11.0` 两档开 `IsAotCompatible=true`（两个 csproj 的 `IsAotCompatible`），IL2xxx/IL3050 为 0。工具面与存档路径用 `VeloxDev.Serialization`（生成式 JSON 读写 + 不反射的 JSON 树），不用 Newtonsoft；闭世界、逐字节兼容与读入侧按名字找类型的剩余两处记在 [`VeloxDev.Extensions.Agent/architecture.md`](../VeloxDev.Extensions.Agent/architecture.md) §八。

### 踩过的坑（测试锁定）

- **`Anchor` / `Offset` / `Size` / `Scale` 是 class 不是 struct**，尽管名字像值对象；`GetTypeSchema` 的 `kind` 报 `class`，`IsValueType` 标志只对真的 struct（`CellKey`、`ThreadRef`）为真。
- **`TreeDefaultViewModel` 上没有 `Anchor`** —— 它是节点/插槽的属性。测「命令后备」那条要先把节点挂到树上（`tree.GetHelper().CreateNode(node)`），未挂载时 `ResolveTree` 以「未挂载」拒绝。
- **`FriendlyTypeName` 只把「特殊类型」写短**（`int`/`string`/...）；非特殊的类型实参仍是全名（`ObservableCollection<VeloxDev.WorkflowSystem.INodeComponent>`）。
- **`TreeProperty.Get` 要吞异常**：生成的 `TryGet` 是裸读，一个会抛的 getter 会逃出去。
- **`GetType().Name` 不是反射警告源**：`Object.GetType` 与 `Type.Name`/`FullName` 都没有裁剪注解；裁剪警告来自 `GetProperties`/`GetMethod`/`GetInterfaces`/`GetCustomAttribute`/`Activator.CreateInstance` 这类索取成员的调用。

### 两条契约代价

1. **夹具必须 `internal` 以上。** 生成器跳过私有 / `protected` / `file` 类型，任何要被 Agent 描述的类型都得可见 —— 测试里的 `private sealed class` 夹具读不到说明，用户组件类同理不能是嵌套私有的。
2. **`AgentTypeResolver.ResolveType` 是封闭世界。** `ResolveType("System.String")` 返回 `null` —— 没有分片/访问器的类型解析不到。

### 生成期的约束

- **MVVM 生成器产出的属性也在同一个编译里**，`symbol.GetMembers()` 里既有私有字段又有它提升出的属性。不按名字去掉生成的那份，每个 `[VeloxProperty]` 会在目录里出现两次，顺序也被带偏（`promotedNames`）。
- **同一个目录里不能有两个同名节点**：类型条目与代表它成员目录的 Directory 占位；`List` 的去重方向一变就翻车。
- **`AIContextTreeRegistry.List` 不能排序** —— 排序会抹掉声明顺序，而表格逐字复现反射输出。
- **`Type.FullName` 与 Roslyn 显示名不同形**：嵌套用 `+` 不用 `.`、不带可空标注、不特殊化关键字（`System.Int32` 而非 `int`）。那个字符串既是索引键也是渲染那一行，`Base/AIContextModel.cs` 里 `ReflectionFullName` / `TableType` 各管一头。**每个要去查目录的名字都必须走 `ReflectionFullName`** —— 用 `ToDisplayString(FullyQualifiedFormat)` 时嵌套基类型查不到，继承来的成员整条丢掉。
- **接口上的命令标注要在生成期带回实现类**（`InterfaceCommandProperty` 按同名属性回查 `AllInterfaces`），且**只对命令做** —— 对普通成员做会让 `AgentClass` 表多出行、打翻 parity。
- **诊断要先滤掉 `object` 的四个成员**，不滤会让 `VELOX_AI_TREE001` 报在每个带强类型 `Equals` 的值类型上。
- **缺省参数不用往目录里存默认值**：生成代码只需少写一个实参，C# 在调用点补上默认值；目录只存 `AIContextFlags.Optional` 供描述符报 `IsOptional`。

## 七·五、两个闭世界不是同一个，工具面正好卡在中间

`AIContextTree` 与归档序列化器各有一个闭世界，**收录条件不同**：

| | 谁进去 | 怎么进去 |
|---|---|---|
| **AI 闭世界** | 类型能被 `AgentTypeResolver.ResolveType` 解开 —— 即它有一条**类型条目**和一个 `IAIContextAccessor` | 带 `[AgentContext]`/`[AgentPermission]`（自己或成员）、带 `[VeloxProperty]`/`[VeloxCommand]`/`[SlotSelectors]` 成员、是四个组件接口或 `[WorkflowBuilder.*]` 的实现，或是某候选类型成员的直接声明类型（第二趟，一跳） |
| **归档闭世界** | 类型能被 `VeloxJsonSerializer` 读写 —— 即生成器为它编了 reader/writer | 组件、`[VeloxProperty]`、`[Archivable]`、`[WorkflowBuilder.*]`，或从这些出发沿**成员的声明类型**走到 |

**能解析 ≠ 能重建。** 工具面多处是「模型给一段 JSON，宿主按类型名读回来」，要求**两个闭世界同时成立** —— 两个条件之间没有蕴含关系。

### 缝在哪

- **`SetEnumSlotCollection` 的非枚举路径**（`WorkflowAgentToolkit.Slots.cs`）：`TypeIntrospector.ResolveType(nonEnumTypeName)` 走 AI 闭世界，紧接着 `VeloxJsonSerializer.Deserialize(json, targetType)` 走归档闭世界。provider 是普通类（既不是组件也不是 `[VeloxProperty]` 持有者），**必须自己带 `[Archivable]`**。缺了它工具返回的拒绝语点名加 `[Archivable]`（底层 `VeloxJsonSerializer` 抛 `has no registered JSON reader`）。
- **`AgentPropertyPatcher` / `AgentCommandExecutor` 的枚举参数**：工具面写枚举用名字，而归档引擎的运行期读法没有枚举分支（`TryReadScalar` 对 enum 返回 null，生成的 reader 才用强制转换）。**修在 Core 引擎**：`AgentJsonConverter.Convert` 就地认名字或底层整数，归档引擎的设计不动。
- **`VeloxJsonValue.From` 对运行载荷**：`context.Result` 可以是任一归档不认识的类型，`VeloxJsonValue.From` 会抛；`WorkflowAgentToolkit.DataJson`（`WorkflowAgentToolkit.Helpers.cs`）兜底成文本，`AgentObjectToolkit` 的属性值输出也做同样回退。

### 两条收录规则

- **`[SlotSelectors]` 只往目录里放一条引用，不放类型条目。** 一个只在 `[SlotSelectors]` 里被点名的枚举解析不开，`SetEnumSlotCollection` 答「Type not found」。**选择器枚举要有类型条目**：带 `[AgentContext]`，或在 `*.agentcontext.xml` 里写 `<Type>`（demo 的 `DatasetSource` / `VoltageRange` 在 `Examples/Workflow/Common/Lib/AgentContext.agentcontext.xml`）。演示见 `SetEnumSlotCollectionTests.AnEnumTheTreeHoldsOnlyAsAReference_DoesNotResolve`。
- **非枚举 provider 要带 `[Archivable]`**（demo 的 `PythonPortProvider` 带 `[Archivable(typeof(PythonPort))]`）。

### 守卫

`ClosedWorldBoundaryTests` 按声明整体扫：

- 扫各程序集里**每个** `[SlotSelectors]`（挂在成员上，不是类型上 —— 用 `Type.GetCustomAttributes` 扫会一个都找不到、用例空过），非枚举且非 bool 的断言 `VeloxJsonRegistry.ReaderFor` 非空（测试里有一个故意例外 `NotArchivablePortProvider`）。
- 扫每个组件的命令参数类型，断言可读 / 是枚举 / 是标量 / 在一张具名的接口允许表里（`INodeComponent`、`ISlotComponent`、`ITaskContext`、`IActionPair`）。

两条都带**自证守卫**（扫不到任何条目就红）。

### 工具返回的形状

`SetEnumSlotCollection` 两条路径共用 `EnumeratorResult`，都带 `status: "ok"` / `ok: true` / `selectorType` / `property` / `count` / `slots`（id + label + value）。`slots` 是调用方看见自己那段 JSON 结果的凭据 —— 只回 `{ok, selectorType, property}` 时模型会反复 set/list 打转（test 与源码注释记着实测观察）。

### 七·六、槽属性的判据链

一个槽属性要被工具面认出来，要连过：**生成器给出标志 → 目录带着标志 → 工具按标志解析**。

- **`AIContextFlags.IsSingleSlot` 由目录生成器算**（`AIContextModelBuilder.IsSingleSlotType`），两条判据缺一不可：类型是/实现 `ISlotComponent`，**或**带 `[WorkflowBuilder.Slot<T>]`（该接口由 Workflow 生成器在同一编译趟注入，生成器之间看不见彼此的产物，这里按作者写下的特性兜底；`WorkflowBuilderComponentKind == "Slots"`）。
- **工具侧另有运行期兜底**：`TreeProperty.HoldsASingleSlot(target)` = 标志 `||` 值当前是 `ISlotComponent`。撤掉生成器那条判据时，这个兜底仍让用例通过；两处一起撤才红（`SlotPropertyResolutionTests`）。它同时保住对着旧生成器编译的消费方。
- **`WorkflowPropertyPatchPolicy.RejectProperty`** 拒绝槽属性直接赋值：`IsSingleSlot` 或当前值是 `ISlotComponent`、`IsSlotCollection`、`IsSlotEnumerator`、`HasSlotSelectors` 及有 backing command 的属性都走不通。
- `IsSlotCollection` 对消费方声明的 `SlotEnumerator<T>` 为 true；枚举器装的是 `ConditionalSlot`，不是 `IList`；`ResolveSlotId` 按 `HoldsASingleSlot` → `IsSlotEnumerator` → `IsSlotCollection` 分支，不能落入通用集合分支；`AddSlotToCollection` / `RemoveSlotFromCollection` 也把枚举器单独分出来。

守卫：`SlotPropertyResolutionTests`。生成器那张「谁认 `[WorkflowBuilder.*]`」的表见 [`VeloxDev.Core.Generator/architecture.md`](../VeloxDev.Core.Generator/architecture.md) §六·8。

### 七·七、工具面上的两个坐标系

`SetAnchorCommand` / `SetSizeCommand` 存的是**世界坐标**（字段直存，存档里也是世界值）；而 `node.Anchor` / `node.Size` 的 **getter 为了渲染按画布缩放折叠过**（`Anchor.Collapse`，即除以缩放）。把渲染 getter 当对外读数时：

- 写进去 (3120, 940)，读回来 (2836.36, 854.55)，**比例随用户缩放变**；
- 位置无法往返核对，两次不同缩放下的读数也无法互比。

`ListNodes` / `GetNodeDetail` 报世界坐标（`GetWorldAnchor()` / `GetWorldSize()`），说明里也写明用的是哪个空间。**只在读侧乘回**。守卫在 `NodeGeometryToolTests`（覆盖非单位缩放的读数与往返）。

### 七·八、目录的「谁算组件」判据

`AIContextModelBuilder.ComponentKindOf` 认四个 `I*Component` 接口，也认 `[WorkflowBuilder.*]`（接口是另一个生成器注入的）。`BuildType` 的收录规则是「是组件 / 或被标注过 / 或成员带标注」，只写 `[WorkflowBuilder.Node<T>]` 的节点类型也会进目录；归档侧同理，`VeloxJsonModel.RootReason` 也有 `[WorkflowBuilder.*]` 一条。

这加宽了消费方目录：他们声明的每个组件都进目录（不只带标注的），prompt 体积会涨；`ComponentKindOf` 里返回特性分段的那一行决定它。

守卫：`DiscoveryCoverageTests`。该用例还钉住了**「枚举器不带 `[SlotSelectors]` = 不设限」**（白名单才是限制，没有它就是放开；枚举/布尔一路与自定义 provider 一路各验一次）。

### 七·九、归档的三条「加宽」，目录不需要

归档闭世界沿三条线扩：**派生类向下展开**（`BuildFamilyIndex`）、**字典的键**、**开放泛型根上的类型参数约束**；AI 目录都不需要：

- **向下展开**解决的是「成员声明成基类、装着派生类时 `$type` 要解得开」—— 那是写读文档的问题。目录按类型各有一条，本就没有「按声明类型找运行期类型」这一步；派生类型要么自己带标注，要么经 §七·八 判据进来。
- **字典的键**在目录里没有对应物：目录不描述容器的键类型。
- **开放泛型约束**同样没有对应物：`BuildType` 对开放泛型直接返回 null（生成的 cast 里 `T` 没有绑定）。

### 七·十、可达成员类型与诊断收窄

第二趟（「可达的成员类型」）收录 `Enum | Struct | Class`，扫的是编译里的候选类型成员的直接声明类型与泛型实参（不只已收录类型的成员），一跳、有界。`ListCreatableTypes` 只看 `Framework|Customer` 下的 `Components/Nodes|Slots`，`Data` 条目不会被当成可创建类型报给模型。

`VeloxDev.Extensions.Agent` 自己会因此多出 `VELOX_AI_TREE001`（`AgentPipeline.Use`、`WorkflowAgentScope.SetSkills`）—— 被成员类型捎带进来的宿主 API 也在目录里。于是 `DetectNotices` 收一个 `declared` 集合（第一趟填的），只对**作者自己声明进目录**的类型报；枚举/结构体那一趟本就产生不了诊断。

### 七·十一、详细归说明，返回值保持简单

**返回值每次调用都进模型的上下文**（且累积），说明是**静态的**、每条请求发一次。模型需要知道的东西搬进说明，返回值只放本次调用产出的东西。

例子：`CreateNode` 的 `[Description]` 写明「选择器驱动的节点建出来没有端口，要先 `SetEnumSlotCollection`」；`ConnectEnumSlot` 的两种接收口形态、`receiverCondition` 收什么值（含 provider 的端口名）也写在参数说明里。`PortConnectionRouteTests` 验证连接、拒绝语点名那个参数、`count:0` 确实是 0。

### 七·十二、注册表的锁不能盖住「读别的程序集的静态成员」

`AIContextTreeRegistry.PathFor` 不能在持 `_lock` 时调 `BuildTypeIndex()`：后者读 `fragment.TypeNames`，那是**另一个程序集**的静态类，首次读取会把那个程序集的**模块初始化器**拉起来，而生成的 `{程序集名}_AIContextRegistration.Register()` 里调的 `RegisterFragment` / `RegisterAccessor` **要的正是同一把 `_lock`**。两个线程各碰一半就是 ABBA 死锁；单线程下 Monitor 可重入，不会发生。

**规则**：注册表可以持 `_lock` 做**快照**，凡是会碰到分片自身静态状态的动作都在**锁外**做 —— `List` 锁内取快照、`fragment.ChildrenOf` 锁外；`PathFor` 是「锁内快照 + 锁外建索引 + 按 `_fragmentVersion` 校验后发布」，版本在构建期间变了时，这份索引对快照里的分片仍完整：先查它，命中即返回，未命中才在剩余尝试里重试。

**症状**：宿主**挂起**，只在并发下出现。实测复现、挂起转储与定位手法记在 [`VeloxDev.Extensions.Test/architecture.md`](../VeloxDev.Extensions.Test/architecture.md) §五。

**守卫**：`Src/Test/Unit/Core/VeloxDev.Core.Test/AI/AIContextTreeLockingTests.cs`（`[DoNotParallelize]`）。它不去赛两个 `PathFor`（那个窗口在索引建好后就永久关闭，是空验证），而是把环直接摆出来：探针分片的 `TypeNames` 被读到时放行另一个线程做一次普通 `PathFor`（正是要拿这把锁的操作），看那次查找能否在本次读取返回之前完成；持锁写法下 5 秒超时后断言失败。只有发起线程才拦探针（比 `Environment.CurrentManagedThreadId`），另一个线程若也被拦，会等一个只有它自己能置位的信号 —— 自锁。用例结束时用 `internal static AIContextTreeRegistry.UnregisterFragment(string)`（`AssemblyInfo.cs` 的 `InternalsVisibleTo` 只给 `Core.Test`）把注册表原样还回去。

### 七·十三、提升条目属于字段，不属于生成出来的属性

`AgentContextReader.EntryFor(MemberInfo)` 不能只按成员自己的名字查一次：`[VeloxProperty]` 字段在目录里存的是**提升后的**名字（`payload` → `Payload`），拿 `FieldInfo` 按 `payload` 查是 null。Framework 分片的字段说明来自 `Src/Core/VeloxDev.Core/Assets/VeloxDev.Core.agentcontext.xml`；parity 只比较两种渲染，不验证这条字段查找路径。

**修法是两半，缺一不可**：

| 问谁 | 答什么 |
|---|---|
| `FieldInfo` | 先按自己的名字查；查不到就按**字段承载的条目**反查（名字与声明类型都对上才算），`Properties` 与 `Fields` 两个目录都找 |
| `PropertyInfo` | 命中字段承载的条目时**答空** —— `[VeloxProperty]` 从来没写在属性上 |

**只修前半会让 parity 当场红**：同一个条目会被字段和属性各认领一次，两条路都算「有描述」，每一行变成两行 —— `Data`（`Anchor` / `Offset` / `Size` 的提升字段）与 `Class` 两档都会翻倍。

**判据是 `Kind` + flag，不是「在哪个目录」**：`AIContextNodeKind.Field`（普通公开字段、只带 `[AgentContext]` 或资源点名的私有字段）与 `Kind == Property && IsPromotedField`（提升出来的属性）都算「字段承载」。只带 `[AgentContext]` 或资源点名的私有字段**也按提升名收录**（`BuildDescribedOnlyField(field, PromotedPropertyName(...))`），和提升字段一样按名字查不到。

**歧义时答空**：`volume` 与 `_volume` 会提升成同一个名字，两个都命中就返回 null，不猜。

### 七·十四、说明可以写在 `*.agentcontext.xml` 里

`AIContextTree.cs` 订阅 `AdditionalTextsProvider`，只收后缀 `.agentcontext.xml` 的文件，交给 `AIContextXml.Parse`；`AIContextModelBuilder.Build` 用 `AIContextSupplement` 把条目按符号解析，`ReadTexts` 把资源文字接在特性文字后面。**只在编译期读**：产物里没有 XML，目录仍只装字面量。

格式：

```xml
<AgentContext>
  <Type name="A.B">
    <Text>Type description</Text>
    <Member name="Save">
      <Text>Member description</Text>
    </Member>
  </Type>
</AgentContext>
```

- `language` 是 `AgentLanguages` 的成员名（大小写不敏感）；**省略即 `English`**，只有非英文条目才写 `language`；不是枚举名报 `VELOX_AI_TREE005`。
- 类型名两种写法都认：元数据形状 `A.B+C` 与源码形状 `A.B.C`（`global::` 前缀会去掉）；都查不到报 `VELOX_AI_TREE003`。
- 成员名同时比对目录里的名字与源码符号名：`SaveCommand` / `Save`、`Payload` / `_payload` 都行；都对不上报 `VELOX_AI_TREE004`。成员条目归**声明它的类型** —— 继承来的成员写在基类的 `<Type>` 下，写在派生类上会报 `TREE004`。
- 文字是**追加**的：特性在前、资源在后；同一语言可写多条，顺序保留。
- 类型/成员只靠资源描述也能进目录；私有字段只有资源点名时按描述-only 收录（同 `[AgentContext]`，读写都 false）。
- 语法错误、缺 `name`、非法 `permission` 值报 `VELOX_AI_TREE002`（Error）；未知元素/属性 `VELOX_AI_TREE006`（Warning）。`<Type>`/`<Member>` 可带 `permission`，值按 `AgentPermissions` 常量解析并写入节点。

资源是**每个程序集各自**的：生成器只遍历当前编译，别家的类型解析不到。`VeloxDev.Core.Generator.targets`、`Src/Directory.Build.targets`、`Examples/Directory.Build.targets` 按 `**/*.agentcontext.xml` 收成 `AdditionalFiles`；同一路径被加两次时 `AIContextXml.Parse` 去重。框架自己的说明在 `Src/Core/VeloxDev.Core/Assets/VeloxDev.Core.agentcontext.xml`，由 `VeloxDev.Core.csproj` 显式收。该文件的条目都不写 `language`（英文），中文请求由 `AgentTextSelection.Select` 整体回退到英文。资源不重写继承关系已表达的说明：继承成员由 `AIContextDirectory.MembersAcross` 沿基类链合并，接口基契约由渲染块的 `Base Interfaces` 列出；四个 `*DefaultViewModel` 在资源里没有条目，`ITaskContext` 只留类型说明、不重写 `Input`/`Value`/`Sender`/`Receiver`。

## 八、Agent 节点选中：动态提示词 + 只读查询工具

`VeloxDev.Extensions.Agent` 的 `Agent/Workflow/WorkflowAgentSelectionExtensions.cs` 把宿主选中的节点作为**每轮动态提示词**的一部分交给模型；`WorkflowAgentToolkit` 另外注册只读的 `GetAgentSelection`（`WorkflowAgentToolkit.Queries.cs`），让模型能主动问「当前选中了谁」：

- `node.SelectForAgent()` / `IReadOnlyCollection<INodeComponent>.SelectForAgent()` **并入**该树的选中集（并集，重复不计）；`tree.ClearAgentSelection()` / `tree.GetAgentSelection()` 清空与读取（返回快照副本，按选择顺序）。
- `node.DeselectForAgent()` / `IReadOnlyCollection<INodeComponent>.DeselectForAgent()` 只释放指定节点，保留其余节点与顺序；未选中/未挂载的节点忽略，未命中任何快照时不推进 revision。
- **返回值是 HashSet 风格且全程静默**：单节点注册/释放返回 `bool`；集合注册/释放返回 `int`（实际新增/移除数）；内部异常返回 `-1`。null、未挂载、不在 `tree.Nodes`、没有稳定 `RuntimeId` 的节点跳过，不抛异常。`ClearAgentSelection` 返回释放数（null 树 / 空集为 0，内部异常 -1）；`GetAgentSelection` 对 null 树抛 `ArgumentNullException`。要“替换”选中集，先 `ClearAgentSelection` 再注册。
- 存储是**每棵树一份**的 `ConditionalWeakTable<ITreeComponent, State>`（`WorkflowAgentSelection.cs`）。选中集在调用时取身份快照（稳定 `RuntimeId` + 类型名），渲染不读活模型。
- **移除靠反向表**：`ConditionalWeakTable<INodeComponent, NodeOwner>`（值是树的 `WeakReference`）。`ConditionalWeakTable` 在 netstandard2.0 上不可枚举，节点删除后 `Parent` 已为 null 时反向表仍能找到那棵树。`Set`/`UpdateOwners` 负责同步旧/新节点归属，`Remove` 只清归属未变的那一项。
- **选中即订阅，删除/重父自动移除**：`Observe` 订阅节点的 `PropertyChanged`（`Parent`）、父树的 `Nodes.CollectionChanged`（Remove/Replace/Reset，以及整条 `Nodes` 属性被替换）与 helper 的 `INodeEvents.Deleted`；`Unobserve` 在节点移出选中集时对称摘除。标准删除路径上三条都会触发，`Remove` 幂等；`Nodes.Clear()` 的 Reset 与整条 `Nodes` 属性替换都清空该树选中集。**订阅只观察工作流，不写模型**；`TreeObserver` 只持树的弱引用。
- `WorkflowAgentScope.ContextKey`（`WorkflowAgentScope.Envelope.cs`）把选中集 revision 与 `Version` 打包（高/低 32 位）；selection 改 → 动态指令重渲染，但 `Version` 不变 → `BuildDynamicTools` 不重建工具。`GetAgentSelection` 是固定的只读工具（`RequiredPermissions=Observe`，默认归入 `BudgetBucket=Read`），存在与否不随选中集变化。
- `RenderDynamicInstructions` 调用 `WorkflowAgentSelection.Render(Tree)`；标题固定为 `## Current Node Selection`，最多列 64 个身份（`MaxRenderedNodes`），计数仍是全量。
- **提示词是主路径，工具是兜底**：模型问「选中了谁」时 `GetAgentSelection` 返回 `{status,count,nodes:[{i,id,t}]}`；空表就是没选中，模型不该从 `ListNodes` 猜。宿主不产生选中集时两处都为空。
- **demo 的加载路径与库契约不同**：库的 `LoadWorkflow`（`WorkflowAgentScope.Main.cs`）换掉 scope 的 `Tree` 并要求宿主在 `TreeChanged` 上重绑；`Examples/Workflow/Common/Lib/DependencyInjection/DemoWorkflowLoader.cs` 带目标树时改用 `VeloxJsonSerializer.Populate` 原地读入，画布、scope 与选中集因此保持同一棵树。
- 守卫：`Src/Test/Unit/Extensions/VeloxDev.Extensions.Test/Agent/Workflow/WorkflowAgentSelectionTests.cs`、`.../Functions/AgentSelectionToolTests.cs`。

### 八点五、Demo 接线：Ctrl+click 与卡片光环

- 共享桥：`Examples/Workflow/Common/Lib/ViewModels/Workflow/AgentSelection.cs`。`Toggle` 调扩展的 `SelectForAgent`/`DeselectForAgent`，再用静态 `Changed` 事件广播；不往节点模型写伪属性，也不触发 `PropertyChanged`。
- 输入点：WPF/Avalonia/WinUI/MAUI/Blazor 的 `VetoFrameworkGestures` 在 `InputModifiers.Control` 分支调 `AgentSelection.Toggle(e.Target as INodeComponent)` 并照旧置 `PreventDefault`；WinForms 在 `WorkbenchView.xaml.cs` 的指针处理里同样做；Jalium 在 `NodeEditorSurface.OnLinkPointerPressed` 里处理 Ctrl+左键。Trimmed demo 不接 Agent 选中。
- 视觉（紫罗兰 `#A78BFA`）：
  - WPF：`AgentSelectionVisual` 在外层 `UserControl` 上写 attached `IsSelected`；`Examples/Workflow/WPF/Demo/Themes/CardTheme.xaml` 的 `CardBorderStyle` 用 DataTrigger 加边框 + `DropShadowEffect`。节点视图构造函数各调一次 `Attach(this)`。
  - Avalonia：`AgentSelectionVisual` 给 `UserControl` 加 `agent-selected` 类；`Views/Workflow/CardTheme.axaml` 的 `.agent-selected Border.card` 设边框 + `BoxShadow`。**类型选择器 `UserControl.agent-selected` / `Control.agent-selected` 不命中派生视图**，必须用类选择器 `.agent-selected`。
  - WinUI/MAUI：`AgentSelectionVisual` 在 Loaded 后找到卡片 `Border`，直接改 `BorderBrush`/`BorderThickness`（WinUI）或 `Stroke`/`StrokeThickness`/`Shadow`（MAUI），离开时恢复原值。
  - Jalium：`NodeViewBase.Bind` 在设计尺寸的 `frame` 里（`Viewbox` 内，与卡片同坐标系）放一个 ring `Border`，`AgentSelection.Changed` 到达时切 `Visibility`。
  - Blazor：`TemplateNodeView.razor` 给 `.wf-card` 加 `agent-selected`；代码后置订阅 `AgentSelection.Changed` 并 `StateHasChanged`；`app.css` 用 `outline` + `box-shadow`（不改布局）。
  - WinForms：只接输入与 `AgentSelection.Toggle`，没有卡片选中视觉。
- 所有卡片视觉按**引用相等**匹配自己的节点；订阅在视图卸载/DataContext 置空时解除，避免静态事件把池化视图拽住。
