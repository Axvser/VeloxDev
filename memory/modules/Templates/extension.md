# Templates — 扩展

> 服务于"改模板要走什么路"。**契约本身**（七个视图角色、附着属性、注册位置、`Viewport` 谁写、渲染就绪门、
> 滚轮方向、缩放提交顺序）在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3。
> 人面向的"怎么用这些模板"在 `skills/veloxdev-create-workflow/references/practices/templates.md`。
> 路径约定同 `architecture.md`：相对 `Src/Templates/`；引用 Core、适配器、demo、skill 时写全路径。

---

## 一、模板内容没有生成器，也没有脚本

| 探针 | 结果 |
|---|---|
| `Src/Generators/VeloxDev.Core.Generator` 里搜 `Templates` | 零命中 |
| 脚本里的 `Src/Templates/` 引用 | `Src/Test/Harness/verify-workflow-item-templates-all.ps1` 与 `.github/workflows/publish.yml` 的打包清单；其余脚本零命中 |
| `Src/Templates/` 下的 `.sln` / 测试 | 无；只有一份 `Src/Templates/README.md`（随包发布） |

全部条目靠手写维护。

会自动跟上的只有 `template.json` 的**文本替换**（`replaces`），且只在生成那一刻生效：
把 `TemplateClass` / `TemplateNamespace` / `TemplateSlotColor` 这类 token 换成用户传的值。
加一个新 symbol 要两件事一起做：在 `symbols` 里加带 `replaces` 的条目，**并且**在模板文件里把对应字面量写成那个 token；
同时在条目目录的 `.template.config/dotnetcli.host.json` 的 `symbolInfo` 里给它 `longName` / `shortName`
（例：`Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-node-view/.template.config/dotnetcli.host.json`）。
只加 `symbols` 不写 token 就是 `architecture.md` §7.1 那批空转参数之一。

加**条件内容**时，按文件类型写指令：`.xaml` / `.axaml` 用 `<!--#if (symbol) -->`，
`.razor` 用 `@*#if (symbol)*@`，`.cs` 用 `#if (symbol)`（见 `architecture.md` §7.2）。
默认值必须让生成结果与镜像逐字一致；非默认组合要单独生成一次并编译。

**改动怎么验证**：模板项目不编译 C#（`EnableDefaultCompileItems=false` + `IncludeBuildOutput=false`），
生成的代码编译不过不会被任何构建发现。

**七家共用一条自动化**：入口 `Src/Test/Harness/verify-workflow-item-templates-all.ps1`
（`-Platform <name…>` 默认七家全跑，另有 `-Strict`、`-KeepProbe`）；
`verify-workflow-item-templates.ps1` / `verify-jalium-item-templates.ps1` 分别转发到 `-Platform WinForms` / `-Platform Jalium`。
对每家它证明：七个 CLI 短名能解析、没有任何 `replaces` 占位符漏进生成文件、`primaryOutputs` 完整、
七个生成文件能对着适配器一起编译、模板文本 == `Examples/Workflow/<GUI> Trimmed` 的镜像
（豁免 harness 列出的机械改动：命名空间、兄弟改名、颜色写法、注释/空白/换行、HUD 与头注释，
以及 Avalonia node/link 的 `x:DataType` 对 `x:CompileBindings=False`）。
它证明不了运行期行为，也分不出颜色对不对（错的颜色照样编译）。

占位符守卫能抓到 pack 的真缺陷：`workflow-link-view` 模板引用了 `TemplateLinkColor`；
该条 `template.json` 的 `linkColor` 声明 `"replaces": "TemplateLinkColor"`（默认值 `#DDFFFFFF`），
源码侧保持占位符 token、不写死颜色（如 WPF `workflow-link-view/TemplateClass.xaml.cs` 的 `LineColorProperty` 把它交给
`ColorConverter.ConvertFromString`）。

### 1.1 源头：`Examples/Workflow/<GUI> Trimmed/` 的逐文件衍生

