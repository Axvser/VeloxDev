# VeloxDev.Extensions.Agent — MCP 子系统

> 代码：`Src/Extensions/VeloxDev.Extensions.Agent/Agent/MCP/`（`McpScope.cs`、`McpAgentToolkit.cs`、`McpAgentContextProvider.cs`、`HostedMcpServer.cs`、`McpToolProxy.cs`、`McpConfigurationFile.cs`、`McpServerConfiguration.cs`、`McpServerRunMode.cs` 等）。
> 宿主样例：`Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs`（预注册服务器在 `DemoMcpServers`，注册点是 `helper.Mcp.SetServers([.. helper.McpServers])`）。

---

## 一、裁决权在权限位与规则表，不在 MCP 自己

管理写工具（`AddMcpServer` / `SetMcpServerArguments` / `RemoveMcpServer` / `LoadMcpServers` / `UnloadMcpServer`）在普通 scope 上注册，授权视图只注册读工具。能否执行由 `Configure` 权限位与宿主规则决定，拒绝文案点名缺失权限或规则。`McpAgentToolkit.RequiredPermissionsOf` 把 `ReadToolNames` 里的读工具归 `Observe`、其余归 `Configure`。`SetMcpServerArguments` 的异步重配由 `McpScope.TryBeginConfigurationChange` 串行化：并发到达的参数变更请求以 `invalid_state` 拒绝；普通请求完成后由 `HostedMcpServer.ReloadAsync` 报告 `Phase.Refreshed`，让 `_loadedToolSets` 与 `Version` 同步。

**提问只发生一次。** 组合进工作流 scope 时由包装器问（`WorkflowAgentScope.SetMcps` 把策略接到 `McpScope.PermissionCheck`）；独立使用 `McpScope` 时没有包装器（`IsComposed == false`），`AddMcpServer` 与 `SetMcpServerArguments` 自己调 `ConfirmationResolver`。没有确认处理器时一律拒绝（`ConfirmationResolver` 默认 `false`）。

### 一·一、工具名答不了的那一问：种类

添加服务器的危险取决于参数：本地包会在用户机器上装软件、起进程，Http 端点只发数据。包装器只看工具名；`AddMcpServer` 用合成调用名 `mcp-add:local` / `mcp-add:http`（`McpAgentToolkit.LocalKind` / `HttpKind`）再问一次策略：

```csharp
scope.Config.PermissionRules.Add(new AgentPermissionRule(PermissionDecision.Deny, "mcp-add:local"));
```

`Ask("mcp-add:local")` 也有效：规则要求询问时由工具自己问；工具先看 `Judge(AddToolName, …)` 是否已是 `Ask`，避免同一次调用弹两次对话框。

**接入 `WorkflowAgentScope` 时，直接设在 `McpScope` 上的确认处理器会被顶掉**：`SetMcps` 无条件 `mcp.SetConfirmationHandler(ResolveConfirmationAsync)`（注释：「A handler set directly on the MCP scope is replaced by this」）。宿主在 **scope** 上调 `SetConfirmationHandler`；同一处也接 `PermissionCheck`。

---

## 二、装载路径：服务器由 Scope 托管

```
LoadAsync(servers, ct)                          ← 破坏性：先释放已装载的一切
AddAsync(config, ct)                            ← 中途加一个，不清空
  └─ LoadOneAsync(config, root, ct)
       ├─ TrackServerAsync(config)           在编组块内建/复用一个状态行
       ├─ 已有同名 HostedMcpServer ⇒ SetConfiguration + ReloadAsync
       ├─ 本地模式(Npm/Pip) Installing → 装运行时 → Connecting
       ├─ new HostedMcpServer(...) → StartAsync → ConnectServerAsync
       └─ 成功 → _hosts[name] + _loadedToolSets[name] = 它的工具代理，Version++
          失败 → 状态置 Error、发 ServerError 事件、Version 仍然 ++、返回空工具数组
```

