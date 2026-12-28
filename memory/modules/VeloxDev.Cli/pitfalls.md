# 已知坑

## 删除任务时不能持着自己的 `.lock`

`TaskStore.Delete` 先 `Acquire` 证明没有 writer，立即 `Dispose` 锁，再 `Directory.Delete` / `Directory.Move`。Windows 上持有 `.lock` 删除会先删掉 `.task.json` 和 `source/`，留下只有 `.lock` 的僵尸目录。

## 表面哈希不一致

模板会话与 worker 必须同 CLI 版本、同 host 参数构建。`TaskRegistry.EnsureClientAsync` 比较 `client.SurfaceHash` 与路由器 `_surface.Hash`，不一致就释放 worker 并抛 `TaskStoreException`。worker 的 host 参数来自 `TaskRuntimeOptions.WorkerHostArguments`；manifest 的 `allowExecution`/`allowedCommands` 也会并入 `WorkflowSession`，超出 host 工具面时哈希分叉。

## `.surface` 临时归档放在 workspace

`TaskMcpHost.BuildSurfaceAsync` 用 `<workspace>/tasks/.surface/` 写临时空归档。MCP 客户端启动子进程时可能替换 `TEMP`，`Path.GetTempPath()` 不保证可写；`.surface` 以点开头，`TaskStore.List` 跳过它。

## 任务 manifest 里不能出现 `"rootType": null`

`WorkflowArchive.ReadManifest` 见到 `rootType` 属性就要求它是非空字符串；JSON `null` 或空串抛 `InvalidDataException`。生成 skeleton manifest 时省略该字段，而不是写 null。

## 保存与脏标记

活状态只在 worker 内存；`SaveArchive` 才写 `source/workflow.vxwf`。`TaskWorkerHost` 只在 `SaveArchive` 成功且非 error envelope、非 dryRun 时更新 `.task.json` revision/hash 并清 dirty；失败保持 dirty。

## worker 的 stdout 是控制协议

`TaskWorkerHost` 启动后向 stdout 写一条 `ready` 帧（`WorkerProtocol.WriteAsync(Console.OpenStandardOutput(), …)`），stdout 只用于这一帧；日志走 stderr。节点代码写 stdout 会破坏路由器读取 ready 帧或 worker 日志。

## Docker 控制通道

`DockerSandbox` 把任务目录挂到 `/workspace/tasks/<id>`，用 loopback TCP + token 作控制通道，使用 bridge 网络。`--network none` 与发布 TCP 控制端口不兼容；要网络隔离需要非 TCP 控制通道。容器内不出现宿主 allowlist/signer 路径。

## 锁与文件系统

`.lock`、`AtomicFile` 和 `Directory.Move` 只保证本地文件系统；SMB/NFS/部分 Docker bind mount 语义不可靠。`TaskDoctor` 在 workspace 上跑 `atomic-write`（同目录替换）与 `file-lock`（独占锁）自检并报告 error/warn。

## 任务 worker 必须从 CLI 程序集启动

`TaskWorkerClient.WorkerCommand` 用 `typeof(TaskWorkerClient).Assembly.Location` 启动 `dotnet <veloxdev.dll> taskworker`，不用 `Environment.ProcessPath`；路由器嵌在测试宿主时后者会启动错的 exe。

## worker 返回的 JSON 字符串要解包

`TaskWorkerHost.ResultText` 对 `JsonElement` 的字符串值取 `GetString()`，其余对象取 `GetRawText()`；直接 `JsonSerializer.Serialize` 会让 MCP 客户端收到带引号的 JSON 字符串，`status`/`outcome` 无法解析。

## TaskRegistry 统一包装 worker 失败

worker 退出时 `TaskWorkerClient` 的读取可能抛 `IOException`；`TaskRegistry.InvokeAsync` 的 `catch (Exception)` 统一包成 `TaskStoreException`，递增 `Failures` 并在达到 `MaxFailures` 时置 `Faulted`（30 秒后重试），调用方只处理一种失败类型。

## host config 的路径相对配置文件

`HostConfig.Load` 用 `Path.GetFullPath(value, directory)` 解析 `workspace`、`importRoots`、`httpTokenFile`、证书和 plugin allowlist；命令行路径仍相对 cwd。

