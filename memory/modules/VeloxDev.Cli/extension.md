# VeloxDev.Cli — 扩展

> 代码：`Src/Cli/VeloxDev.Cli/`。架构与不变量见 [architecture.md](architecture.md)。

## 一、加一个任务管理工具

1. 在 `TaskAdminTools` 加一个带 `[McpServerTool(Name = …)]` / `[Description]` 的 public 方法；
2. 返回值按 `{"status":"ok"|"error"}` 约定序列化；
3. `TaskMcpHost.CreateAdminTools` 反射注册并包上 `AuthorizedAIFunction`；在 `TaskMcpHost.AdminRequiredScope` 按语义指派 `read`/`write`/`admin`（readOnly 属性 → `read`；`CreateTask`/`CloseTask` → `write`；其余落 `admin`）；
4. 带 `taskId` 参数的工具由 `AuthorizedAIFunction` 先做 `TaskAccess.CheckTaskOwner`；需要过滤列表/计数时在方法内读取 `CliPrincipalContext.Effective`，参考 `ListTasks` 与 `WorkspaceInfo`。

**错的做法**：把它注册成 `TaskScopedAIFunction`，或让任务内容决定它是否出现。任务工具面必须由 host 配置固定；也不要绕过 `AuthorizedAIFunction` 直接注册方法，那会让作用域、属主与审计全部失效。

## 二、加一种认证方式或工具作用域

1. 新凭据来源在 `CredentialStore.CreateAsync` 装载、在 `Authenticate` 的分支里产出 `CliPrincipal(subject, authMethod, scopes)`；文件型凭据要能热重载（`ReloadCredentialsFile`），失败保留上一份有效集合；
2. 对应的 CLI 选项与 host config 键同步进 `CliOptions`、`HostConfig.KnownKeys`、`TaskRuntimeOptions.ConfigHostArguments`；
3. 认证失败返回稳定的 reason 字符串（写进 `CliAudit.AuthFailure`，不写原始令牌）；
4. 新作用域先加入 `ToolScopes.All` 与 `CredentialFile` 解析（`ReadScopes` 校验），再到 `TaskAccess.RequiredScope`（任务工具）与 `TaskMcpHost.AdminRequiredScope`（管理工具）落映射；
5. 来源是 JWT 时用 `JwtAuthenticator`，只有 RS/PS/ES 算法在 `AllowedAlgorithms`；JWKS 的 kid 轮换依赖 `NeedsKeyRefresh` 刷新。

**错的做法**：在工具方法里直接读 `HttpContext` 或重解析 `Authorization`。身份只经 `CliPrincipalContext` 传递（`AsyncLocal` + `HttpContext.Items[HttpHosting.PrincipalItemKey]`）；stdio 与离线 CLI 是 `CliPrincipal.Local`（全部作用域）。反代头也只信 `TrustedProxySet` 里的对端。

## 三、加一个受信任代理或 TLS 行为

受信任代理由 `TrustedProxySet.Parse` 解析并在 `TaskMcpHost.RunHttpAsync` 注入；`X-Forwarded-For`/`X-Forwarded-Proto` 只在 TCP 对端属于该集合时被采信，`HttpHosting.IsPublicPath` 的 `/health`、`/ready` 跳过严格协议检查。TLS 证书由 `ReloadingCertificateProvider` 按文件时间戳热加载（`WaitForChangeAsync` 轮询 200ms），加载失败保留当前证书；`TaskMcpHost` 用静态 `ServerCertificate`/`ServerCertificateChain`，证书变化时重建 `WebApplication` 重启 HTTPS 监听器。新增协议校验放在 `TaskMcpHost` 的认证中间件之前，不要绕过 `HttpHosting.IsPublicPath`。

## 四、加一个任务级图工具

1. 工具实现放在 `VeloxDev.Extensions.Agent` 的 `WorkflowAgentToolkit`（见该模块的 `extension.md`）；
2. `TaskToolCatalog.Build` 从模板会话 `WorkflowSessionHost.CreateToolFunctions` 自动发现，再合并 `ArchiveTools`、`ExecutionEnabled` 时的 `RedirectTools`、`MetricsEnabled` 时的 `MetricsTools`；`TaskToolCatalog.Excluded` 排除 `LoadArchive`/`LoadAssemblies`/`LoadWorkflow`/`LoadWorkflowFromFile`/`SaveWorkflowToFile`；
3. 模板与 worker 必须在同一 CLI 版本、同一 host 参数下构建；worker 握手比较 `surfaceHash`，不一致会拒绝；
4. 新增类别/条件工具时，同时检查 `TaskWorkerHost.BuildOptions` 是否把对应 host 参数传给了 worker（`TaskRuntimeOptions.WorkerHostArguments`），以及 `WorkflowSession.GetCapabilities` 是否同步描述。

**错的做法**：在路由器里直接实现图工具，或按任务动态注册工具。前者绕过 Agent 的工具治理，后者破坏静态工具面。

## 五、加一个 host config 键