**每个连接过的服务器由一个 `HostedMcpServer` 托管**：持有 client、当前工具与每个服务器一把 `SemaphoreSlim(1,1)`。`McpScope._hosts` 存托管对象而非 client；工具引用着 client，client 在 stdio 下持有子进程，单一所有者守住这条不变量。

**失败也自增 `Version`**：失败的服务器贡献空工具，但状态列表多一行 Error，按 `Version` 缓存的渲染须失效。

### 二·一、工具身份稳定：`McpToolProxy`

模型拿到的不是 `McpClientTool`，而是 scope 的 `McpToolProxy`（`McpToolProxy.cs`）：一个 `AIFunction`，名字固定，`Description` / `JsonSchema` 每次向当前连接取。`HostedMcpServer.Reconcile()` 保证同名工具跨重建是同一实例。

改一个服务器的启动参数对模型透明：工具列表不变、`Version` 不跳、模型手里的引用不作废，换掉的只是代理后面的 client。只有工具名集合变化时 `McpScope.RefreshOfferedTools` 才 `Version++`。

代理包在 `TrackedAIFunction` 里面：`McpAgentToolkit.BuildServerRegistrations` 把 `LoadedToolsByServer` 的每个 `AIFunction`（`McpToolProxy`）包成 `AgentToolAliasFunction`（canonical 名），再经共享 `ToolPipeline` 包成 `TrackedAIFunction`。

**结果先归一化**：`McpToolProxy.InvokeCoreAsync` 经 `McpContentText.Normalize` 把 `TextContent` / `AIContent[]` 的文本块拼成字符串（非文本块报类型与大小），`JsonElement` 保留原文；`McpContentTextTests` 钉住。

### 二·二、改参数：惰性 + 先建后换

`McpScope.SetServers` 同名覆盖注册时，把新配置交给已有托管对象（`SetConfiguration`，只标脏）；`AddMcpServer` 传同一个名字走同一条路。实际重建发生在下一次调用（`HostedMcpServer.InvokeAsync`），在锁内：

1. **先连新配置**；连上才释放旧 client。写错的参数不会打掉正在工作的服务器，旧连接继续服务，失败记在状态行并 `ServerError`。
2. 一份配置只试一次（`_attemptedFor`）。
3. 旧 client 先退下来（`_retired`），等最后一个在途调用退出才释放。

锁只在有待重建时才拿；无需重建的调用不碰锁，并发调用照常并行；撞上同一次待重建的调用排队，只连一次、只销毁一次。

**本地装载会在用户机器上装东西**：`EnsureNpmPackageAsync` / `EnsurePipPackageAsync` 用 `CliWrap` 起子进程；进程级静态锁 `s_installLock` + 已装列表 `s_installed`，双检。两个 `McpScope` 各装同一个包只装一次。

**运行目录**：默认 `.evn/mcp`（相对 `AppContext.BaseDirectory`，`McpRootRelative`），按模式分子目录：`GetRuntimeDir` 的 Npm/Npx → `node`，Pip/Uvx → `py`，Dotnet → `dotnet`，Exe → `exe`；`Normal` 与 `Http` 不落目录。

**`Normal` 是通用档**：直接执行 `Package`（PATH 命令或绝对路径），`Arguments` 原样传入，不安装、不拼 `mcpRoot`。其它本地模式（Npx/Uvx/Dotnet/Exe/Npm/Pip）底层都归到 `BuildStdioTransportOptions` 的 `(command, arguments)` 契约，前面各自加安装/定位封装。

**`.mcp.json`**：`McpConfigurationFile.Load(path)` / `Parse(json)` 读 `{ "mcpServers": { … } }`；本地条目（`command` + `args`）映射为 `Normal`，`url` 映射为 `Http`，`env`/`cwd` 进 `Options`，`headers` 与 `type: "sse"`（转 `transportMode: "Sse"`）进 Http 的 `Options`，`disabled: true` 跳过；`${VAR}` / `${VAR:-default}` 从进程环境展开。宿主入口是 `McpScope.SetServersFromFile(path)` 与 `LoadConfigurationFileAsync(path)`。不要从命令名猜生态：`node` / `python` / `docker` 都是合法 `Normal`；Npx/Dotnet 等留给愿意让库安装/落盘的宿主。

