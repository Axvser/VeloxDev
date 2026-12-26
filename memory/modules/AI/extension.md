# AI — 扩展

> 代码：`Src/Core/VeloxDev.Core/AI/`（命名空间 `VeloxDev.AI`）。
> 消费方：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/` 与根目录 `AgentEx.cs`（同一命名空间树下）。**单向依赖：Extension → Core。**
> 平台差异：**本模块没有平台轴**（无 GUI 依赖），没有 `adapters/`。
>
> 推论的机制依据在 `architecture.md`。

---

## 一、扩展点地图

| 我要扩展… | 扩展点 | 具体位置 |
|---|---|---|
| 给类型/属性/方法/命令补说明文字 | `[AgentContext]` | 声明 `AgentContextAttribute.cs` 的 `AgentContextAttribute`；**运行期没有读取点** —— 生成器在编译期把它渲染成 `AgentText` 存进目录；语言与回退规则只在 `AgentTextSelection.Select`（`AgentText.cs`），节点侧入口 `AIContextMembers.DescriptionsFor`，`Type`/`MemberInfo` 侧入口 `AgentContextReader`（`architecture.md` §二） |
| 给类型/成员声明 Agent 权限 | `[AgentPermission(AgentPermissions.X)]` 或 `*.agentcontext.xml` 的 `permission="..."` | 生成器写入 `AIContextNode.RequiredPermissions`（未标记 `All` 表示不限制，类型默认、成员覆盖，XML 覆盖特性）；`None` 在生成阶段剔除；消费助手传 `permissions` 过滤，默认 `All`（`architecture.md` §二「权限标注与节点可见性」） |
| 把说明从代码里搬进资源文件 | `*.agentcontext.xml` | 生成器读 `AdditionalFiles`（`Src/Generators/VeloxDev.Core.Generator/Base/AIContextXml.cs`），`AIContextSupplement` 按符号解析后由 `ReadTexts` 接到特性文字后面；格式与匹配规则见 `architecture.md` §七·十四 |
| 声明一个命令要吃什么参数 | `[AgentCommandParameter]` | 声明 `AgentCommandParameterAttribute.cs` 的 `AgentCommandParameterAttribute`；**只有生成器读**（`AIContextModelBuilder.ReadCommandParameterType`），存成节点上一条 `CommandParameterType` 引用 |
| 限定 `SlotEnumerator<TSlot>` 允许哪些 selector 类型 | `[SlotSelectors]` | 声明 `SlotSelectorsAttribute.cs` 的 `SlotSelectorsAttribute`；**Core 零读取**（生成器读，存成 `SlotSelectorType` 引用），判断全在消费方 |
| 控制 Agent 能写哪些属性 | `rejected` 集合 | `AgentPropertyAccessor.SetProperties`；由消费方构造时传（`Src/Extensions/VeloxDev.Extensions.Agent/Agent/AgentObjectToolkit.cs` 的 `AgentObjectToolkit` 构造） |
| 加一个语言 | `AgentLanguages` 枚举 + 码表 + 两处 switch | `AgentLanguages.cs` 的 `AgentLanguages`、`LanguageCodeMap`、`ToLanguageCode`、`GetDisplayName`（联动见 §四·1） |
| 把一个新的对象整体暴露成工具面 | `AsAgentToolkit()` / `AsAgentTools()` | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/AgentObjectToolkitExtensions.cs` 的 `AsAgentToolkit` / `AsAgentTools` |
| 给确认/选择接自己的交互 | `Func<..., Task>` 或 `IAgent*Handler` | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/Scope/WorkflowAgentScope.InteractionAndPermissions.cs` 的 `SetConfirmationHandler` / `SetSelectionHandler`（接口实现见 `Agent/AgentInteractionHandlers.cs`） |
| 让用户选中的节点进入 Agent 上下文 | `SelectForAgent` / `DeselectForAgent` / `ClearAgentSelection` / `GetAgentSelection` | `Src/Extensions/VeloxDev.Extensions.Agent/Agent/Workflow/WorkflowAgentSelectionExtensions.cs`；动态段在 `Workflow/Scope/WorkflowAgentScope.Envelope.cs` 的 `RenderDynamicInstructions` → `WorkflowAgentSelection.Render`；只读工具 `GetAgentSelection` 在 `.../Functions/Toolkit/WorkflowAgentToolkit.Queries.cs` |
| 加一种新的「特性 + 读取语义」能力 | 特性类 + **一个生成期读取点** | 见 §二·6 —— 说明文字的语言选取规则收敛在 `AgentTextSelection.Select`，新助手照 `AgentContextReader`/`AIContextMembers.DescriptionsFor` 转调它，不复制过滤条件 |

---

## 二、官方做法 vs 看着能编译、但错的捷径

### 1. `[AgentContext]` 的位置

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 把 `[AgentContext]` 写在基类上，指望派生类的属性/方法带下来 | 属性与方法**不继承**：目录按类型分别收录成员，派生类型读自己那份（基类的成员只能通过基类链被"发现"，不会把说明挪到派生类型的同名成员上） | `AIContextModelBuilder.ReadMembers`（只读 `symbol.GetMembers()`） |
| 给**命令**补说明时写在具体类的属性上 | 对 `ICommand` 而言**接口上的才算数** —— 生成器按同名属性回查接口，接口上写了就用接口的 | 生成器 `AIContextModelBuilder.InterfaceCommandProperty` |
| 给**普通属性/方法**补说明时写在接口上 | **不生效**：只有命令那条路会回查接口，属性/方法不扫接口 | 同上，`InterfaceCommandProperty` 只在 `isCommand` 时调用 |
| 只写英文，就以为中文/日文界面下这个成员没有说明 | **有语言回退，但是整目标、全有或全无**：该目标一条目标语言都没有时整体退回英文；只要命中 ≥ 1 条目标语言，就不会夹带英文 | `AgentTextSelection.Select`（`AgentText.cs`）；测试 `.../AgentContextReaderTests.cs` 的 `..._FallsBackToEnglish` / `..._FallbackIsAllOrNothing` |
| 只写了中文，指望英文界面也能看到 | **英文无处可退**：`language == English` 时直接返回命中集（可能为空） | 同上；测试 `..._EnglishRequestNeverFallsBack` |
| 写 `[AgentContext("说明")]` | **编译不过**：位置参数第一位是 `AgentLanguages` | `AgentContextAttribute.cs` 的构造签名 |

**官方**：命令的说明与参数类型标在**接口**上（`Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Components/ITreeComponent.cs` 的 `CreateNodeCommand` 那一族是范本）；其它成员标在**声明它的那个类**上。想支持几种语言就写几条 —— 不必为回退而写：整目标缺该语言时会自动退回英文。

### 2. 暴露一个命令

**官方**：一个 `ICommand` 类型的公开属性 +（可选）`[AgentCommandParameter(typeof(T))]`。

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 以为 `canExecute: false` 会挡住执行 | **`CanExecute` 只被报告，从不被强制** —— `AgentCommandDiscoverer.Execute`、`AgentCommandExecutor` 与工具都不查它；生成器**不**发 `if (!c.CanExecute(parameter)) return false;` | `AgentCommandDiscoverer.cs` 的 `Execute` / `CanExecuteCommand`；`.../Agent/AgentObjectToolkit.cs` 的 `ListCommands` / `ExecuteCommand` |
| 用 `FindBackingCommand` 当通用的「属性→命令」映射 | 它只认两种命名：`Set{X}Command` 与 `{X}Command`；别的命名返回 `null`（调用方通常据此当成「没有命令」）。形参仍是 `Type`，但只读它的 `FullName` 查目录 | `AgentCommandDiscoverer.FindBackingCommand` |
| 用 `Execute(target, "saveCommand")` 之类的大小写变体 | 规范化是 `EndsWith("Command")`，大小写敏感 → 拼成 `saveCommandCommand` 然后找不到 | `AgentCommandExecutor.NormalizeCommandName` |
| 让命令属性抛异常 | 同步包装器把异常吞成 `AgentCommandExecuteResult.Error` 字符串，只留 `ex.Message`；异步入口抛 `AgentToolException`（带 inner exception） | `AgentCommandDiscoverer.Execute` 的 try/catch；`AgentCommandExecutor.ExecuteResolvedAsync` |
| 把命令体写成**显式接口实现** | 目录只收录公开成员，显式实现的那个属性不算 —— 命令整个消失 | `AIContextModelBuilder.ReadMembers` 的 `Accessibility.Public` 过滤 |

### 3. 让 Agent 改属性

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 用 `SetProperties` 的 `rejected` 做通配/前缀屏蔽 | 它是**精确名字**比对的 `ISet<string>`，没有模式匹配 | `AgentPropertyAccessor.SetProperties` |
| 用 `CopyScalarProperties` 做「同名字段对拷」并期待类型自适应 | 名不副实：它转调访问器的 `CopyScalarFrom`，搬的是目标可写成员中源访问器能读到的那些，类型不同时走生成期转换表、失败被吞掉。**零生产调用者**；属性补丁走 `AgentPropertyPatcher` | `AgentPropertyAccessor.CopyScalarProperties` |
| 靠 `SetPropertyValue` 报错来兜住非法值 | 它查目录拿 `CanWrite` 再写：枚举**能从字符串（ignoreCase）或数字进来**，其它不受支持的转换会抛、并被吞成 `SetResult.Error`（不会有异常逃出到调用方）。「不在目录里」与「只读」是两条不同的错误文案 | `AgentPropertyAccessor.SetPropertyValue`；`AIContextConvert` |
| 以为写一个**不在目录里**的属性会悄悄失败 | 会失败，但原因是闭世界：**类型本身**不在目录里时，连属性列表都是空的 | `AIContextMembers.TypeNameOf`；`architecture.md` §七 |

### 4. 方法调用

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 以为 `Invoke` 会按**类型**挑重载 | 它按**实参个数**挑：生成期排好的元数表里，精确元数优先，其余元数由「必填数 ≤ 个数 < 总数」的那个重载接手。同元数的重载分不开 | 生成器 `Writers/AIContextTreeWriter.cs` 的 `ArityPlan` |
| 以为传少了参数会失败 | 缺的尾部可选参数由生成代码**省略实参**、编译器补默认值 | 同上，`WriteInvokeBody` |
| 传一个目录里认不出的参数类型 | 转换表就是生成期那张 `RenderConversion`（`AIContextConvert`）：字符串 / 数字 / bool / char / 日期 / `Guid` / `TimeSpan` / 枚举，其余一律 `(T)value!` 硬转，转不过就返回一句错误 | `AgentMethodInvoker.cs` 的 `Invoke` |
| 用 `DiscoverMethods` 的输出当「方法全集」 | **一个方法名只报一条**（目录按名字去重），虽然 `Invoke` 支持该名字的全部元数 | `AgentMethodInvoker.DiscoverMethods` |
| 在目录里找**静态**方法 | 没有：目录不录静态方法，访问器只对实例做事。没有 `InvokeStatic` / `includeStatic`，没有回退 | `architecture.md` §五·6 |

**官方**：枚举参数能直接传（`AIContextConvert.ToEnum<T>`，按名字或底层值）。需要更复杂的参数时，推荐给目标对象加一个**收 `string`/`int` 的包装方法** —— 转换发生在你自己的代码里，比依赖生成期那张表可控。

### 5. `[SlotSelectors]`

**官方**：用 **`typeof` 构造**（`[SlotSelectors(typeof(MyEnum))]`）。

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 用字符串构造指望跨程序集能解析 | 字符串形式**能编译**，但白名单校验是**对字符串的 Ordinal 精确比对**：`IsEnumTypeAllowed` 拿 `selectorType.FullName` 去比生成期记下的 `SlotSelectorType` 引用名（`.../Functions/Toolkit/WorkflowAgentToolkit.Helpers.cs` 的 `IsEnumTypeAllowed`），生成的类型名要与所写的字符串**逐字符相同**才行。没有任何 `Type.GetType` 或程序集扫描（全仓已零反射），`AgentTypeResolver.ResolveType` 也是闭世界 | `WorkflowAgentToolkit.Helpers.cs` 的 `IsEnumTypeAllowed`；对照 `AgentTypeResolver.cs` 的 `ResolveType`、`.../Functions/TypeIntrospector.cs` 的 `ResolveType` |
| 给 `[SlotSelectors]` 属性直接 patch | 消费方**按代码硬拒** | `.../Agent/Workflow/Functions/Patching/WorkflowPropertyPatchPolicy.cs` 的 `RejectProperty`（`HasSlotSelectors` 分支） |
| 以为空数组 = 什么都不允许 | 两个集合都空时语义是**「任意类型都接受」**（没有任何 `SlotSelectorType` 引用时 `IsEnumTypeAllowed` 返回 true） | `SlotSelectorsAttribute.cs` 的 `AllowedEnumTypes` / `AllowedEnumTypeNames` 注释 |

### 6. 新增一种「特性 + 读取语义」

**官方**：特性类 + **生成期的一个读取点**。说明文字在编译期被渲染成 `AgentText` 存进目录，运行期只是取值，规则只在 `AgentTextSelection.Select`（`AgentText.cs`）。两条取值入口都是转调：节点侧 `AIContextMembers.DescriptionsFor(node, language)`（各助手用），`Type`/`MemberInfo` 侧 `AgentContextReader`（消费方与表格用）。要新增一种读取语义（「回退英文」正是上一次的例子）改 `Select` 一处即可；**新写助手时照这个形状走**。

**新增一个标注特性**（比上面多一步）：特性类 + `AIContextModelBuilder` 里的一处读取 + 目录节点上的承载方式（要么进 `AIContextFlags`，要么进 `AIContextRefKind`）—— 每个特性各自是这几样的一种组合，照抄最近的那个。

### 7. 命令与属性写入只有 Core 一条管线

**官方**：命令发现/执行走 `AgentCommandDiscoverer` + `AgentCommandExecutor`，属性补丁走 `AgentPropertyPatcher`；通用对象工具与工作流工具都调用这两条引擎：

| 行为 | 实现 | 调用方 |
|---|---|---|
| 列出/执行命令 | `Src/Core/VeloxDev.Core/AI/Commands/AgentCommandExecutor.cs` + `AI/AgentCommandDiscoverer.cs` | `AgentObjectToolkit`、`WorkflowAgentToolkit`（`ListComponentCommands` / `ExecuteCommandOnNode` / `ExecuteCommandById`） |
| 批量写属性 | `Src/Core/VeloxDev.Core/AI/Patching/AgentPropertyPatcher.cs` + `AI/Commands/AgentJsonConverter.cs` | `AgentObjectToolkit`、`WorkflowAgentToolkit`（传 `WorkflowPropertyPatchPolicy`） |

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 以为 `AgentCommandDiscoverer.Execute` 是工作流路径 | 它只是 `AgentCommandExecutor.ExecutePreparedAsync` 的同步包装；参数转换统一走 `AgentJsonConverter`（运行期，改一次全生效） | `AgentCommandDiscoverer.Execute` |
| 以为枚举参数仍会抛 | `AgentJsonConverter.Convert` 认枚举名或底层整数，`AgentPropertyPatcher` 与 `AgentCommandExecutor` 共用 | `AgentJsonConverter.cs` |
| 在 `CanExecute` 上拦执行 | `CanExecute` 只报告不强制；要拦在工具闸门或命令体里做 | `AgentCommandExecutor.Resolve` / 各工具 |

改动命令语义只需改 Core 引擎；工作流独有的东西只剩 `WorkflowPropertyPatchPolicy` 与工具层的策略/描述。

### 8. 节点选中是上下文，外加一个固定的只读查询工具

**官方**：宿主在自己的选中变化处理器里调 `node.SelectForAgent()` 或 `nodes.SelectForAgent()`，或直接读写树唯一的 `WorkflowSelection.For(tree)`（GUI 组选与 Agent 聚焦共用）；scope 的下一次调用自动把选中集渲染进动态指令。工具集不随选中变化；`GetAgentSelection` 是固定注册的只读兜底。

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 给每次选中变化新增/重建工具 | 选中集是**每轮都该在系统提示词里**的宿主状态；工具集只随 `Version` 重建。模型可通过固定只读工具 `GetAgentSelection` 查询 | `Agent/Workflow/WorkflowAgentSelectionExtensions.cs`；`WorkflowAgentScope.Envelope.cs` 的 `RenderDynamicInstructions`；`WorkflowAgentToolkit.Queries.cs` 的 `GetAgentSelection` |
| 在选中变化时 `BumpVersion()` | `Version` 同时驱动 `BuildDynamicTools`，会让工具集重建；选中只该改上下文 | `WorkflowAgentScope.ContextKey` 的 remarks；`BuildDynamicTools` 只按 `Version` 复用 |
| 以为 `SelectForAgent` 会替换选中集 | 它是**并集**：已在集合里的节点不重复、不计数；要替换先 `ClearAgentSelection` 再注册 | `WorkflowAgentSelectionExtensions.SelectForAgent` / `WorkflowAgentSelection.Add` |
| 以为无效输入会抛异常 | 注册/释放全程静默：单节点返回 `bool`、集合返回实际新增/移除数、内部异常返回 `-1`；null / 未挂载 / 不在 `Nodes` / 无 `RuntimeId` 一律跳过 | `WorkflowAgentSelectionExtensions` 的 `try/catch` 与 `IsMounted` / `IRuntimeIdentifiable` 检查 |
| 只为了移除一个节点就重新注册整个集合 | 并集不会移除已有的；要移除用 `DeselectForAgent`，节点自己释放即可，其余节点与顺序原样保留 | `WorkflowAgentSelectionExtensions.DeselectForAgent` |
| 以为删除/重父后必须手动 `DeselectForAgent` | 通道已订阅：`Parent`、父树 `Nodes.CollectionChanged`（Remove/Replace/Reset）、`INodeEvents.Deleted` 与整条 `Nodes` 属性替换；任一命中自动移除/清空。显式调用只用于宿主自己的取消选中 | `WorkflowSelection.UpdateNodeSubscriptions` / `OnNodesChanged` / `OnNodePropertyChanged` / `OnNodeDeleted` / `OnTreePropertyChanged` |
| 在选中时写工作流上下文（加字段、改状态、改事件） | 选中只**观察**工作流，不写模型，也不改 `I*Component` 或 Core | 同上；`WorkflowSelection` 随树 CWT 回收 |
| 用 `node.Parent` 找树来移除 | 节点删除后 `Parent` 已经是 null；移除走反向表（节点 → 通道弱引用），删除后仍能自释放 | `WorkflowSelection.Owners` / `RemoveFromAny` |
| 渲染时读 `node.Anchor` / 遍历 `tree.Nodes` | 上下文渲染可能跑在 agent 线程；遍历 UI 的 `ObservableCollection` 会与宿主编辑竞争。通道 `Nodes` 返回数组副本 | `WorkflowSelection.Nodes`；`WorkflowAgentSelection.Render` |
| 把选中集做成全局单例 | 每树一份；`ConditionalWeakTable` 随树释放 | `WorkflowSelection.Instances` |
| 以为删除节点后快照会保留它 | 通道在变更事件到达时自动移除；`Nodes.Clear()`/替换整条集合直接清空 | `WorkflowSelection.OnNodesChanged` / `ReconcileWithTree`；`WorkflowAgentSelectionTests` |

### 9. 资源文件

**官方**：把说明搬进 `*.agentcontext.xml`，作为 `AdditionalFiles` 进编译；生成器把文字写进目录，产物里没有 XML。

| 捷径 | 为什么错 | 依据 |
|---|---|---|
| 以为它是运行期内嵌资源 | 只在**编译期**读；改 XML 要重新构建。目录仍是字面量，运行期没有任何资源查找 | `AIContextTree.cs` 的 `AdditionalTextsProvider`；`AIContextXml.Parse` |
| 在 XML 里写 `zh-Hans` / `en` | 只认 `AgentLanguages` 的成员名，写错报 `VELOX_AI_TREE005` 并丢掉那条文字 | `AIContextXml.BuildLanguageMap` / `ParseText` |
| 在消费方 XML 里描述框架类型 | 每个程序集的分片由各自构建生成，本项目的 XML 只查本编译 | `AIContextSupplement.Resolve`（`candidates` 来自当前 `Compilation`） |
| 在派生类条目下描述继承来的成员 | 成员条目归**声明类型**，写在派生类上会报 `TREE004` | `AIContextSupplement.AddTexts` 按 `symbol.ContainingType` 查条目 |
| 只写一个空 `<Type>`（针对本不会被收录的类型） | 没有文字、没有成员，类型不会因此进目录；条目未被认领报 `VELOX_AI_TREE003` | `BuildType` 的 `annotated` 判据；`AIContextSupplement.Report` |
| 指望资源**覆盖**特性文字 | 文字是追加的（特性在前、资源在后）；迁移时把原特性删掉 | `AIContextModelBuilder.ReadTexts` |

---

## 三、步骤清单

### A. 给一个成员补 Agent 说明

1. 定位它**被读取的方式**：命令 → 写在**接口**上；属性/方法/类型 → 写在**声明类**上。
2. 每种要支持的语言各写一条 `[AgentContext(AgentLanguages.X, "…")]`（同一语言可多条，全部会返回）。
3. 命令若带参数，另外补 `[AgentCommandParameter(typeof(T))]` —— 参数类型**只从这里来**：写在实现类属性上就用它，写在接口上由生成器按同名属性回查、复制到实现类的命令节点（`AIContextModelBuilder.InterfaceCommandProperty`，`AIContextModel.cs`）；`[VeloxCommand]` 方法也按生成的命令属性名回查接口。
4. 自检：用目标语言调一次 `AgentContextReader.GetContexts(...)`。返回空数组 = 该目标**既没有目标语言、也没有英文**标注；只写英文时返回的是英文那几条（回退），不是空，也不是「两种语言都有」。

### B. 暴露一个新命令

1. 目标类型（通常是接口）上加一个 `ICommand` 公开属性，命名以 `Command` 结尾。
2. 需要参数就在同一位置加 `[AgentCommandParameter(typeof(T))]`；参数类型由访问器的 `ParameterType(commandName)`（`typeof` 字面量）取回给生成式序列化器；它必须是目录/序列化契约认得的类型（见 §四·4 与 `ClosedWorldBoundaryTests`）。
3. 不要在 `CanExecute` 上寄托拦截 —— 要拦就在工具层拦。
4. 命令体抛出的异常会被 `AgentCommandDiscoverer.Execute` 吞成一句错误字符串；异步入口抛 `AgentToolException`。要保栈要自己 catch 后写日志。
5. 别写成**显式接口实现**：目录只收公开成员，显式实现的命令整个不出现。

### C. 给 `SlotEnumerator` 属性加白名单

1. 在 `SlotEnumerator<TSlot>` 属性（或它的后备字段）上标 `[SlotSelectors(typeof(A), typeof(B))]` —— **用 typeof**。
2. 消费方两处会读它：`ListSlotProperties` 输出白名单、`SetEnumSlotCollection` 的校验（`.../Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Slots.cs` 与 `.../WorkflowAgentToolkit.Helpers.cs` 的 `IsEnumTypeAllowed`）。
3. `AgentPropertyPatcher` 经 `WorkflowPropertyPatchPolicy` 自动拒绝直接 patch 这个属性，**不需要额外注册**（`.../Agent/Workflow/Functions/Patching/WorkflowPropertyPatchPolicy.cs` 的 `RejectProperty`）。
4. 选择器枚举本身要有目录类型条目（`[AgentContext]` 或 `*.agentcontext.xml`），缺少条目时 `SetEnumSlotCollection` 解析不开（`architecture.md` §七·五）。

### D. 把一个新的对象类型整体暴露成工具面

0. **目标类型必须先被生成器收录**（闭世界）：它自己被 `[AgentContext]`/`[AgentPermission]` 标注过，或它的某个成员带这些或 `[VeloxProperty]`/`[VeloxCommand]`/`[SlotSelectors]`，或它实现了工作流组件接口之一 / 带 `[WorkflowBuilder.*]`，或是被成员声明类型捎带进目录。未收录时工具照样建出来，但每一个都只回「不在目录里」。
1. 消费方调用 `obj.AsAgentToolkit(language, rejectedProperties)`（`.../Agent/AgentObjectToolkitExtensions.cs`），得到一组基础工具（`CreateTools`，工具表就是它返回的那个数组）。
2. `rejectedProperties` 只影响 `PatchProperties` 一路，**不影响** `SetProperty`（单属性写，`AgentObjectToolkit.SetProperty`）—— 要屏蔽必须两条都走 `rejected`，或不在工具面暴露写工具。核对：`SetProperty` 调 `SetPropertyValue`（无 rejected 参数）。
3. 目标若绑在某条 UI 线程上，**必须自己设 `ToolPipeline.MarshalTo`**：Core 不注册任何编组（`architecture.md` §一表）。

### E. 加一个语言

见 §四·1 的联动表 —— 这条没有「只改一处」的走法。

### F. 让选中的节点成为 Agent 的工作集

1. 宿主在选中变化时调 `node.SelectForAgent()`（单选）或 `nodes.SelectForAgent()`（多选，传 `IReadOnlyCollection<INodeComponent>`）；这是**并集**，重复注册不计数。要替换选中集，先 `tree.ClearAgentSelection()` 再注册。
2. 释放单个/多个节点用 `node.DeselectForAgent()` / `nodes.DeselectForAgent()`；回到全图用 `tree.ClearAgentSelection()`；读当前选中集用 `tree.GetAgentSelection()`。删除、重父、从 `Nodes` 移除、`Nodes.Clear()`、整条 `Nodes` 替换、helper 的 `Deleted` 都会自动释放，不需要宿主补调。
3. 返回值按 HashSet 语义：单节点 `bool`，集合 `int`（实际新增/移除数），内部异常 `-1`；不要期待无效输入抛异常（`GetAgentSelection(null)` 例外）。
4. 不 `BumpVersion`、不在渲染期读活模型、不为选中改工作流上下文；工具集保持固定（只读 `GetAgentSelection` 已注册）—— 见 §二·8。
5. 自检：`scope.BuildDynamicInstructions()` 出现 `## Current Node Selection`；`BuildDynamicTools()` 前后同名同数；删除或重父后该 `RuntimeId` 自动消失、其余节点顺序不变。

