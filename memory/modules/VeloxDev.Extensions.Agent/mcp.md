# VeloxDev.Extensions.Agent — MCP 子系统

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/MCP/`（含 `HostedMcpServer.cs` 与 `McpToolProxy.cs`）。
> 宿主样例：`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs`（预注册服务器在 `DemoMcpServers`，注册点是 `helper.Mcp.SetServers([.. helper.McpServers])`）。

---

## 一、最承重的一条：裁决权在**权限位与规则表**，不在 MCP 自己

`AddMcpServer` 与 `SetMcpServerArguments` **永远注册**，能不能跑只由 `Configure` 权限位与宿主规则决定，**拒绝文案点名缺失权限或规则**。`McpAgentToolkit.RequiredPermissionsOf` 把 `ReadToolNames` 里的读工具归 `Observe`、其余归 `Configure`。`SetMcpServerArguments` 的异步重配由 `McpScope.TryBeginConfigurationChange` 串行化：并发到达的参数变更请求直接以 `invalid_state` 拒绝；普通请求完成后由 `HostedMcpServer.ReloadAsync` 报告 `Phase.Refreshed`，让 `_loadedToolSets` 与 `Version` 同步。

**提问只发生一次。** 组合进工作流 scope 时由包装器问（`WorkflowAgentScope.SetMcps` 把策略接到 `McpScope.PermissionCheck`）；
**独立使用 `McpScope` 时没有包装器**，所以两个写工具自己问（`McpScope.IsComposed == false` 时）——
没有这一段，独立使用时两个写工具无人过问。

### 一·一、工具名答不了的那一问：**种类**

「加一个 MCP 服务器」的危险取决于**参数**：本地包会在用户机器上装软件、起进程，Http 端点只把数据发出去。
一条按**工具名**匹配的规则区分不了这两者，而包装器只看得到工具名。所以这两个工具把同一个策略**再问一次**，
用一个合成调用名 `mcp-add:local` / `mcp-add:http`（`McpAgentToolkit.LocalKind` / `HttpKind`）：

```csharp
scope.Config.PermissionRules.Add(new AgentPermissionRule(PermissionDecision.Deny, "mcp-add:local"));   // 这台机器上永远不许装
```

`Ask("mcp-add:local")` 也有效：规则要求询问时由工具自己问 ——
工具会先看 `Judge(nameof(AddServer), …)` 是不是 `Ask`，是就让包装器去问，避免同一次调用弹两次对话框。

**没注册确认处理器时一律「拒绝」，而不是「放行」。** 这条没变，在 `McpScope.ConfirmationResolver` 与
`WorkflowAgentScope.ResolveConfirmationAsync` 两处都是同一个形状。

**接进 `WorkflowAgentScope` 时，你在 `McpScope` 上设的确认处理器会被顶掉。** `SetMcps` 无条件执行
`mcp.SetConfirmationHandler(ResolveConfirmationAsync)`，注释明说「A handler set directly on the MCP scope is replaced by this」。
这是刻意的：审批**只配一次**。所以宿主只需要在 **scope** 上调 `SetConfirmationHandler`。同一个地方现在也接 `PermissionCheck`。

---

## 二、装载路径：服务器**被托管**在 Scope 里

```
LoadAsync(servers, ct)                          ← 破坏性：先释放已装载的一切
AddAsync(config, ct)                            ← 中途加一个，不清空
  └─ LoadOneAsync(config, root, ct)
       ├─ TrackServerAsync(config)           在编组块内建/复用一个状态行
       ├─ 已有同名 HostedMcpServer ⇒ SetConfiguration + ReloadAsync（见下）
       ├─ 否则：本地模式(Npm/Pip) Installing → 装运行时 → Connecting
       ├─ new HostedMcpServer(...) → StartAsync → ConnectServerAsync
       └─ 成功 → _hosts[name] + _loadedToolSets[name] = 它的工具代理，Version++
          失败 → 该服务器状态置 Error、发 ServerError 事件、**Version 仍然 ++**、返回空工具数组
