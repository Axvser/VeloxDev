# AGENTS.md

本文件是仓库规范的**索引头**。

规范正文不在本文件 —— 在 [`memory/`](memory/)。本文件只回答三件事：**遇到什么情况读哪一份**、**模块记忆放在哪**、**新增规范时放在哪**。

---

## 两个目录的分工

| 目录 | 谁维护 | 是什么 |
|---|---|---|
| [`memory/specifications/`](memory/specifications/) | 用户口述，agent 落笔 | **规范手册**。约束 agent 怎么做事。效力来自用户认可，agent **不自行新增或改动** |
| [`memory/modules/`](memory/modules/) | **agent 自主维护** | **模块记忆**。记录代码是怎么回事、改它该走哪条路。见索引表「模块记忆维护」一行 |

---

## 子仓库与并行改动

`SubRepos/` 下是两个**独立 git 仓库**。开发统一在 VeloxDev 体内统筹：主仓的规范（`AGENTS.md`、`memory/specifications/`、`skills/` 的密度要求、提交与版本规范）直接适用于 `SubRepos/<名>/` 下的改动，**不向子仓库复制这些规范**；子仓库只维护自己的 `memory/` 与 `skills/`（如有），同样受记忆密度约束。改动在哪个子仓库发生，就在那个仓库提交，父仓库只更新指针。主仓只在下面保留简短索引。

| 子仓库 | 路径 | 上游 | 内容 |
|---|---|---|---|
| Easel | [`SubRepos/Easel/`](SubRepos/Easel/) | <https://github.com/Axvser/Easel> | Easel XAML 运行时 |
| AvalonMarkdown | [`SubRepos/AvalonMarkdown/`](SubRepos/AvalonMarkdown/) | <https://github.com/Axvser/AvalonMarkdown> | Avalonia 的 Markdown 预览控件 |

子仓库的模块记忆在 `SubRepos/<名>/memory/modules/`；父仓只保留这张索引与集成指针，不复制细节。

**代码修改一律走差分模式**：在仓库外的差分副本里改，主工作树只在合并时持 `main` 锁写入。多个会话/子代理用 `DevTools/coord.py` 按模块加锁；差分副本用同一工具登记与回收（库在 `.veloxdev/coord.db`，本机临时状态）。开始任务、派发子代理、合并、回收副本、运行 `dotnet new` 安装/卸载或 NuGet 发布之前，读[差分模式与跨会话锁](memory/specifications/parallel-workflow-specifications.md)。

---

## 索引