每个条目文件都是该平台 `Trimmed` demo 里同名文件的一份改名副本，差异只有下面五类机械改动。
按下面的方法可以逐行量出来。

对照方法（可复现）：把模板文件的 `TemplateNamespace` 换成该 demo 的命名空间、`TemplateClass` 换成 demo 的类名，
再 `diff`；文件是 CRLF，比对前要去掉行尾 `\r`。

demo 侧位置（每个平台一个目录，七个角色 + 一个 `InfoOverlay`）：

| 平台 | demo 目录 |
|---|---|
| WPF | `Examples/Workflow/WPF Trimmed/Demo/Views/Workflow/` |
| Avalonia | `Examples/Workflow/Avalonia Trimmed/Demo/Demo/Views/Workflow/` |
| WinUI | `Examples/Workflow/WinUI Trimmed/Demo/Views/Workflow/` |
| MAUI | `Examples/Workflow/MAUI Trimmed/Demo/Controls/Workflow/` |
| Blazor | `Examples/Workflow/Blazor Trimmed/Demo/Components/Workflow/` |
| WinForms | `Examples/Workflow/WinForms Trimmed/Demo/Views/Workflow/` |
| Jalium | `Examples/Workflow/Jalium Trimmed/Demo/Views/Workflow/` |

五类机械改动：

| # | 改什么 | 例 |
|---|---|---|
| 1 | 命名空间与类名 token 化 | `TemplateNamespace` / `TemplateClass` |
| 2 | 字面量换成 `Template*` 占位符，并在 `template.json` 里配 `replaces` | WPF demo 的 `<Border … Background="#1E1E1E" BorderBrush="#33FFFFFF" BorderThickness="1">` 在模板里是 `TemplateSurfaceBackground` / `TemplateSurfaceBorderBrush` / `TemplateSurfaceBorderThickness` + `TemplateSurfaceCornerRadius`；WinForms demo 的 `GridDecorator` 写 `GridSpacing="40"`，模板写 `ParseGridValue("TemplateGridSpacing")` |
| 3 | 删掉 demo 的 `InfoOverlay` HUD 及其绑定 | 模板里没有任何 InfoOverlay；demo 每个平台都有（如 `Examples/Workflow/Blazor Trimmed/Demo/Components/Workflow/InfoOverlay.razor`） |
| 4 | 兄弟类型改名：demo 用 `WorkflowGridDecorator` / `CustomTemplateSelector`，模板条目叫 `GridDecorator` / `TemplateSelector`（WinForms 的选择器默认叫 `CustomTemplateSelector`） | WPF demo `TreeView.xaml` 里是 `<workflowViews:WorkflowGridDecorator>`，模板里是 `<workflowViews:GridDecorator>`；tree-view 按 `defaultName` 引用兄弟（`architecture.md` §五） |
| 5 | 注释：头注释换成 `VeloxDev customization: …`，其余注释英文、一行说清、只标扩展点 | 每个条目文件第一行；模板内容零中文；[code-comment-specifications.md](../../specifications/code-comment-specifications.md) §五 |

改一个条目的内容，第一步是打开 demo 的对应文件，不是模板文件；两边不一致时先判断是"模板落后于 demo"还是"模板刻意偏离"（第 3、4 类就是刻意的）。

---

## 二、改一个条目：必须同时动的地方

改一个条目实际有四层；漏第 2、3 层是静默的：