## 新增管理工具默认落 admin 作用域

`TaskMcpHost.AdminRequiredScope` 对 read-only 工具给 `read`、对 `CreateTask`/`CloseTask` 给 `write`，其余名称落 `admin`；未补映射的新管理工具，只持 `read`/`write` 的令牌调用得到 `denied`。

## HTTP 模式审计默认开启且失败会让调用失败

`TaskMcpHost.CreateAudit` 在 HTTP 模式默认写 `<workspace>/audit/audit.jsonl`，stdio 仅在显式 `--audit-file` 时启用。追加失败抛错；包装器在正常返回路径返回 `Audit log write failed` 结果，`TaskScopedAIFunction` 在异常路径抛 `AuditWriteException`，`AuthorizedAIFunction` 在异常路径重新抛出原异常。目标路径不可写时每个调用显式失败。

## 非 loopback 明文 HTTP 需要 TLS 或声明受信任代理

`CliOptions.Parse` 拒绝非 loopback 且无 `--http-cert`/`--http-cert-pem` 的明文绑定，除非给了 `--http-trusted-proxy`；`X-Forwarded-Proto`/`X-Forwarded-For` 只对 `TrustedProxySet` 里的 TCP 对端生效，`--strict-security` 要求非 loopback 绑定 HTTPS。`/health`、`/ready` 跳过严格协议检查以兼容探针。

## 任务列表与资源都要按属主过滤

`TaskAdminTools.ListTasks`/`WorkspaceInfo` 与 `TaskResources.Tasks`/`Workspace` 各自用 `CanSee` 按 `CliPrincipalContext.Effective` 过滤；漏过滤会让非 admin 主体看到他人任务。属主检查用 `TaskAccess.CheckTaskOwner`，缺属主的任务对所有主体可见。

## mTLS 客户端证书在握手阶段校验

`CredentialStore.ValidateClientCertificate` 由 Kestrel 的 `ClientCertificateValidation` 调用：显式证书列表存在时要求指纹命中；链校验用 `--http-client-ca` 作为自定义信任根（`X509ChainTrustMode.CustomRootTrust`），强制 clientAuth EKU，`RevocationMode = NoCheck`。认证阶段 `PrincipalFromCertificate` 只按已验证证书映射主体与作用域，不重复链校验。

## PEM 全链与证书热加载

`ReloadingCertificateProvider` 读取 PEM 中所有 `CERTIFICATE` 块，叶证书由 `CreateFromPemFile` 取，其余非自签去重进链；PKCS#12 取带私钥者为叶，其余非自签去重进链。Kestrel 的 `ServerCertificateSelector` 不携带 `ServerCertificateChain`，`TaskMcpHost` 使用静态 `ServerCertificate`/`ServerCertificateChain`，证书文件时间戳变化（`WaitForChangeAsync` 200ms 轮询）时重建 `WebApplication` 重启 HTTPS 监听器；`TaskStore`、`TaskRegistry` 与审计对象在循环外保留，MCP 会话断开重连。测试证书缺 SKI/AKI 时 Windows 的 `SslStream` 不发送中间证书（实测观察，构造测试证书时带上扩展）。

## 测试密钥文件与证书的平台差异

`SecretFiles.EnsurePrivate`（`HttpSecurity.cs`）在非 Windows 上拒绝组/其他用户可读的 token/credentials 文件：strict 抛 `CliUsageException`（服务起不来），非 strict 只警告。测试写这类文件用 `CliTestProcess.WriteSecretFile` 设成 0600。`CliTestCertificates` 的测试证书在 macOS 不能用 `X509KeyStorageFlags.EphemeralKeySet`（`PlatformNotSupportedException`），按 OS 选标志（macOS 去掉该位）。
macOS 的 `SslStream` 走 AppleCrypto/SecureTransport，最高 TLS 1.2；`TlsMinimumVersionRejectsOlderProtocols` 在 macOS `Assert.Inconclusive`。

## 内嵌 skills 的换行要归一

Windows 检出把 `skills/**` 写成 CRLF；`BundledSkills.NormalizeLineEndings` 在读取时归一为 LF。不归一的话，内嵌来源与 GitHub raw 来源逐字节不同，切换来源后 `skills check` 会把所有文件都判为已改。