**Demo 侧接线**（共享桥 `Examples/Workflow/Common/Lib/ViewModels/Workflow/AgentSelection.cs`、各家 Ctrl+左键入口与卡片视觉）见 `architecture.md` §八点五。

### G. 用资源文件写 Agent 说明

1. 在项目里放 `*.agentcontext.xml`。包 targets 与 `Src` / `Examples` 的 `Directory.Build.targets` 已按后缀自动收成 `AdditionalFiles`；显式再写一条也无妨（生成器按路径去重）。
2. 类型写 `<Type name="Namespace.Type">`，成员写 `<Member name="...">`。类型名两种写法都认（`A.B.C` 与 `A.B+C`）；成员名同时比对目录名与源码名（`SaveCommand`/`Save`、`Payload`/`_payload`）。
3. 每种语言一段 `<Text language="Chinese">…</Text>`；省略 `language` 为 English，值只认 `AgentLanguages` 成员名。
4. 资源与特性并存时文字**追加**，特性在前；搬完把原特性删掉。
5. 自检：`VELOX_AI_TREE003` / `004` 是类型/成员名没对上，`005` 是语言名写错，`002` 是 XML 本身坏了或 `permission` 非法，`006` 是元素/属性名写错。

---

## 四、联动清单

下表每行都是一处必须同步改的地方。漏掉通常**不报错**，而是静默少一个能力。