| 层 | 改哪 | 漏了会怎样 |
|---|---|---|
| 1 · 模板内容 | `workflow-<角色>/TemplateClass.*`（源头通常是 `Examples/Workflow/<GUI> Trimmed/` 的同名文件，见 §1.1） | —— |
| 2 · token 与 CLI | `.template.config/template.json` 的 `symbols`（要 `replaces`）+ `.template.config/dotnetcli.host.json` 的 `symbolInfo` | 参数在 CLI 上叫不出短名（`-ns` / `-bg` 这类）；只加 `symbols` 不加 token 则彻底空转，`--help` 里还看得见 |
| 3 · 产物清单 | 同文件 `primaryOutputs` | 它列出的路径恰好等于条目目录里除 `.template.config/` 外的全部文件；新增源文件不进去就不算产物 |
| 4 · 引用它的 tree-view | 同平台的 `workflow-tree-view/TemplateClass.*` | tree-view 用 `defaultName` 的字面类型名引用兄弟，改名即断链并编译失败（§五） |

---

## 三、新增一个平台：步骤清单

前提：该平台的适配器已就位（`Src/Adapters/VeloxDev.<平台>/WorkflowSystem/AttachedBehaviors/` 七角色齐全）。

1. **建项目**：`Src/Templates/VeloxDev.<平台>.Templates/`。
   - 目录结构照七家统一的形态（csproj 与 `content/` 同在 `working/` 下），见 `architecture.md` §二。
   - csproj 整份抄 `VeloxDev.WPF.Templates/working/VeloxDev.WPF.Templates.csproj`，只改
     `PackageId` / `Title` / `Description` / `PackageTags` 四处；按需把 `PackageReadmeFile` 沿用共享 README。
2. **加进解决方案**：`VeloxDev.slnx` 的 `/Templates/` 文件夹。
3. **建七个条目目录**：名字必须与另外六家逐字相同（`workflow-grid-decorator`、
   `workflow-link-view`、`workflow-minimap-overlay`、`workflow-node-view`、`workflow-slot-view`、
   `workflow-template-selector`、`workflow-tree-view`）。
4. **每个条目写三份东西**：
   - `TemplateClass.<ext>`，命名空间写 `namespace TemplateNamespace;` / `clr-namespace:TemplateNamespace`；
   - `.template.config/template.json`：`identity = VeloxDev.<平台>.<角色名>`、
     `shortName = <平台小写>-v-<后缀>`（后缀表在 `architecture.md` §三）、`sourceName = "TemplateClass"`、
     `defaultName = <角色名>`、`preferNameDirectory: false`、`tags.type = "item"`、`primaryOutputs`；
   - `.template.config/dotnetcli.host.json`：给每一个 symbol 一个 `longName` 与 `shortName`。
5. **tree-view 里按 `defaultName` 引用另外六个**。引用语法看该平台的适配器形状——
   七家的写法对照表在 `architecture.md` §五，照着同族的抄；`includeMinimap` / `includeLinkMenu` / `includeSlotTemplate`
   对应条件引用或资源。
6. **对照该平台已有的 demo 逐文件搬**（`Examples/Workflow/<GUI> Trimmed/`）：七个角色一对一，删掉 `InfoOverlay`，
   再按 §1.1 那五类机械改动处理。

---

## 四、官方做法 vs 看着能编译、但错的捷径

### 4.1 捷径：让模板之间共享代码（加项目引用、抽公共基类）

没有地方放。模板项目不编译一行 C#（`EnableDefaultCompileItems=false`），七份 csproj 里零
`PackageReference` / `ProjectReference`。七个条目是七个平级的文本产物，只共用同一个 `TemplateNamespace` token
（WPF `workflow-tree-view/TemplateClass.xaml` 的 `xmlns:local` 与 `xmlns:workflowViews` 两个前缀都指向它）。

这条只管「模板项目之内」。它不禁「适配器包发基类、生成代码继承」：生成文件引用适配器程序集
（`TemplateClass.xaml` 里 `xmlns:behaviors` 的 `assembly=VeloxDev.WPF`）本来就要用户自己装包；
minimap 在七家都是「适配器发包内控件 + 模板薄派生/薄壳」，WPF / Avalonia / WinUI / MAUI / Jalium 的
`workflow-minimap-overlay` 都是继承 `WorkflowMinimapOverlay` 的薄壳，WinForms 同样派生，Razor 是包一层适配器组件。