**卸载**：`McpScope.UnloadServerAsync(name)` 对已知服务器（注册配置 / 状态行 / 托管连接 / 已装载工具任一存在）返回 `true`，把状态重置为 `NotStarted`、`ToolCount` 清零、`Error` 清空，保留注册配置；未知名字返回 `false` 且不改动状态或 `Version`。`UnloadServer(name)` 是阻塞包装。

**移除**：`McpScope.RemoveServerAsync(name)`（同步 `RemoveServer`、工具 `RemoveMcpServer`）注销配置、移除状态行、清掉该服务器的服务器级与工具级禁用开关、释放托管连接并丢弃工具，推进 `Version`。`AddAsync` 在连接前 `Remember` 配置；失败的添加留下 `Error` 状态行与注册配置，可重试或由 `RemoveServerAsync` 清除。

---

## 三、`Options` 是白名单校验的

`McpServerConfiguration.Options` 序列化后按运行模式过白名单（`EnsureKnownKeys`）：

| 模式 | 允许的键 | 成员 |
|---|---|---|
| Http | `headers` / `oauth` / `connectionTimeout` / `transportMode` / `ownsSession` | `HttpOptionKeys` |
| Stdio（Normal/Npm/Npx/Pip/Uvx/Dotnet/Exe） | `env` / `workingDirectory` | `StdioOptionKeys` |

写了别的键 ⇒ 抛异常，错误信息列出允许列表。新增 option 键要同时改 `HttpOptionKeys` / `StdioOptionKeys` 与消费它的 `BuildHttpTransportOptions` / `BuildStdioTransportOptions`。

`connectionTimeout` 有两级来源：`Options.connectionTimeout`（秒数或 TimeSpan 字符串）优先于作用域级 `SetConnectionTimeout`。宿主样例两个值：Microsoft Learn 30 秒、故意不可达的示例服务器 8 秒（`AgentHelper.DemoMcpServers`）。

---

## 四、`CreateContextProvider` 与工具

`McpScope.CreateContextProvider(ToolPipeline? tools, AgentPipeline? pipeline, bool contributeTools = true)`。组合进 `WorkflowAgentScope.SetMcps` 时传 `contributeTools: false`，工具由工作流 provider 从共享 `ToolRegistry` 贡献；独立使用时由 MCP provider 贡献。