| 规范 | 手册 | 什么时候必须读 |
|---|---|---|
| 代码注释风格 | [memory/specifications/code-comment-specifications.md](memory/specifications/code-comment-specifications.md) | 新增、修改或评审 `Src/` 下任何 `.cs` 成员 / 函数体 / `.xaml` `.axaml` `.razor` 标记注释之前 |
| 代码文件与目录 | [memory/specifications/code-file-specifications.md](memory/specifications/code-file-specifications.md) | 新增、拆分或移动任何 `.cs` 源文件之前；决定一个类型放到哪个文件/目录之前 |
| 提交信息 | [memory/specifications/commit-message-specifications.md](memory/specifications/commit-message-specifications.md) | **每次 `git commit` 之前** —— 首行是 `[类型][模块] 英文标题`，body 是 `[what]`/`[why]`/`[how]` 三段中文；不合规就是不合规，不要凭习惯写 |
| Skills 维护 | [memory/specifications/skill-maintenance-specifications.md](memory/specifications/skill-maintenance-specifications.md) | 修改 `skills/` 下任何文件之前；新增 / 删除 / 改名一个技能之前；**每次 `git push` 之前** —— `skills/**` 改动单独成一笔 `[doc][skills]`；同批有版本提交时它紧邻版本之前，否则它是待推送范围的最后一笔，`verify_pushes.py` 的 skill gate 必须通过 |
| 模块记忆维护 | [memory/specifications/memory-maintenance-specifications.md](memory/specifications/memory-maintenance-specifications.md) | **每次任务收尾时** —— 把这一轮学到的东西落进对应模块；以及开始任务、需要先理解某个模块之前；**每次 `git push` 之前** —— 运行 `python DevTools/verify_pushes.py`（父仓库与 `SubRepos/` 下各子仓库），记忆部分报错或待复核项不合规时改完并 amend / autosquash 进原修改提交，重跑通过再推送 |
| 非适配器项目的注释不得携带平台知识 | [memory/specifications/platform-neutral-comment-specifications.md](memory/specifications/platform-neutral-comment-specifications.md) | 新增或修改非适配器项目（`Src/Core/` / `Src/Generators/` / `Src/Extensions/` / `Src/Cli/` / `Examples/Workflow/Common/Lib/`）下任何源码或标记注释之前 —— 注释只写平台无关的契约，不写具体平台如何实现或有何特例 |
| 测试用例记忆与查询 | [memory/specifications/test-case-specifications.md](memory/specifications/test-case-specifications.md) | 新增、修改、改名或删除 `Src/Test/` 下任何测试之前；读写测试模块记忆之前；按测试类别或符号查询测试用例之前 |
| 记忆写作密度 | [memory/specifications/memory-density-specifications.md](memory/specifications/memory-density-specifications.md) | **写或改 `memory/` 下任何文字之前** —— 赘叙类型（因果解释 / 历史叙述 / 副本 / 同义反复 / 说教铺垫 / 修辞强化 / 计数播报 / 跨文件重复 / 过期断言 / 未来推测 / 维护建议）；如无必要，宁缺毋滥 |
| 可撤销性标准 | [memory/specifications/undo-specifications.md](memory/specifications/undo-specifications.md) | 新增或修改会改工作流模型的操作（Core / 适配器 / 模板 / demo / Agent 工具）之前；修改 `StandardSubmit` / `StandardUndo` / `StandardRedo` 或任何 `ActionPair` 之前；实现指针手势、布局求解或通道修改之前 |
| 组选、Escape 与越界管道标准 | [memory/specifications/selection-specifications.md](memory/specifications/selection-specifications.md) | 新增或修改节点/连线选择、Agent 注意力聚焦、Escape 预设、菜单/手势取消、组选越界、自动扩展画布/自动滚动之前；向 TS 暴露选择/输入/溢出通道之前 |
| .NET Item Template | [memory/specifications/item-template-specifications.md](memory/specifications/item-template-specifications.md) | 改动 `Src/Templates/` 下任何文件之前；判断「这处改动该落在模板还是 demo」之前；新增 / 改名 / 删除一个模板项之前 |
| 功能落层（Core / 适配器 / 模板 / demo） | [memory/specifications/layer-ownership-specifications.md](memory/specifications/layer-ownership-specifications.md) | 判断一段连线或视图的功能该落在 Core / 适配器 / item template / demo 哪一层之前；给连线做**外观**（高亮、选中、主题、流光）之前 |
| 输入家族类型的别名 | [memory/specifications/input-alias-specifications.md](memory/specifications/input-alias-specifications.md) | 在 `Src/Adapters/`、`Src/Templates/`、`Examples/` 下写出输入家族那 15 个类型（`IInputEvents` / `InputRelay` / `InputKey` / `InputModifiers` / `MouseButton` / `Pointer*EventArgs` / `Key*EventArgs`，清单见手册 §二）中的**任何一个**之前 |
| 工作区临时目录与清理 | [memory/specifications/workspace-cleanup-specifications.md](memory/specifications/workspace-cleanup-specifications.md) | 创建任何本地临时目录之前；**每次 `git commit` 之前** —— 用 `DevTools/coord.py temp add/list/check/clean` 登记、查询、校验与清理；运行 `pwsh DevTools/clean_workspace.ps1 -Check`，未忽略的登记目录或跟踪的构建产物会让检查失败 |
| 差分模式与跨会话锁 | [memory/specifications/parallel-workflow-specifications.md](memory/specifications/parallel-workflow-specifications.md) | 修改 `Src/`、`Src/Templates/`、`Examples/` 或 `SubRepos/` 下子仓库代码之前；创建差分副本、登记或回收副本、合并回主树、提交子仓库指针之前；派发子代理之前；运行 `dotnet new` 安装/卸载、NuGet 发布或其它机器级写操作之前 |
| 版本管理 | [memory/specifications/version-management-specifications.md](memory/specifications/version-management-specifications.md) | **决定或提交一个新版本号时** —— 改任何包 csproj 的 `<Version>` 之前；判断这一轮改动该提 `x1` / `x2` / `x3` 哪一位之前；判断 Core / 生成器提升时哪些包必须同步、模板要不要动之前；**提交版本号变更之前**（必须独立成一笔、首行用 `[version][repo]`，body 列出包名 / 原版本 / 提升后的版本 / 修改简述）；**每次 `git push` 之前** —— 运行 `python DevTools/verify_pushes.py`（父仓库与 `SubRepos/` 下各子仓库），发现版本改动未用 `[version]`、版本提交混入非 csproj 文件或不在待推送范围最后一笔时，先 `--fix` 或 rebase 修正再推送。破坏性提 `x1`、功能增量提 `x2`、优化修复提 `x3`（一轮命中多位时只取最高一档、低位归零）；7 个适配器与 CLI 独立：`x1` 跟 Core，`x2` 只看自身功能；适配器 `x3` 只算适配层自己的非破坏性变更（Core / Extension 依赖版本变化不算），CLI 的 `x3` 还包括 Core / Extension 依赖版本变更。**为适配更高 Core 而发版时，适配器与 CLI 的 `x1` / `x2` 对齐 Core**；`VeloxDev.Core.WebAssembly` 是 Core 卫星包，版本号与 Core 相同、同轮提升与发布 |