### 4.1 加一个 `AgentLanguages` 值

| # | 位置 | 漏了会怎样 |
|---|---|---|
| 1 | `AgentLanguages.cs` 的 `AgentLanguages` 加枚举值（取未占用的值；`Chinese` 与 `ChineseSimplified` 同为 1） | —— |
| 2 | `AgentLanguagesExtensions.ToLanguageCode` 的 switch | 该语言调 `ToLanguageCode()` **抛** `ArgumentOutOfRangeException` |
| 3 | `AgentLanguagesExtensions.GetDisplayName` 的 switch | 同上，提示词渲染时抛 |
| 4 | `LanguageCodeMap` | `TryParseLanguageCode` 永远认不出该语言，**静默返回 false** |
| 5 | 每个作者的 `[AgentContext]` 与 `*.agentcontext.xml` | 该语言下这个成员的说明**退回英文**（只有连英文都没写时才是空数组） |

### 4.2 加一个 `[AgentContext]` 的读取点（新助手 / 新发现器）

**转调 `AgentTextSelection.Select(...)` 即可** —— 语言与回退规则只在那一个方法里。两条取值入口是 `AIContextMembers.DescriptionsFor(node, language)`（各助手用）与 `AgentContextReader`（`Type`/`MemberInfo` 用），都只是转调。在助手内部再写一次 `Where(a => a.Language == language)` 会静默地不回退。

