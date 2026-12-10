# 输入家族类型的别名规矩

> 用户口述、agent 落笔。约束**平台层引用 Core 输入事件家族**时名字怎么写。
> **触发**：在 `Src/Adapters/`、`Src/Templates/`、`Examples/` 下写出 §二 那 15 个类型中的任何一个之前 —— 对照清单即可判断，不必先读代码。
> 本文是「这些名字怎么写」的唯一事实源；机制背景与现行代码见 [WorkflowSystem/architecture.md §3.6](../modules/WorkflowSystem/architecture.md)。

---

## 一、两套词汇分属两个命名空间

| 命名空间 | 收什么 | 别名 |
|---|---|---|
| `VeloxDev.WorkflowSystem.Input` | 输入家族：指针 / 键盘 args、`InputKey`、`InputModifiers`、`MouseButton`、`IInputEvents`、`InputRelay`、两个池、`ITreePointerTarget` | `WfInput` |
| `VeloxDev.WorkflowSystem` | 其余：`WorkflowInput`、`WorkflowEventHandle`、`IWorkflowComponent`、`Anchor`、`Size`、按组件定制的事件族 | `Wf` |
| 平台自己的输入命名空间 | 原生指针 / 键盘事件 | `PlatformInput` |

**分家是为了消掉静默遮蔽。** 适配器的命名空间是 `VeloxDev.WorkflowSystem.AttachedBehaviors` —— 它不再是输入家族的父命名空间，所以裸名不会先解析到 Core 同名类型；同时引入两套词汇时得到的是**明确的 CS0104**，而不是下游的 `CS1061` / `CS0019` / `CS0115`。

⇒ 平台层一律走别名：Core 输入家族 `WfInput.`，父命名空间 `Wf.`，平台 `PlatformInput.`。让「我用的是哪一套」在源码上直接分得开，不靠解析规则推。

## 二、这些类型

都在 `Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Events/Input/`，命名空间 `VeloxDev.WorkflowSystem.Input`：

| 组 | 类型 |
|---|---|
| 能力接口 / 中转 | `IInputEvents`、`InputRelay` |
| 指针 | `PointerEventArgs` + `PointerEntered` / `PointerExited` / `PointerMoved` / `PointerPressed` / `PointerReleased` / `PointerWheel` 六个 args |
| 键盘 | `KeyEventArgs`、`KeyDownEventArgs`、`KeyUpEventArgs`、`InputKey` |
| 值类型 | `MouseButton`、`InputModifiers` |
| 输入管线（不在撞名清单，但同一命名空间） | `PointerEventPool`、`KeyEventPool`、`IPooledPointerEventArgs`、`IPooledKeyEventArgs`、`ITreePointerTarget` |

**同一命名空间下的池与能力接口同样写 `WfInput.`** —— 它们不平台撞名，但属于同一套词汇，混用两套前缀只会让人多推一次。

**这 15 个之外**保持原样：

- `WorkflowInput`（入口）、`WorkflowEventHandle`、`Anchor`、`Size`、`ITreeComponent` 这一族；
- 按组件定制的事件族（`INodeEvents` / `ISlotEvents` / `ITreeEvents`）—— 它们的成员名不与平台类型同名，`Workflow` 前缀照留。

**新增一个输入家族类型时**：加进上表，放进 `Input/` 命名空间，并按 §三 用。清单与代码同源，改名 / 新增 / 删除后本文跟着改。

## 三、规矩

### 3.1 适配器与 item template

引用哪个命名空间，就声明哪个别名；每一处引用都带前缀：

```csharp
using Wf = VeloxDev.WorkflowSystem;              // Core 父命名空间 → Wf.WorkflowInput
using WfInput = VeloxDev.WorkflowSystem.Input;   // 输入家族 → WfInput.PointerPressedEventArgs
using PlatformInput = <平台输入命名空间>;          // 平台事件 → PlatformInput.PointerEventArgs
```

判据是「这一层不留裸名」，不是「这个名字在本文件冲不冲突」。`PlatformInput` 按平台取，七家都要：

| 平台 | `PlatformInput` |
|---|---|
| WPF | `System.Windows.Input` |
| Avalonia | `Avalonia.Input` |
| WinUI | `Windows.UI.Core` |
| MAUI | `Microsoft.Maui.Controls` |
| WinForms | `System.Windows.Forms` |
| Jalium | `Jalium.UI.Input` |
| Razor / Blazor | `Microsoft.AspNetCore.Components.Web` |

### 3.2 映射器是唯一的生产点

每个适配器的 `WorkflowSystem/Input/<Platform>InputMapper.cs` 是**唯一**租借池、构造 args、调用 `WorkflowInput.Route` 的地方，也是唯一同时持有三个别名的地方。平台事件处理器只做三件事：

1. 从原生事件取出坐标、按键、鼠标键、修饰键；
2. 判命中（`target`）与来源视图的图层；
3. 调 mapper，拿回 `WorkflowEventHandle` 决定自带手势是否继续。