- `McpAgentToolkit.BuildRegistrations()` / `BuildServerRegistrations()` / `BuildAllRegistrations()` 产出带 `AgentToolDescriptor` 的注册项；`CreateTools(ToolPipeline, AgentPipeline?)` 经 `AgentToolRegistry.SelectTools` 包装。服务器工具使用 canonical 名 `mcp__<encoded-server>__<encoded-tool>`（`AgentToolNameEncoding.ForMcp`），`RawName` 保留原名，`RequiredPermissions = Execute`、`BudgetBucket = Write`。
- `ManagementDescriptors` 是管理工具定义表：`ListMcpServers` / `DescribeMcpServer` / `ListMcpResources` / `ReadMcpResource` / `ListMcpPrompts` / `GetMcpPrompt` 为 `Observe` / 读桶；`LoadMcpServers` / `UnloadMcpServer` / `RemoveMcpServer` / `AddMcpServer` / `SetMcpServerArguments` 为 `Configure` / 写桶。`ToolNames` / `ReadToolNames` / `RequiredPermissionsOf` 由它派生。授权视图只注册读工具。
- `McpAgentContextProvider` 只按 `scope.Version` 缓存（无语言维度）。`Version` 在装载 / 添加 / 卸载 / 移除 / 新增预注册 / 禁止开关 / 服务器失败时自增。
- `McpScope.BuildInventoryBlock()` 读 `Status.Snapshot` 而非绑定 `ObservableCollection`：提示在 agent 调用线程渲染。
- **独立 provider 只贡献 MCP 这一片**（管理工具 + 连接服务器的工具 + 服务器清单）；组合进工作流 scope 时不贡献 `Tools`，只贡献服务器清单 instructions。
- **运行中的 MCP 变化在下一个模型请求前生效**：`AgentInterceptingChatClient` 每次调用模型前执行 `WorkflowAgentScope.RefreshRunContext`，按 `ToolCatalogVersion` 重建 `ChatOptions.Tools`，并把 MCP inventory 指令块替换为新块；`AgentSessionRouter.CreateContextAsync` 在每次 run 开始时调用 `BeginAgentRun`。
- 服务器工具注册为 `AgentToolAliasFunction`（canonical 名）包裹原始 `AIFunction`，统一由 `TrackedAIFunction` 包装；不是 `AIFunction` 的服务器工具在 `BuildServerRegistrations` 中抛 `AgentToolRegistrationException`（fail-closed）。`SeedLoadedTools` 塞入裸 `AIFunction`，没有托管对象、没有重建。
- **参数可读可写**：`ListMcpServers` 每个服务器返回扁平字段 `description` / `package` / `version` / `arguments` / `endpoint` 与完整启动配置 JSON `config`（`name` / `description` / `runMode` / `package` / `version` / `arguments` / `endpoint`，不含宿主 `Options`）；`McpAgentToolkit.SetServerArguments` 支持整表替换 `argumentsJson` 或增量 `addArgumentsJson` / `removeArgumentsJson`，保留 runMode / package / Options，经 `McpScope.ReconfigureAsync` 立即生效（`SetServers` 只标脏，它额外调一次 `ReloadAsync`）；结果带 `arguments`；参数列表相同则不重启；替换与增量组合被拒绝。
- **`Options` 永不回给模型**：它装着 `headers.Authorization`、`oauth.clientSecret`、`env`。守卫 `McpParameterSwitchTests.ListMcpServers_NeverCarriesTheHostsOptionBag` 按原始 JSON 串断言。
- **resources / prompts 也有工具面**：`ListMcpResources` / `ReadMcpResource` / `ListMcpPrompts` / `GetMcpPrompt` 调 `McpScope.ListResourcesAsync` / `ReadResourceAsync` / `ListPromptsAsync` / `GetPromptAsync`，后者经 `HostedMcpServer.WithClientAsync` 在重建门内读当前 client。资源正文按 `maxChars` 截断；二进制只报 `byteLength`；提示词用 `GetPromptResult.ToChatMessages()` 展开，`maxChars` 是整段消息文本预算。四个读工具在授权视图里也注册，写工具不在。
- **sampling 不支持**：服务器不能反过来借宿主的模型。

**`McpScope.InstanceId`** 是每 scope 一个 `Guid`，给 provider 做 state key。同一个 scope 造两个 provider 会在 agent 构造时失败；按 provider 生成 id 会让两个 provider 都通过，并在同一轮把每个 MCP 工具与 inventory 块各塞两遍。

---

## 五、状态驱动：`UpdateStatus`（发起即忘）vs `RunOnUIAsync`（等待）

`McpStatusViewModel.Servers` 是绑到宿主 UI 的 `ObservableCollection`，读它须在编组块内（`McpScope.TrackServerAsync` 注释）。

| 方法 | 行为 | 用在哪 |
|---|---|---|
| `McpScope.UpdateStatus(Action)` | 发起即忘；没有 UI 上下文或已在 UI 上下文时直接执行 | 状态刷新 |
| `McpScope.RunOnUIAsync(Action)` | await；投递失败不落地 | 装载/卸载各步，完成方须能看见状态 |

---

## 六、扩展点

**加一个 MCP 管理工具**