### 4.3 给发现器加一个字段（例如 `AgentCommandDescriptor` 上再挂一个属性）

| # | 位置 | 漏了会怎样 |
|---|---|---|
| 1 | `AgentCommandDescriptor.cs` + `AgentCommandDiscoverer.DiscoverCommands` 里的填充 | 描述符上多出来的字段**必须有一个数据来源**：目录里没有的事实，得先加生成器（`AIContextFlags` 或 `AIContextRefKind`），Core 这边才有东西可读 |
| 2 | 消费方的工具输出 `.../Agent/AgentObjectToolkit.cs` 的 `ListCommands` / `.../Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Main.cs` 的对应 JSON 对象 | Core 加了字段，工具输出里**不会自动出现** |

### 4.4 加一个 `SlotSelectors` 的消费者

只有消费方要动（`.../Agent/Workflow/Functions/Toolkit/WorkflowAgentToolkit.Slots.cs` 的展示与校验、`.../WorkflowAgentToolkit.Helpers.cs` 的 `IsEnumTypeAllowed`，`.../Agent/Workflow/Functions/Patching/WorkflowPropertyPatchPolicy.cs` 的 `RejectProperty` 拒绝）。**Core 一行都不用改**。

### 4.5 加一个事件负载字段

`AgentConfirmationEventArgs` / `AgentSelectionEventArgs` / `AgentToolCallEventArgs` 是纯 DTO，Core 里**没有任何生产者** —— 全是消费方 `new` 出来的（`.../Agent/Workflow/Scope/WorkflowAgentScope.InteractionAndPermissions.cs` 的 `SetSelectionHandler` / `SetConfirmationHandler` / `ResolveConfirmationAsync` / `RaiseToolCalledAsync`；`.../Agent/AgentObjectToolkit.cs` 的 `RecordExecuted`（由 `CountingStage` 触发））。加字段要同步：各 demo 的对话框实现 + 消费方 handler 的包装层。

