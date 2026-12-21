# VeloxDev.Extensions.Agent — Skills 子系统

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Skills/`。库不携带内置技能语料；技能全部来自宿主（磁盘根目录、显式 `ISkillSource` 或 graph scope 注册的 `ISkillSource`）。

---

## 一、提示形状由**来源种类**决定，不是由配置决定

| 来源 | `Kind` | 怎么进提示 |
|---|---|---|
| 宿主提供的嵌入式来源 | `SkillSourceKind.Embedded` | **正文全文注入**，按名字序拼接（`SkillScope.BuildEmbeddedBlock`） |
| 文件系统 | `SkillSourceKind.File`（`FileSkillSource.Kind`） | **只做广告**：名字 + 描述，包在 `<available_skills>` 的 Agent Skills 约定块里（`SkillScope.BuildAdvertisement`），正文要模型自己用 `load_skill` 取 |

两者**可以同时存在**，`SkillAgentContextProvider.BuildInstructions` 把两个块依次拼起来；**两个都空时返回 `null`**。`ProvideProgressiveContextPrompt()` 只输出工作流架构法则，不包含任何技能正文，因此技能 provider 是技能文本的唯一来源。

---

## 二、缓存与版本

- `SkillScope.Version` 在**发现集合**或**任一启用标志**变化时自增。
- `PromptLanguage` 是**独立维度**：`Config.PromptLanguage` 变化也自增 `Version`，provider 仍按 **`(Version, Language)` 元组**缓存。
- `SkillAgentContextProvider` 的 `_stateKeys` 用 **`scope.InstanceId`**（每个 scope 一个 `Guid`，`SkillScope.InstanceId`）而不是像工作流那样用 `StateDiscriminator`。理由：一个 agent 上挂两个 scope 是正常布置，框架在**两个 provider 共用 state key** 时会抛。
- `Refresh()` **是宿主动作，不是每轮动作** —— `SkillScope.Refresh` 的注释明说：它总是自增 `Version`，在 prompt provider 里每轮调它会直接废掉缓存。

**provider 每次渲染会把 `_toolkit.Language` 重新赋成 `scope.PromptLanguage`**（`SkillAgentContextProvider.BuildContext` 里给 `_toolkit.Language` 赋值那一行）。

---

## 三、发现与归属

`SkillScope.Refresh()` 的规则：

1. 某个 source 的 `Discover()` 抛异常 ⇒ **不能拖垮其它 source**。它变成一个名字叫 `{Kind}-source` 的**错误描述符**（`Refresh` 里构造错误描述符那段）—— 它**没有 `Description`**，所以在 UI 上只会显示成一条错误行。
2. **同名归属**：第一个声明某名字的 source 拥有它；**同一个 source 的多个同名描述符全部保留**（`Refresh` 里同名归属那段）—— 那是同一个技能的多条描述符。
3. `Apply(found, owners)` 重建状态，同时**按名字保留启用标志**。

`SkillScope.SetEnabled` 的非显然细节：

- **查找发生在编组块内部**（`SetEnabled` 的 `RunOnUI` 块），因为 `Find` 走的是绑定集合 —— 宿主从后台线程切开关时不能在那里读它。
- 名字不存在 ⇒ 返回 `false`，**并且不会凭空加一条**。
- 值没变 ⇒ 返回 `true` 但**不自增 `Version`**。
- 对比 `Name` 的比较是 `OrdinalIgnoreCase`（`_owningSource`/`owners` 都是）。

---

## 四、内置 source

只有 **`FileSkillSource`**（`FileSkillSource.cs`）：

- 只认两种布局：`<root>/SKILL.md`（单技能根）与 `<root>/<name>/SKILL.md`（`SkillFileName`）。**不做递归** —— 只有一层。
- 可读资源的扩展名白名单（`ResourceExtensions`）：`.md .json .yaml .yml .csv .xml .txt`。
- 文件夹名与 frontmatter 名不一致 ⇒ **报错**，但**单技能根布局下不报**（根目录没有名字可比）。
- `ReadResource` 有**路径穿越围堵**：解析后的路径必须仍在技能目录内。

**`SkillFrontmatter`**（`internal`）—— 手写的**行导向**读取器，**不引 YAML 依赖**（理由：netstandard2.0 目标）。限额：`MaxNameLength = 64`、`MaxDescriptionLength = 1024`（`SkillFrontmatter.MaxNameLength` / `MaxDescriptionLength`）；kebab-case 正则 `^[a-z0-9]([a-z0-9]*-[a-z0-9])*[a-z0-9]*$`；去 BOM。**这些限额与正则和 Agent Framework 自带的文件技能源保持一致** —— 改之前先确认对方是不是也改了。

---

## 五、技能工具

`SkillAgentToolkit.ToolNames` = `["ListSkills","load_skill","UnloadSkill","read_skill_resource"]`。

- 工具名故意用 Agent Skills 约定的 `load_skill` / `read_skill_resource`（下划线而非 Pascal），其余是 Pascal。
- **工具元数据来自 `SkillAgentToolkit.BuildRegistrations()`**：`ListSkills` / `read_skill_resource` 为 `RequiredPermissions = Observe`，`load_skill` / `UnloadSkill` 为 `Configure`；四者均 `BudgetBucket = Read`、`Source = Skill`。组合进工作流 scope 时由 `WorkflowAgentScope.BuildToolRegistry` 收录并拒绝重名；独立 `SkillScope` provider 在 `contributeTools = true` 时自带同一组描述符。
- `CreateTools()` 不包装，`CreateTools(ToolPipeline, AgentPipeline?)` 经 `AgentToolRegistry.SelectTools` 包装。独立 provider 用后者贡献工具；组合时 provider 传 `contributeTools: false`，由工作流 provider 统一包装。

---

## 六、扩展点

**宿主加一个嵌入式技能**

1. 实现 `ISkillSource` 并把 `Kind` 设为 `SkillSourceKind.Embedded`。
2. `new SkillScope().SetSource(src)`；或注册到 graph scope 的 `ISkillSource`，再在 `WorkflowAgentScope` 上调用 `SetSkills()` / `SetSkills(...)`。
3. 想验证：`SkillScope.BuildEmbeddedBlock(language)` 里应出现该名字。

**加一个外部 source**

1. 实现 `ISkillSource`（`Agent/Skills/ISkillSource.cs`）：`Kind` / `Discover()` / `ReadBody()` / `ReadResource()`。
2. `new SkillScope().SetSource(src)` 或 `WorkflowAgentScope.SetSkills(SkillScope)`（`WorkflowAgentScope`）。
3. **`Discover()` 必须无副作用、且绝不能返回技能正文** —— 正文只在 `ReadBody` 里给（这样广告模式才可能只发名字）。
4. 名字冲突时你会**输给先注册的 source**；同一 source 返回多个同名 `SkillDescriptor` 时全部保留（各带 `Language`）。

**捷径（能编译，但是错的）**

| 捷径 | 为什么错 |
|---|---|
| 把文件技能写成「直接返回全文的 source」 | 会让文件技能也全文注入，绕过了 ad 模式与 `load_skill`；`BuildAdvertisement` 只读 `SkillDescriptor.Name/Description`（`BuildAdvertisement`），你的正文永远到不了提示 |
| 在 prompt provider 里调 `Refresh()` | 每轮自增 `Version`，缓存彻底失效（`SkillScope.Refresh` 的注释） |
| 在 `SetEnabled` 之外直接改 `Status.Skills[i].IsEnabled` | `Version` 不自增 ⇒ provider 不重渲染。注意 `SkillMemberViewModel`（Dashboard）就是**故意**不直写这个属性的，见 `dashboard.md` |
| 用 `ConfigureAwait(false)` / 线程池线程切开关 | `Find` 读的是 `ObservableCollection`；`SetEnabled` 的查找被刻意放在编组块里（`SetEnabled` 的 `RunOnUI` 块） |
| 改 `SkillAgentToolkit.ToolNames` 而不改 `BuildRegistrations()` | 工具名与描述符不一致会让 `AgentToolRegistry` 构造失败 |

---

## 七、死面

本目录**没有零调用者的成员**。`SkillAgentToolkit.ToolNames` 仍是四把技能工具名的唯一列表，`SubAgentScope.TrySpawn` 与授权逻辑会读它；分类和预算则来自 `BuildRegistrations()` 的描述符。