1. 在 `McpAgentToolkit` 加一个 `private async Task<string> Xxx(...)`，用 `[Description]` 写清用途与前置条件。
2. 在 `ManagementDescriptors` 加入描述符，并在 `BuildRegistrations()` 里 `AIFunctionFactory.Create(Xxx, 名字)` 绑定。描述符决定权限位、预算桶与只读集合：普通 scope 注册全部，`IsGrantedView` 只留读工具。漏登记会让 `McpAgentContextProviderTests.BuildContext_ContributesTheManagementTools` 失败。
3. 只读工具给 `AgentPermissions.Observe` 与 `AgentToolBudgetBucket.Read`；`ReadToolNames` 与描述符都由这张表派生。
4. 工具描述与提示文本写事实，不枚举权限位；拒绝文案由权限层给出。
5. 读资源的工具自己封顶：结果里放 `truncated` / `originalLength`，二进制只报大小；全局 `MaxToolResultChars` 把整个结果换成一句提示。

**加一个运行模式**

1. `McpServerRunMode.cs` 加枚举值。
2. `McpScope.GetRuntimeDir` 加分支。
3. `McpScope.LoadOneAsync` 的 `Installing` 段接运行时安装；需要自己 transport 的接 `ConnectServerAsync`。
4. `McpServerConfiguration` 的必填字段校验与 `EnsureKnownKeys` 白名单。
5. 同步 `AddServer` 的 `[Description]` 与相关事实描述。

**权限位与提示词解耦**

权限位与规则可在运行期通过 `AgentConfigViewModel` 修改（`Permissions` / `PermissionRules`），只影响调用包装器的 allow/ask/deny 判定与 `## Authorized Permissions` 提示块；工具集与工具描述不变。`[Description]` 只描述工具事实。

**给重建/动态切换加测试**

用 `McpScope.ConnectOverride`（`internal`）替换连接步骤，假连接器可驱动整条重建路径，不起进程、不连服务器。`SeedLoadedTools` 只能伪造「工具已经存在」，测不到重连。假连接器把使用的参数写进返回结果，并实现 `IAsyncDisposable` 以断言旧连接释放次数；`McpParameterSwitchTests.cs` 是范式。

**捷径（能编译，但是错的）**

| 捷径 | 后果 |
|---|---|
| 在宿主里把 `McpAgentToolkit.CreateTools()` 的结果手动塞进 agent 工具列表 | 未包装的一套（无编组、无预算、无回调），且与 provider 贡献的重名；框架并集不去重，模型收到两遍 |
| 在 `McpScope` 之外自己 `new McpClient` 连服务器 | 不进 `_loadedToolSets`，`LoadedTools`、`BuildInventoryBlock()`、状态面板、卸载路径都看不见它 |
| 把拒绝实现成返回友好文本而不返回 `{"status":"error"}` 信封 | `TrackedAIFunction.Envelope` 是模型识别失败的约定；纯文本被当成功结果 |
| 在 `UpdateStatus` 里 await 别的东西 | 它设计成发起即忘且可短路，UI 上下文内外行为不同 |
| 让两个 provider 共用一个 scope 却不给每 scope 一个 `InstanceId` | 框架在 state key 冲突时抛（`McpScope.InstanceId` 注释），这是想要的失败 |
| 以为权限全给就不会问 | 规则层在权限位之上，`Ask` / `Deny` 规则照样拦 |
| 在 `McpScope` 设确认处理器后再交给 `WorkflowAgentScope.SetMcps` | `SetMcps` 无条件覆盖为 scope 的 `ResolveConfirmationAsync` |

---

## 七、调用面

- **管理写工具的自管路径没有真实宿主使用者**：demo 不让模型自己加服务器；`AgentHelper` 的 MCP 列表一次性预注册。`AddMcpServer` 完整路径与 `RemoveMcpServer` 只有测试覆盖。
- **改参数的两条路没有真实宿主使用者**：demo 通过 `SetServers` 一次性预注册（`AgentHelper.DemoMcpServers`），之后不改；动态切换由 `McpParameterSwitchTests` 与 `McpToolRefreshTests` 覆盖。
- `McpServerRunMode.Pip` / `Uvx` / `Dotnet` / `Exe` 在 demo 里没有实例；demo 只配 `Http` 与 `Npx`。
- `McpScope.SetMcpRoot` 仓库内无调用者；`.evn/mcp` 是默认根。