### 4.6 本模块**不需要**联动的东西

- **Release 构建默认用 NuGet 上的 `VeloxDev.Core.Generator` 包**（`Condition="'$(Configuration)' != 'Debug'"`），Debug 才跑本地生成器；`VeloxDevLocalCore=true` 时 Release 也改走工作树项目引用（`Src/Directory.Build.targets` / `Examples/Directory.Build.targets` 的 PackageReference → ProjectReference 替换）。生成器改动而包没重发时，默认 Release 下目录仍是旧形状。
- **没有平台适配器**：加一家 GUI 不需要在本模块改任何一行；交互 UI 归各 demo。
- **没有序列化契约**：`AgentLanguages` 是 `byte` 枚举，没有任何地方对它做自定义序列化；跨进程传的是它自己的值。
- **运行期的线程池 / 2PC / 组件集快照不是 Agent 工具面**：它们由宿主在 `WorkflowEngine.RunAsync`、run scope 与 `WorkflowSnapshotEx` 上使用；Agent 工具只读计划/引擎图与执行日志。给工具面加这些能力要新开工具，不是改既有工具。

**反过来，有一处必须联动、而且它不在本模块：生成器。** `Src/Generators/VeloxDev.Core.Generator/AIContextTree.cs` 往每个程序集里加一个只读的上下文分片与一组访问器（见 `architecture.md` §七），各助手全部读它。**「哪些成员进 Agent 面」「命令叫什么」「说明与参数类型从哪来」这些问题要改生成器，改 Core 的助手改不动它们**；改助手的拒绝文案/错误形状只动 Core。两条交叉线：命名规则抽在生成器的 `Base/AIContextNaming.cs`（`MVVMFieldAnalizer` 与 `CommandWriter` 都转调它），成员遍历抽在 Core 的 `AIContextDirectory.MembersAcross`（渲染器与各助手都转调它）。

