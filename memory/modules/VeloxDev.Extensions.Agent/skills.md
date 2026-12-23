# VeloxDev.Extensions.Agent — Skills 子系统

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/Skills/`。库不携带内置技能语料；技能全部来自宿主（磁盘根目录、显式 `ISkillSource` 或 graph scope 注册的 `ISkillSource`）。

---

## 一、提示形状由来源种类决定

| 来源 | `Kind` | 怎么进提示 |
|---|---|---|
| 宿主提供的嵌入式来源 | `SkillSourceKind.Embedded` | 正文全文注入，按名字序拼接（`SkillScope.BuildEmbeddedBlock`） |
| 文件系统 | `SkillSourceKind.File`（`FileSkillSource.Kind`） | 只做广告：名字 + 描述，包在 `<available_skills>` 的 Agent Skills 约定块里（`SkillScope.BuildAdvertisement`），正文由模型用 `load_skill` 取 |

两者可同时存在，`SkillAgentContextProvider.BuildInstructions` 依次拼接；两者都空时返回 `null`。`ProvideProgressiveContextPrompt()` 只输出工作流架构法则，不包含技能正文，技能文本只由技能 provider 提供。

---

## 二、缓存与版本

- `SkillScope.Version` 在发现集合或任一启用标志变化时自增。
- `PromptLanguage` 是独立维度：`SetPromptLanguage` 变化也自增 `Version`；provider 按 `(Version, Language)` 元组缓存，并在渲染时把 `_toolkit.Language` 赋成 `scope.PromptLanguage`。
- `SkillAgentContextProvider` 的 `_stateKeys` 用 `scope.InstanceId`（每 scope 一个 `Guid`），不用工作流那种 `StateDiscriminator`：一个 agent 上挂两个 scope 是正常布置，框架在两个 provider 共用 state key 时抛。
- `Refresh()` 是宿主动作，不是每轮动作：它总是自增 `Version`，在 prompt provider 里每轮调会废掉缓存；宿主在技能根内容可能变化时调用。

---

## 三、发现与归属

`SkillScope.Refresh()`：

1. 某个 source 的 `Discover()` 抛异常不拖垮其它 source；它变成名字为 `{Kind}-source` 的错误描述符（没有 `Description`，UI 显示成错误行）。
2. 同名归属：第一个声明某名字的 source 拥有它；同一个 source 的多个同名描述符全部保留（同一技能的多语言变体）。
3. `Apply(found, owners)` 重建状态，并按名字保留启用标志。

`SkillScope.SetEnabled`：

- 查找在编组块内（`RunOnUI` 块），`Find` 读绑定集合，宿主从后台线程切开关时不能在那里读。
- 名字不存在 ⇒ 返回 `false`，不凭空加行。
- 值没变 ⇒ 返回 `true`，不自增 `Version`。
- 名字比较是 `OrdinalIgnoreCase`（`_owningSource` / `owners`）。

---

## 四、内置 source 与 frontmatter

**`FileSkillSource`**（`FileSkillSource.cs`）：

- 只认两种布局：`<root>/SKILL.md`（单技能根）与 `<root>/<name>/SKILL.md`（`SkillFileName`）。不递归，只有一层。
- 可读资源扩展名白名单（`ResourceExtensions`）：`.md .json .yaml .yml .csv .xml .txt`。
- 文件夹名与 frontmatter 名不一致 ⇒ 报错；单技能根布局下不报（根目录没有名字可比）。
- `ReadResource` 经 `WorkflowFileSandbox.Resolve` 做路径穿越围堵。

**`SkillFrontmatter`**（`internal`）：行导向读取器，不引 YAML 依赖。限额：`MaxNameLength = 64`、`MaxDescriptionLength = 1024`；kebab-case 正则 `^[a-z0-9]([a-z0-9]*-[a-z0-9])*[a-z0-9]*$`；去 BOM；只提取 `name` / `description`。这些限额与正则和 Agent Framework 自带文件技能源保持一致。

---

## 五、技能工具与调用面

`SkillAgentToolkit.ToolNames` = `["ListSkills", "load_skill", "UnloadSkill", "read_skill_resource"]`。

- 工具名采用 Agent Skills 约定的 `load_skill` / `read_skill_resource`（下划线），其余 Pascal。
- 元数据来自 `SkillAgentToolkit.BuildRegistrations()`：`ListSkills` / `read_skill_resource` 为 `Observe`，`load_skill` / `UnloadSkill` 为 `Configure`；四者均 `BudgetBucket.Read`、`Source = Skill`。组合进工作流 scope 时由 `WorkflowAgentScope.BuildToolRegistry` 收录并拒绝重名；独立 `SkillScope` provider 在 `contributeTools = true` 时贡献同一组描述符。
- `CreateTools()` 不包装；`CreateTools(ToolPipeline, AgentPipeline?)` 经 `AgentToolRegistry.SelectTools` 包装。独立 provider 用后者；组合时 provider 传 `contributeTools: false`，由工作流 provider 统一包装。
- `SkillAgentToolkit.ToolNames` 被 `SubAgentScope.TrySpawn` 的授权/关停逻辑读取。
- `SkillAgentToolkit.Language` 保留为源兼容属性；技能正文的语言由 `scope.PromptLanguage` 决定（`LoadSkill` / `ReadSkillResource` 仍传 `Language` 字段，组合与独立 provider 都把它同步成 scope 语言）。

---

## 六、扩展点

**宿主加一个嵌入式技能**

1. 实现 `ISkillSource` 并把 `Kind` 设为 `SkillSourceKind.Embedded`。
2. `new SkillScope().SetSource(src)`；或注册到 graph scope 的 `ISkillSource`，在 `WorkflowAgentScope` 上调 `SetSkills()` / `SetSkills(...)`。
3. 验证：`SkillScope.BuildEmbeddedBlock(language)` 应出现该名字。

**加一个外部 source**

1. 实现 `ISkillSource`（`Agent/Skills/ISkillSource.cs`）：`Kind` / `Discover()` / `ReadBody()` / `ReadResource()`。
2. `new SkillScope().SetSource(src)` 或 `WorkflowAgentScope.SetSkills(SkillScope)`。
3. `Discover()` 必须无副作用、不返回技能正文——正文只在 `ReadBody` 给，广告模式才能只发名字。
4. 名字冲突时输给先注册的 source；同一 source 返回的多个同名 `SkillDescriptor` 全部保留（各带 `Language`）。

**捷径（能编译，但是错的）**

| 捷径 | 后果 |
|---|---|
| 把文件技能写成直接返回全文的 source | 文件技能走广告模式，`BuildAdvertisement` 只读 `SkillDescriptor.Name/Description`；正文不进提示。全文注入须显式用 `SkillSourceKind.Embedded` |
| 在 prompt provider 里调 `Refresh()` | 每轮自增 `Version`，缓存失效（`SkillScope.Refresh` 注释） |
| 在 `SetEnabled` 之外直接改 `Status.Skills[i].IsEnabled` | `Version` 不自增，provider 不重渲染；`SkillMemberViewModel`（Dashboard）因此经 `SetFromScope` / `ApplyToScope` 走 scope，见 `dashboard.md` |
| 用 `ConfigureAwait(false)` / 线程池线程切开关 | `Find` 读 `ObservableCollection`；`SetEnabled` 的查找在 `RunOnUI` 块里 |
| 改 `SkillAgentToolkit.ToolNames` 而不改 `BuildRegistrations()` | 工具名与描述符不一致，`AgentToolRegistry` 构造失败 |