```

**每个连接过的服务器由一个 `HostedMcpServer`（`HostedMcpServer.cs`）托管** —— 它持有 client、当前提供的
工具、以及**每个服务器一把 `SemaphoreSlim(1,1)`**。`McpScope._hosts` 存的是这个托管对象，**不是 client**：
client 由它独占，因为「工具引用着 client、client 在 stdio 下持有子进程」这条不变量（`McpScope._hosts` 的注释）
只有单一所有者才守得住。

**失败也自增 `Version`**：失败的服务器不贡献工具，但它在状态列表里**多了一行 Error**，
按 `Version` 缓存的渲染必须失效。

### 二·一、工具的**身份是稳定的**：`McpToolProxy`

Agent 拿到的从来不是 `McpClientTool`，而是 scope 自己的 `McpToolProxy`（`McpToolProxy.cs`）：一个
`AIFunction`，名字固定，`Description` / `JsonSchema` 每次都向「当前连接」取。`HostedMcpServer.Reconcile()`
保证**同名工具跨重建是同一个实例**。

于是**改一个服务器的启动参数对模型完全透明**：工具列表不变、`Version` 不跳、模型手里那份引用不作废，
换掉的只是代理后面的 client。只有当**工具名集合**变了，`McpScope.RefreshOfferedTools` 才
`Version++`，provider 随之重渲染。

**代理挂在 `TrackedAIFunction` 里面**，所以 `McpAgentContextProvider.BuildTools` 一行都不用改：
它只问 `LoadedTools` 里是不是 `AIFunction` 再包一层。顺序是 `TrackedAIFunction(McpToolProxy)`。

**结果要先归一化**：`McpClientTool.InvokeCoreAsync` 对干净结果返回 `AIContent` 或 `AIContent[]`，而 `TrackedAIFunction` 的 `result?.ToString()` 会把数组变成类型名。代理在 `InvokeCoreAsync` 里经 `McpContentText.Normalize` 把文本块拼成字符串（非文本块报类型与大小），`JsonElement` 保留原文；`McpContentTextTests` 钉住这几条。

### 二·二、改参数：惰性 + 先建后换

`McpScope.SetServers` 同名覆盖注册时，**只**把新配置交给已有的托管对象
（`SetConfiguration`，只标脏）；`AddMcpServer` 传同一个名字走的是同一条路。真正的重建发生在
**下一次调用**里（`HostedMcpServer.InvokeAsync`），在锁内：

1. **先连新配置**。连上了才释放旧 client —— 所以**一份写错的参数不会把正在工作的服务器打掉**，
   旧连接继续服务，失败记在状态行上并发 `ServerError`。
2. 一份配置**只试一次**（`_attemptedFor`）：坏参数不会让之后每次调用都去重连一次。
3. 旧 client 不是立刻销毁而是**退下来**（`_retired`），等最后一个在途调用退出才释放 —— 否则那次调用会被
   从一个正在被销毁的 client 上打下来。

**锁只在「有待重建」时才拿**：无需重建的调用一次锁都不碰，所以同一服务器上的并发调用照常并行；
而撞上同一次待重建的调用会排队，于是**只连一次、只销毁一次**。

**本地装载会真的在用户机器上装东西**：`EnsureNpmPackageAsync` / `EnsurePipPackageAsync`，用 `CliWrap` 起子进程。**进程级一把静态锁** `s_installLock`（`SemaphoreSlim(1,1)`）+ 进程级已装列表 `s_installed`，且都是**先查表、再取锁、再查一次**的双检。所以给两个 `McpScope` 实例各装同一个包，只会装一次。

**运行目录**：默认 `.evn/mcp`（相对 `AppContext.BaseDirectory`，字段 `McpRootRelative`），按运行模式分子目录 —— `GetRuntimeDir`：Npm/Npx → `node`，Pip/Uvx → `py`，Dotnet → `dotnet`，Exe → `exe`。`Normal` 与 `Http` 不落目录。

**`Normal` 是通用的那一档**：`McpServerRunMode.Normal` 直接执行 `Package`（PATH 命令或绝对路径），
`Arguments` 原样传入，不安装、不拼 `mcpRoot`。其它本地模式（Npx/Uvx/Dotnet/Exe/Npm/Pip）底层都归到
`BuildStdioTransportOptions` 的同一个 `(command, arguments)` 契约，只是在前面各自加了一段安装/定位封装。

**`.mcp.json`**：`McpConfigurationFile.Load(path)` / `Parse(json)` 读通用 `{ "mcpServers": { … } }`；
本地条目（`command` + `args`）映射为 `Normal`，`url` 映射为 `Http`，`env`/`cwd` 进 `Options`，
`headers` 与 `type: "sse"` 进 Http 的 `Options`，`disabled: true` 的条目跳过；`${VAR}` / `${VAR:-default}` 从进程环境展开。宿主入口是
`McpScope.SetServersFromFile(path)` 与 `LoadConfigurationFileAsync(path)`。**不要从命令名猜生态**：
`node`/`python`/`docker` 都是合法的 `Normal`，Npx/Dotnet 等仍留给愿意让库安装/落盘的宿主。

**卸载**：`McpScope.UnloadServerAsync(name)` 对已知服务器（注册配置 / 状态行 / 托管连接 / 已装载工具任一存在）返回 `true`，把状态重置为 `NotStarted`、`ToolCount` 清零、`Error` 清空，保留注册配置供再次装载；未知名字返回 `false` 且不改动状态或 `Version`。`UnloadServer(name)` 是阻塞包装，注释明说异步代码该用 `*Async`。

**移除**：`McpScope.RemoveServerAsync(name)`（同步 `RemoveServer`、工具 `RemoveMcpServer`）注销配置、移除状态行、清掉该服务器的服务器级与工具级禁用开关、释放托管连接并丢弃工具，随后推进 `Version`。`AddAsync` 在连接前就 `Remember` 配置；失败的添加留下 `Error` 状态行与注册配置，可重试或由 `RemoveServerAsync` 彻底清除。

---

## 三、`Options` 是白名单校验的，不是自由 blob

`McpServerConfiguration.Options` 是个字典，序列化后**按运行模式**过白名单（`EnsureKnownKeys`）：

| 模式 | 允许的键 | 位置 |
|---|---|---|
| Http | `headers` / `oauth` / `connectionTimeout` / `transportMode` / `ownsSession` | `HttpOptionKeys` |
| Stdio（Normal/Npm/Npx/Pip/Uvx/Dotnet/Exe） | `env` / `workingDirectory` | `StdioOptionKeys` |

**写了别的键 ⇒ 抛异常**（`EnsureKnownKeys`），错误信息会把允许列表列出来。所以要加一个新的 option 键，必须同时改 `HttpOptionKeys` / `StdioOptionKeys` **以及** 消费它的 `BuildHttpTransportOptions` / `BuildStdioTransportOptions`。

`connectionTimeout` 有两级来源：`Options.connectionTimeout`（秒数或 TimeSpan 字符串）**优先于**作用域级的 `SetConnectionTimeout`（`ParseTimeSpan`）。宿主样例两个值：Microsoft Learn 30 秒、一个故意不可达的示例服务器 8 秒（`AgentHelper.DemoMcpServers`）。

---

## 四、`CreateContextProvider` 与工具

`McpScope.CreateContextProvider(ToolPipeline? tools, AgentPipeline? pipeline, bool contributeTools = true)`。组合进 `WorkflowAgentScope.SetMcps` 时传 `contributeTools: false`，工具由工作流 provider 从共享 `ToolRegistry` 贡献；独立使用时由 MCP provider 贡献。

- `McpAgentToolkit.BuildRegistrations()` / `BuildServerRegistrations()` / `BuildAllRegistrations()` 产出带 `AgentToolDescriptor` 的注册项；`CreateTools(ToolPipeline, AgentPipeline?)` 经 `AgentToolRegistry.SelectTools` 包装。服务器工具使用 canonical 名 `mcp__<encoded-server>__<encoded-tool>`（`AgentToolNameEncoding.ForMcp`），`RawName` 保留原名，`RequiredPermissions = Execute`、`BudgetBucket = Write`。
- `ManagementDescriptors` 是管理工具的唯一定义表：`List`/`Describe`/`ListResources`/`ReadResource`/`ListPrompts`/`GetPrompt` 为 `Observe`/读桶；`Load`/`Unload`/`Add`/`SetArguments` 为 `Configure`/写桶。`ToolNames` / `ReadToolNames` / `RequiredPermissionsOf` 都由它派生。授权视图只注册读工具。
- `McpAgentContextProvider` 只按 **`scope.Version`** 缓存（**没有语言维度**）。`Version` 在装载 / 添加 / 卸载 / 新增预注册 / 服务器失败时自增（`McpScope.Version` 的写入点）。
- `McpScope.BuildInventoryBlock()` 读 **`Status.Snapshot`** 而不是绑定的 `ObservableCollection` —— 注释写明理由：提示是在 **agent 调用线程**上渲染的，不是 UI 线程。
- **独立 provider 只贡献 MCP 这一片**（管理工具 + 连接服务器的工具 + 服务器清单）；组合进工作流 scope 时不贡献 `Tools`，只贡献服务器清单 instructions，工作流 provider 从共享注册表贡献全部工具。
- **运行中的 MCP 变化在下一个模型请求前生效**：`AgentInterceptingChatClient` 每次调用模型前执行 `WorkflowAgentScope.RefreshRunContext`，按 `ToolCatalogVersion` 重建 `ChatOptions.Tools`，并把旧 MCP inventory 指令块替换为新块；`AgentSessionRouter.CreateContextAsync` 在每次 run 开始时调用 `BeginAgentRun` 重置指令快照。
- 服务器工具注册为 `AgentToolAliasFunction`（canonical 名）包裹原始 `AIFunction`，统一由 `TrackedAIFunction` 包装；不是 `AIFunction` 的服务器工具在 `BuildServerRegistrations` 中抛 `AgentToolRegistrationException`（fail-closed）。**`SeedLoadedTools` 塞进去的是裸 `AIFunction`**，没有托管对象、也就没有重建。
- **参数是能读能写的**：`ListMcpServers` 每个服务器除扁平字段 `description` / `package` / `version` / `arguments` / `endpoint` 外，还返回完整启动配置 JSON 对象 `config`（`name` / `description` / `runMode` / `package` / `version` / `arguments` / `endpoint`，不含宿主 `Options`）；
  `McpAgentToolkit.SetServerArguments` 支持整表替换 `argumentsJson`，或增量 `addArgumentsJson` / `removeArgumentsJson` 重启同一服务；**保留 runMode / package / Options**，
  并立刻生效（`McpScope.ReconfigureAsync` —— `SetServers` 只标脏，它额外调一次 `ReloadAsync`）。
  结果带 `arguments`；参数列表相同则不重启；替换与增量组合会被拒绝。
  模型改一个目录不必重述 package，写错也改不动别的字段。
  ⚠ **`Options` 永远不回给模型**：它装着 `headers.Authorization`、`oauth.clientSecret`、`env`。
  实测一行 `VeloxJsonValue.From(config.Options)` 就能把 `Bearer …` 与 client secret 原样序列化进提示词 ——
  守卫是 `McpParameterSwitchTests.ListMcpServers_NeverCarriesTheHostsOptionBag`（按**原始 JSON 串**断言，
  所以对将来新加的字段也成立）。
- **只读集合由 `ManagementDescriptors` 决定**：`ListMcpServers` / `DescribeMcpServer` / `ListMcpResources` / `ReadMcpResource` / `ListMcpPrompts` / `GetMcpPrompt` 是 `Observe`/`BudgetBucket.Read`；`Load` / `Unload` / `Remove` / `Add` / `SetArguments` 是 `Configure`/`BudgetBucket.Write`。新增管理工具时在 `ManagementDescriptors` 里同时填权限位与预算桶，`ReadToolNames` 自动派生。
- **resources / prompts 也有工具面**：`ListMcpResources` / `ReadMcpResource` / `ListMcpPrompts` / `GetMcpPrompt` 调 `McpScope.ListResourcesAsync` / `ReadResourceAsync` / `ListPromptsAsync` / `GetPromptAsync`，后者经 `HostedMcpServer.WithClientAsync` 在**重建门**内读当前 client。资源正文按 `maxChars` 截断；二进制内容只报 `byteLength`，不把 base64 塞进上下文。提示词用 `GetPromptResult.ToChatMessages()` 展开，`maxChars` 是**整段消息文本**的预算。四个读工具在授权视图里也注册（它们是读），写工具不在。
**sampling 不支持**：服务器不能反过来借宿主的模型；它需要宿主提供采样回调，而不是一组工具。

**`McpScope.InstanceId`** 是每 scope 一个 `Guid`，给 provider 做 state key。注释里有一条刻意设计：同一个 scope 造两个 provider 会**在 agent 构造时响亮地失败**；改成按 provider 生成 id 会让两个 provider 都通过，然后在同一轮里把每个 MCP 工具和 inventory 块各塞两遍。

---

## 五、状态驱动：`UpdateStatus`（发起即忘）vs `RunOnUIAsync`（等待）

`McpStatusViewModel.Servers` 是绑到宿主 UI 的 `ObservableCollection`，所以**读它也必须在编组块内**（`McpScope.TrackServerAsync` 的注释写明了这点）。

由此分出两条路：

| 方法 | 行为 | 用在哪 |
|---|---|---|
| `McpScope.UpdateStatus(Action)` | **发起即忘**。没有 UI 上下文、或已经在 UI 上下文上时短路直接执行 | 状态刷新 —— 不需要等 |
| `McpScope.RunOnUIAsync(Action)` | **await** | 装载/卸载各步 —— 注释说：「完成某一步装载的人要能看见这一步造成的状态」 |

---

## 六、扩展点

**加一个 MCP 管理工具**

1. 在 `McpAgentToolkit` 加一个 `private async Task<string> Xxx(...)`，用 `[Description]` 写清用途与前置条件。
2. 在 `ManagementDescriptors` 加入描述符，并在 `BuildRegistrations()` 里 `AIFunctionFactory.Create(Xxx, 名字)` 绑定。**描述符同时决定权限位、预算桶与只读集合**：所有管理工具在普通 scope 注册，`IsGrantedView` 只保留读工具。漏登记会让 `McpAgentContextProviderTests.BuildContext_ContributesTheManagementToolsAndTheirDescription` 失败。
3. **如果它该算只读**：在 `ManagementDescriptors` 里给它 `AgentPermissions.Observe` 与 `AgentToolBudgetBucket.Read`；`ReadToolNames` 与工具描述符都由这张表派生。
4. 工具描述与提示文本写事实，不枚举权限位；拒绝文案由权限层给出。
5. 读资源的工具要自己封顶：结果里放 `truncated` / `originalLength`，二进制只报大小 —— 全局的 `MaxToolResultChars` 是最后一道闸，它把整个结果换成一句提示，模型就此什么都拿不到。

**加一个运行模式**

1. `McpServerRunMode.cs` 加枚举值。
2. `McpScope.GetRuntimeDir` 加分支。
3. `McpScope` 里装载分支：需要装运行时的模式要在 `LoadOneAsync` 的 `Installing` 段里接上；需要自己的 transport 要接 `ConnectServerAsync`。
4. `McpServerConfiguration` 的必填字段校验：`AddServer` 与 `EnsureKnownKeys` 的白名单。
5. 同步 `AddServer` 的 `[Description]` 与相关事实描述。

**权限位与提示词解耦**

权限位与规则可在运行期通过 `AgentConfigViewModel` 修改（`Permissions` / `PermissionRules`），只影响调用包装器的 allow/ask/deny 判定与 `## Authorized Permissions` 提示块；工具集与工具描述保持不变。`[Description]` 只描述工具事实，不枚举权限位。