---

## 五、死扩展点与零调用者

以下成员在 `Src/` 与 `Examples/` 里只有测试调用，或连测试都没有：

| 成员 | 位置 | 说明 |
|---|---|---|
| `AgentPropertyAccessor.CopyScalarProperties` | `AgentPropertyAccessor.cs` | 零生产调用者（转调访问器的 `CopyScalarFrom`）；属性补丁走 `AgentPropertyPatcher` |
| `IAIContextAccessor.CopyScalarFrom` | 生成代码里，每个访问器一份 | 调用者只有上面的零调用者包装 |
| `IAIContextAccessor.TryExecuteCommand` | 生成代码里，每个访问器一份 | 零生产调用者（仅 `AIContextTreeTests` 直接调）；Core 执行命令走 `AgentCommandExecutor` 的 `FindAccessor` + `TryGet` + `ExecuteAndWaitAsync`/`Execute` |
| `AgentCommandDiscoverer.Execute` / `CanExecuteCommand` | `AgentCommandDiscoverer.cs` | 生产工具走 `AgentCommandExecutor` 或 `DiscoverCommands` 的 `CanExecute`；这两个同步入口只有测试调用 |
| `AgentContextReader.HasAgentContext` | `AgentContextReader.cs` | 零非测试调用者 |
| `AgentLanguagesExtensions.ParseLanguageCode` | `AgentLanguages.cs` | **零调用者**（连测试都没有；测试用的是 `TryParseLanguageCode`）。`ToLanguageCode`/`GetDisplayName` 相反，消费方在用（`WorkflowAgentScope.Envelope.cs` 的 `GetDisplayName()` / `ToLanguageCode()`） |
| `IAgentConfirmationNotifier` / `IAgentSelectionNotifier` | `AgentConfirmationEventArgs.cs`、`AgentSelectionEventArgs.cs` | **全仓零实现者，已标 `[Obsolete]`**（保留仅为源码兼容）。`IAgent*Notifier` 里只有 `IAgentToolCallNotifier` 被实现了（`.../Agent/AgentObjectToolkit.cs`、`.../Agent/Workflow/Scope/WorkflowAgentScope.Main.cs`）。确认/选择的实际通路是 `SetConfirmationHandler` / `SetSelectionHandler` 的 `Func<..., Task>` / `IAgent*Handler` 重载 |

有非测试调用者的替身入口是 `AgentCommandDiscoverer.FindBackingCommand`，调用者是 `.../Agent/Workflow/Functions/Patching/WorkflowPropertyPatchPolicy.cs` 的 `RejectProperty`。