**WinForms 的七项全部走这条**：适配器给行为与平台机制，模板只剩视觉根、部件声明与网格/标尺绘制。

- WinForms（`Src/Adapters/VeloxDev.WinForms/WorkflowSystem/AttachedBehaviors/`）：
  `WorkflowSurfaceBehavior`（部件解析、相机、输入路由、视口持久化）、`ViewPool`（可见集 → 视觉元素）、
  `WorkflowSlotLayoutBehavior` / `WorkflowNodeDragBehavior` / `WorkflowSlotConnectionBehavior`（槽测量、标题拖动、插槽连接）、
  `WorkflowMinimapOverlay`；网格与标尺、节点/插槽/连线的视觉外观是模板条目的职责，选择器基类是
  `Easel.Visuals.VisualTemplateSelector`。
- Jalium（`Src/Adapters/VeloxDev.Jalium/WorkflowSystem/AttachedBehaviors/`）**不走这条**：
  角色落成附着行为（`WorkflowSurfaceBehavior` / `WorkflowSlotLayoutBehavior` / `WorkflowNodeDragBehavior` /
  `WorkflowSlotConnectionBehavior` / `WorkflowEvents` / `WorkflowLinkBounds`）+ 小地图 `WorkflowMinimapOverlay` +
  池 `ViewPool` + `ViewHosting/`（Core 驱动的 `ViewSourcePipeline`）；网格装饰器归**模板**。模板侧是七个 `.cs` 条目。
  见 `../WorkflowSystem/adapters/jalium.md` §一。

判据是「这段代码是不是用户该改的扩展点」：平台硬限制与机械装配进包，策略（调色板、卡片样子、用哪个图形）留在模板里。
机制与策略的分层见 [`layer-ownership-specifications.md`](../../specifications/layer-ownership-specifications.md)。

⇒ 没有被抽出的公共物：槽口图形统一成一个 `Ellipse`（Razor 是 `<circle>`），改图标改模板本身。
`slotPath` 七家都只在 `template.json` 里保留为 CLI 兼容的空参。

### 4.2 捷径：从另一家复制条目，改后缀

多数情况下是对的（七家条目同集同形），但先确认两边同族。
三条分歧轴及其族划分在 `architecture.md` §六；抄错轴的典型后果是"生成成功、编译通过、就是不显示"
——例如把 WPF 的 link-view 抄给 MAUI（单一视口级 link layer）。

### 4.3 捷径：给空转参数补一个 `replaces` 就完事

先确认这一家真的读这个值。`replaces` 只做文本替换；如果该家没有对应的绘制面，
补上只会把 token 换成一个没人读的字面量。Razor 的 `slotBackground` 是正面样本：它的 `description` 自陈
`this GUI's slot has no separate background surface`
（`Src/Templates/VeloxDev.Razor.Templates/working/content/workflow-slot-view/.template.config/template.json` 的 `slotBackground.description`），
刻意留成空转。

### 4.4 捷径：把 Avalonia tree-view 的 `x:DataType` 改掉，让它能编译

`vm:TreeViewModel` 是故意指向用户类型的占位（`architecture.md` §7.4，
`workflow-tree-view/TemplateClass.axaml` 文件头注释说明要改成用户的树 VM）。
要改的是"让用户填对"，不是"让模板自己编过"。

### 4.5 捷径：改常量只改一处

几根跨文件复制的常量，改一处会留下不一致且不报错：

