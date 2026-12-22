# 已知坑

## 删除任务时不能持着自己的 `.lock`

`TaskStore.Delete` 先 `Acquire` 证明没有 writer，释放锁后再 `Directory.Delete` / `Directory.Move`。Windows 上持有 `.lock` 删除会先删掉 `.task.json` 和 `source/`，留下只有 `.lock` 的僵尸目录。

## 表面哈希不一致

模板会话和 worker 必须用同一 CLI、同一 host 参数构建。`TaskRegistry` 在握手时比较 `surfaceHash`；不一致时拒绝任务而不是让模型按错误 schema 调用。改工具/参数时同步检查 `TaskWorkerHost.BuildOptions` 与 `TaskWorkerSettings.WorkerHostArguments`。

## `.surface` 临时归档放在 workspace

`TaskMcpHost.BuildSurfaceAsync` 用 `<workspace>/tasks/.surface/` 写临时空归档。MCP 客户端启动子进程时可能替换 `TEMP`，`Path.GetTempPath()` 不保证可写；`.surface` 以点开头，`TaskStore.List` 会跳过它。

## 任务 manifest 里不能出现 `"rootType": null`

`WorkflowArchive.ReadManifest` 见到 `rootType` 属性就要求它是字符串；JSON `null` 会抛 `'rootType' must be a string`。生成 skeleton manifest 时必须省略该字段，而不是写 null。

## 保存与脏标记

活状态只在 worker 内存；`SaveArchive` 才写 `source/workflow.vxwf`。`TaskWorkerHost` 只在 `SaveArchive` 成功且不是 error envelope、不是 dryRun 时更新 `.task.json` revision/hash；失败不能清 dirty。

## worker 的 stdout 是控制协议

`TaskWorkerHost` 启动后向 stdout 写一条 `ready` 帧，stdout 只用于这一帧；日志走 stderr。节点代码写 stdout 会破坏路由器读取 ready 帧或 worker 日志。

## Docker 控制通道

`DockerSandbox` 把任务目录挂到 `/workspace/tasks/<id>`，用 loopback TCP + token 作控制通道，因此使用 bridge 网络。`--network none` 与发布端口不兼容；要网络隔离需要非 TCP 控制通道。容器内不能出现宿主 allowlist/signer 路径。

## 锁与文件系统

`.lock`、原子写和 `Directory.Move` 只保证本地文件系统；SMB/NFS/部分 Docker bind mount 的语义不可靠。测试与 doctor 应在 workspace 上做一次锁+rename 自检。

## 任务 worker 必须从 CLI 程序集启动

`TaskWorkerClient.WorkerCommand` 用 `typeof(TaskWorkerClient).Assembly.Location` 启动 `dotnet <veloxdev.dll> taskworker`，不能用 `Environment.ProcessPath`。路由器嵌在测试宿主或别的进程时，后者会启动错误的可执行文件。

## worker 返回的 JSON 字符串要解包

`TaskWorkerHost.ResultText` 对 `JsonElement` 的字符串值取 `GetString()`。直接 `JsonSerializer.Serialize` 会让 MCP 客户端收到带引号的 JSON 字符串，`status`/`outcome` 无法解析。

## TaskRegistry 统一包装 worker 失败

worker 退出时 `TaskWorkerClient` 的读取可能抛 `IOException`。`TaskRegistry` 把它包成 `TaskStoreException`、清理 slot 并计入熔断，调用方只处理一种失败类型。

## host config 的路径相对配置文件

`HostConfig.Load` 用 `Path.GetFullPath(value, directory)` 解析 `workspace`、`importRoots`、`httpTokenFile`、证书和 plugin allowlist；命令行路径仍相对 cwd。不要把配置里的相对路径按进程 cwd 解释。

## 新增管理工具默认落 admin 作用域

`TaskMcpHost.AdminRequiredScope` 只对 read-only 工具给 `read`、对 `CreateTask`/`CloseTask` 给 `write`，其余名称一律 `admin`。新管理工具未补映射时，只持 `read`/`write` 的令牌调用会得到 `denied`。

## HTTP 模式审计默认开启且失败会让调用失败

`TaskMcpHost.CreateAudit` 在 HTTP 模式默认写 `<workspace>/audit/audit.jsonl`，stdio 仅在显式 `--audit-file` 时启用。追加失败抛错，任务工具包装返回 `Audit log write failed` 结果，管理工具包装或异常路径抛 `AuditWriteException`；目标路径不可写时每个调用都会显式失败。

## 非 loopback 明文 HTTP 需要 TLS 或声明受信任代理

`CliOptions.Parse` 拒绝非 loopback 且无 `--http-cert`/`--http-cert-pem` 的明文绑定，除非给了 `--http-trusted-proxy`；`X-Forwarded-Proto`/`X-Forwarded-For` 只对 `TrustedProxySet` 里的 TCP 对端生效，`--strict-security` 还要求转发协议是 https。`/health`、`/ready` 跳过严格协议检查以兼容探针。

## 任务列表与资源都要按属主过滤

`TaskAdminTools.ListTasks`/`WorkspaceInfo` 与 `TaskResources.Tasks`/`Workspace` 各自用 `CanSee` 按 `CliPrincipalContext.Effective` 过滤；新增任务列表出口漏过滤会让非 admin 主体看到他人任务。属主检查用 `TaskAccess.CheckTaskOwner`，缺属主的任务对所有主体可见。

## mTLS 客户端证书在握手阶段校验

`CredentialStore.ValidateClientCertificate` 由 Kestrel 的 `ClientCertificateValidation` 调用：有显式证书列表时要求指纹命中，链校验用 `--http-client-ca` 作为自定义信任根并强制 clientAuth EKU，`RevocationMode` 为 `NoCheck`。认证阶段只按已验证证书映射主体与作用域，不重复链校验。

## PEM 全链与证书热加载

`ReloadingCertificateProvider` 读取 PEM 中所有 `CERTIFICATE` 块（叶证书在前）与 PKCS#12 集合，把非叶、非自签证书放进链。Kestrel 的 `ServerCertificateSelector` 不携带 `ServerCertificateChain`，所以 `TaskMcpHost` 使用静态 `ServerCertificate`/`ServerCertificateChain`，证书文件变化时重建 `WebApplication` 重启 HTTPS 监听器；`TaskStore`、`TaskRegistry` 与审计对象在循环外保留，MCP 会话断开重连。测试证书缺 SKI/AKI 时 Windows 的 `SslStream` 不发送中间证书。