1. `HostConfig.KnownKeys` 加键名，`HostConfig` 加属性；
2. `HostConfig.Load` 用 `ReadString/ReadInt/ReadBool/ReadStrings` 读取并校验；路径字段必须走 `ResolvePath`（相对配置文件目录，不按进程 cwd）；
3. `TaskRuntimeOptions.ConfigHostArguments` 把键翻译成 `CliOptions` 参数；只影响 worker 的键补进 `TaskRuntimeOptions.WorkerHostArguments`；
4. `HostConfigTests` 加合法值、类型错误、路径解析和 CLI 覆盖；
5. 只允许宿主运行参数；配置文件不命名 archive/manifest/组件程序集，token 用 `httpTokenFile`（没有内联 token 字段）。

**错的做法**：让配置文件携带归档或程序集路径，或把 token 明文放进 `httpToken`。

## 六、加一个 host 参数

1. `TaskRuntimeOptions.Parse` 加分支；决定它是路由器参数、worker 参数，还是两者都要；
2. 影响工具面的参数（如 `--allow-execution` / `--allow-command` / `--read-only`）必须同时进入模板会话与 worker 的 `TaskWorkerSettings.WorkerHostArguments`；
3. 只影响传输/路由器的不必传给 worker；
4. 补 `CliOptions.Usage` 与 `TaskCli.UsageText`（如适用）。

**错的做法**：只改路由器或只改 worker。表面哈希或行为会分叉，worker 在握手时被拒绝或工具调用缺能力。另：任务 manifest 的 `allowExecution`/`allowedCommands` 也会进 worker 会话（`WorkflowSession`），但路由器模板没有 manifest；manifest 声明超出 host 工具面的能力会触发 `surfaceHash` 不一致。

## 七、加一个 Sandbox 后端

1. `Src/Cli/VeloxDev.Cli.Sandbox/SandboxModel.cs` 的 `SandboxKind` 加成员，`SandboxFactory.Create` 加分支；
2. 实现 `IWorkerSandbox.StartAsync`，返回 `IWorkerSandboxProcess`（通常包 `WorkerSandboxProcess`）；清理顺序是**先杀进程树，再清 cgroup/容器**（`WorkerSandboxProcess.DisposeAsync`）；
3. Windows 用 Job Object，Linux 用 cgroup v2，macOS 用 rlimit；无能力时退 `BestEffort` 并在描述里说清；
4. `TaskRuntimeOptions.ParseSandbox` 接受新名字（`auto`/`native`/`windows`/`docker`/`best-effort`）；`TaskWorkerClient` 只在 Docker 下构造并挂载 `ContainerArguments`。

**错的做法**：在 worker 内声称有硬内存限制却只设 `DOTNET_GCHeapHardLimit`；它只限托管堆。进程外资源必须由 OS 后端或容器限制。

## 八、改任务目录/元数据

1. `TaskMetadata`（`Src/Cli/VeloxDev.Cli.Tasks/TaskMetadata.cs`）加字段并考虑 `Schema`（当前 `CurrentSchema`；未知版本被 `ValidateMetadata` 拒绝）；
2. `TaskStore.ValidateMetadata` 校验路径与值；
3. `TaskDirectory.Read/Write` 与 `TaskImporter` 同步；
4. `TaskStore.List` 仍只扫描 `tasks/*/.task.json`（跳过点开头目录），不要新增根注册表；
5. 任务管理工具/CLI 输出与 `TaskSummary.Owner` 过滤同步。

**错的做法**：在 workspace 根新增索引文件来「加速列表」。它会把单一损坏点带回来；扫描 `tasks/*/.task.json` 是设计的一部分。

## 九、原生工具/插件

节点库仍实现 `ICliPlugin`；worker 在反序列化前由 `CliPluginHost.Create` attach 服务 root。程序集由 `TaskAdminTools` / `TaskCli` 在导入时经 `PluginTrustPolicy`（`--plugin-allowlist` / `--plugin-signer`）校验并复制；worker 只接收任务目录，不接收宿主 allowlist/signer 路径。

**错的做法**：把 allowlist 路径传进 Docker 容器或让 worker 直接读 workspace 外的源 DLL；两者都会破坏隔离或路径约束。

## 十、联动清单

| 位置 | 为什么 |
|---|---|
| `TaskToolCatalog` / `TaskWorkerHost` | 工具面必须同源、同哈希 |
| `TaskMcpHost` | 管理工具与任务工具的注册、传输、作用域映射 |
| `HttpSecurity.cs` | 凭据、OIDC、mTLS、代理、限流、审计、TLS 重载 |
| `TaskRegistry` / `TaskWorkerClient` | worker 生命周期、超时、熔断 |
| `TaskAdminTools` / `TaskResources` | 任务属主可见性过滤 |
| `VeloxDev.Cli.Tasks` | 目录/元数据/导入/快照（含 `TaskMetadata.Owner`） |
| `VeloxDev.Cli.Sandbox` | 平台限制与进程树 |
| `skills/veloxdev-use-workflow-cli/` | agent 操作面必须与工具名/语义一致 |