**给重建/动态切换加测试**

用 `McpScope.ConnectOverride`（`internal`）—— 它替换掉「连接」这一步，测试给一个假连接器
就能驱动整条重建路径，不用起进程、不用连服务器。**这是唯一的入口**：`SeedLoadedTools` 只能伪造「工具已经存在」，
伪造不了重连，所以它测不到重建。假连接器要做两件事：把「用哪份参数连的」盖进它返回的工具结果里
（于是「这次调用走的是新连接」是事实而不是推断），以及实现 `IAsyncDisposable` 好让用例断言旧连接被释放了几次。
`McpParameterSwitchTests.cs` 就是这么写的。

**捷径（能编译，但是错的）**

| 捷径 | 为什么错 |
|---|---|
| 在宿主里把 `McpAgentToolkit.CreateTools()` 的结果手动塞进 agent 的工具列表 | 拿到的是**未包装**的一套（`CreateTools` 的注释明说「registering the unwrapped set by hand gets none of it」）：没有编组、没有预算、没有回调；并且与 provider 贡献的那份**重名**，框架的并集**不去重**，模型会收到两遍 |
| 在 `McpScope` 之外自己 `new McpClient` 连服务器 | 不会进 `_loadedToolSets`，于是 `LoadedTools`、`BuildInventoryBlock()`、状态面板、卸载路径全都看不见它 |
| 把「拒绝」实现成返回一句友好文本而不返回 `{"status":"error"}` 信封 | `TrackedAIFunction` 的 `Error()` 信封（`TrackedAIFunction.Error`）是模型识别失败的唯一约定；纯文本会被当成成功结果 |
| 在 `UpdateStatus` 里 await 别的东西 | 它设计成发起即忘且可短路；在 UI 上下文之外调用时行为不同 |
| 让两个 provider 共用一个 scope 却不给唯一的 `InstanceId` | 框架在 state key 冲突时抛（`McpScope.InstanceId` 的注释），这正是想要的失败 |
| 以为「权限全给就不会问了」 | 规则层仍在权限位之上 —— 一条 `Ask`/`Deny` 规则照样拦住 |

---

## 七、死面 / 仓库内零真实使用者

- **两个写工具的自管路径没有真实宿主使用者。** 七家 demo 默认把权限位设为 `All` 并用 `Ask` 规则约束执行/配置，**从不让模型自己加服务器**；`AutoHelper` 的 MCP 列表是一次性预注册。`AddMcpServer` 的完整路径（含种类规则、含确认）与 `RemoveMcpServer` **只有测试覆盖**。
- **改参数的两条路都没有真实宿主使用者**：demo 通过 `SetServers` 一次性预注册（`AgentHelper.DemoMcpServers`），之后从不改；`SetServers` 的「同名 = 重配」也是为这条新路径加的。**动态切换由 `McpParameterSwitchTests` 与 `McpToolRefreshTests` 覆盖**，包含并发拒绝与同 run 工具刷新。
- `McpServerRunMode.Pip` / `Uvx` / `Dotnet` / `Exe` 在 demo 里都没有实例 —— demo 只配了 `Http` 与 `Npx`（`AgentHelper.DemoMcpServers`）。
- `McpScope.SetMcpRoot` 在仓库内无调用者；`.evn/mcp` 是唯一被用到的根。