Behavior 里**不许**出现 `WfInput.PointerEventPool` / `WfInput.KeyEventPool` / `WfInput.*EventArgs` 的构造或 `Rent*` 调用。允许保留的输入家族引用：`WfInput.IInputEvents`（订阅）、菜单处理器的 `WfInput.PointerPressedEventArgs` 签名、`WfInput.ITreePointerTarget`、**公开入口的签名**（例如 Razor 的 `RoutePointerAsync` 把 `WfInput.MouseButton` / `WfInput.InputModifiers` 透传给宿主），以及对已路由事件做比较（`e.Button != WfInput.MouseButton.Right`）。判据仍是「有没有租借池 / 构造 args」，不是「有没有出现 `WfInput.`」。

### 3.3 demo：不必，除非真的有冲突

`Examples/` 下的 demo 是「怎么写」的示范 —— 加 `using VeloxDev.WorkflowSystem.Input;`，保持裸名更短易读。**只在编译器真的报冲突的地方留别名**：把该文件改成裸名、构建一遍，报 `CS0104` 的那几处再按 §3.1 加 `WfInput` / `PlatformInput`。

⚠ **两个不在 CS0104 名单里的真冲突也别漏**：

- 一边写成**全限定**（`Avalonia.Input.KeyEventArgs`）—— 它本来就不进歧义名单；
- 一边**名字解析到了错的一侧**（`e.ChangedButton == MouseButton.X` 里的 `MouseButton` 是 Jalium 自己的枚举）。

⇒ demo 层的自查**不是**「还有没有裸名」，而是**「构建还绿不绿」**。

### 3.4 判据按用途，不按名字

同一处名字，Core 输入家族用 `WfInput.`、父命名空间用 `Wf.`、平台侧用 `PlatformInput.`：

| 这一处在干什么 | 用哪个 |
|---|---|
| 在 mapper 里 `Rent*` / `new` Core args / 交给 `WorkflowInput.Route` | `WfInput.` |
| 订 Core 中转（`events.Input.PointerEntered += …`） | `WfInput.` |
| 让输入家族类型出现在字段 / 参数 / 返回值类型上 | `WfInput.` |
| 用 `WorkflowInput.For(tree)` / `WorkflowEventHandle` | `Wf.` |
| 平台事件处理器、`override` 的签名（`OnPointerPressed(object?, … e)` 的 `e`） | `PlatformInput.` |
| 在平台 args 上调平台成员（`e.GetPosition` / `e.Handled` / `e.Pointer` / `e.ChangedButton`） | `PlatformInput.` |
| 把平台按键码翻译成 Core 的 | 左边 `PlatformInput.`、右边 `WfInput.` |

⚠ 参数里的 `Key` / `Keys` / `KeyModifiers` / `VirtualKey` / `MouseButtons` **不在输入家族里**，保持裸名或走 `PlatformInput` —— 它们与 Core 的 `InputKey` / `InputModifiers` / `MouseButton` 不同名。

## 四、核查

**别用 `grep -P` 加 `2>/dev/null` 自查**：这个环境默认 locale 下它报 `-P supports only unibyte and UTF-8 locales` 并**静默返回空**。`git grep -P` 走自带的 PCRE，**在本机实测可用**，用它：

```bash
# 适配器与模板：裸引用必须 0 行（WfInput. 带前缀的不会命中）
PAT='(?<![A-Za-z0-9_.])(IInputEvents|InputRelay|InputKey|InputModifiers|MouseButton|KeyDownEventArgs|KeyUpEventArgs|KeyEventArgs|PointerEnteredEventArgs|PointerExitedEventArgs|PointerMovedEventArgs|PointerPressedEventArgs|PointerReleasedEventArgs|PointerWheelEventArgs|PointerEventArgs)\b'
git grep -nP --untracked "$PAT" -- 'Src/Adapters/*' 'Src/Templates/*'

# 池与 args 的构造/租借只许出现在 mapper
git grep -nP --untracked 'PointerEventPool|KeyEventPool|RentMoved|RentEntered|RentPressed|RentReleased|RentWheel|RentKeyDown|RentKeyUp' -- 'Src/Adapters/*'
```

**跑完必做正例**：拿同一串 `$PAT` 去扫一个已知有裸名的 demo 文件，**得看到行才算这次扫描有效**。`--untracked` 不能省。

命中行若是**注释里的散文**，不算违规 —— 这条规矩管的是**代码里的引用**。适配器里 `// …在 InputRelay 上置 PreventDefault…` 与模板的 `/// … subscribe <c>IInputEvents</c> …` 都是预期结果。

⚠ **构建绿不是这条规矩的证据**：`WfInput.` 少了前缀时，名字仍可能解析到**正确**的一侧而编译通过。这条只认扫描结果。

## 五、自查

改动平台层的输入代码后，提交前逐条过：

- [ ] 引用的是 §二 的类型吗？写的是 `WfInput.` 吗？
- [ ] 父命名空间的类型写的是 `Wf.` 吗？平台类型写的是 `PlatformInput.` 吗？
- [ ] 租借池、构造 args、调用 `Route` 是否只在 mapper 里？Behavior 是否只剩原生事件、命中、手势与句柄读取？
- [ ] demo 层：构建还绿吗？撤掉别名后新露出的冲突处理了吗？
- [ ] §四 的两条扫描跑了吗、正例通过了吗？