---

## 模块记忆在哪

`memory/modules/<模块名>/`，每个模块至少一份 `architecture.md`（服务于快速理解代码）与一份 `extension.md`（服务于走对扩展路径）。代码位于 `Src/Test/` 下的测试模块例外：只放一份 `test-cases.md` 测试用例表，见[测试用例记忆规范](memory/specifications/test-case-specifications.md)。

**找模块直接 `ls memory/modules/`** —— 模块名原样沿用 `Src/` 里的目录名或项目名，不需要索引。**不要新增模块索引文件**：那只会多一处会过期的地方。

---

## 怎么用

1. **先读手册，再动代码。** 上表命中时，读整份手册 —— 不要凭记忆套用别处的习惯。
2. **手册是唯一事实源。** 上表的一句话摘要与手册正文冲突时，以手册为准；摘要只用来决定要不要点进去。
3. **改动落在你碰过的行上。** 手册里若有「现状与规范不一致」的小节，它约束的是**你正在编辑的行**，不是整个文件，更不是整个仓库 —— 不要顺手做全仓回归。
4. **收尾时写记忆。** 任务做完，按 [模块记忆维护](memory/specifications/memory-maintenance-specifications.md) 把这一轮的知识落进 `memory/modules/` —— 落笔前先跑一次 `git log` 看这个模块最近怎么改的：提交信息里已经有 `[what]` / `[why]` / `[how]`，记忆要写的是它**装不下**的（当下的代码事实、扩展路径、半年后还成立的坑）。这是本职，不是额外工作。提交前用对应手册的自查清单过一遍。
5. **记忆要核，不要信。** 记忆为真，是**写它的时候**为真。按记忆里提到的文件名 / 方法名去核代码，核不到就说明它过期了。

---

## 怎么新增一份规范

规范由用户口述，agent 落笔 —— agent 不自行发明规范。

1. 在 `memory/specifications/` 下新建文件，文件名用小写连字符，以 `specifications` 结尾（如 `code-comment-specifications.md`）。
2. 在索引表里加一行：**规范名** + 相对链接 + **「什么时候必须读」**。
3. 触发时机必须写成 agent 自己能判断的条件（「动 `.cs` 成员之前」），而不是口号（「保持代码整洁」）—— 这一行要在**不打开手册**的前提下就能决定该不该打开手册。