| 常量 | 被复制到 |
|---|---|
| 标尺厚度（28 或 36） | 模板侧的复制点是 **Razor** `workflow-tree-view/TemplateClass.razor` 的 `RulerThickness="28"`（与 grid-decorator 的 `RulerThickness = 28` 分开），以及 **WinForms** `workflow-tree-view/TemplateClass.xaml` 的 `RulerThickness="28"`（覆盖 `workflow-grid-decorator/TemplateClass.cs` 的 `RulerThicknessProperty` 默认 `28d`）。**Jalium 是单一来源**：`workflow-grid-decorator/TemplateClass.cs` 的 `DefaultRulerThickness = 36`，模板其余文件零副本。WPF / Avalonia / WinUI / MAUI 走绑定，见 `architecture.md` §六·轴 1 |
| 节点设计尺寸 `260×180` | 由 `workflow-node-view` 的 `designWidth` / `designHeight` 统一替换：WPF / Avalonia / WinUI / WinForms 的 XAML `Width="TemplateNodeDesignWidth" Height="TemplateNodeDesignHeight"`、Razor 的 CSS `width:TemplateNodeDesignWidthpx` 与 `DesignWidth` 常量、Jalium 的 `Width = TemplateNodeDesignWidthd`（`d` 后缀保留 double 字面量）与 `Height = TemplateNodeDesignHeightd`；MAUI 只按宽度缩放，`DesignWidth = TemplateNodeDesignWidth`，只有 `designWidth` |
| 连线控制点最小拉出量 `40`（配 `0.5·\|dx\|`） | 模板各自一份命名常量：Avalonia `workflow-link-view/TemplateClass.axaml.cs` 的 `PullMinimum`、WPF `workflow-link-view/TemplateClass.xaml.cs` 的 `MinimumPull`、WinUI `workflow-link-view/TemplateClass.xaml.cs` 的 `BuildCurve` 里字面量 `40`、Razor `workflow-link-view/TemplateClass.razor.cs` 的 `PullMinimum`；**Razor 再加适配器 JS 的 `LINK_PULL_MIN`**（`Src/Adapters/VeloxDev.Razor/wwwroot/veloxdev.workflow.js`）；WinForms 在视觉 `workflow-link-view/TemplateClass.xaml.cs` 的 `MinimumPull = 40`；MAUI 在 `WorkflowLinkOverlay.cs` 的 `PullMinimum`；Jalium 在模板 `workflow-link-view/TemplateClass.cs` 的 `MinimumPull = 40`。镜像 demo 各存对应的那一份。**Razor 那两份最危险**：JS 在缩放塌缩那一帧独立重算同一条曲线，两边公式一岔就闪回旧形状 |

---

## 五、一个平台内的七条是"一套"，不是"七选一"

七个条目是一个宿主加六个部件；联动发生在同一个平台内：

- 七条 `dotnet new` 必须同一个 `--namespace`（architecture.md §四）。
- 给某条传了非默认 `-n` 时，必须回 tree-view 手改对它的引用（§二 第 4 层）。
- 改了一个角色的公开形状（构造参数、DP/BindableProperty 名、`PART_*` 名），
  tree-view 里对它的绑定一起改——`PART_*` 名字本身是适配器侧的契约，
  见 `memory/modules/WorkflowSystem/extension.md` §3.9 与
  `skills/veloxdev-create-workflow/references/practices/view-layer.md`。
- 该平台"模板生成之后还需要手工做什么"的人面向清单在
  `skills/veloxdev-create-workflow/references/practices/gui/<平台>.md` 的 `## Item templates` 一节。

---

## 六、自查

1. 改的是模板内容，还是包元数据（`symbols` / `primaryOutputs` / `defaultName`）？两处都要动。
2. 新加的 symbol 有 `replaces` 吗？模板文件里有对应的 token 吗？两个都"是"才有效。
3. 新增的文件进 `primaryOutputs` 了吗？
4. 动过某个条目的名字或公开形状吗？tree-view 里对它的引用改了吗？
5. 动过标尺厚度 / 设计尺寸 / 连线最小拉出量吗？§4.5 表里那几处复制点都改了吗？
6. 七条命令的 `--namespace` 是不是同一个？
7. 新增平台时，抄的那个平台与目标平台同族吗（`architecture.md` §六 的三条轴）？
