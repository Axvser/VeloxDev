# VeloxDev.Cli.Test — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 基础功能 | 解析允许命令列表并归一化 | ParsesAndNormalizesAllowedCommandsOnce | 多个 allow-command | 归一化后集合正确 |
| 异常处理 | MCP 命令之外的 allow-command 被拒绝 | RejectsAllowCommandOutsideMcp | 非 MCP 命令 | 拒绝 |
| 基础功能 | 从插件清单读取允许命令 | ReadsAllowedCommandsFromTheManifest | 插件清单 | 读取允许命令 |
| 异常处理 | 非数组形式的允许命令清单被拒绝 | RejectsANonArrayAllowedCommandsManifest | 对象形式清单 | 拒绝 |
| 基础功能 | 解析 run 子命令与参数 | ParsesTheRunCommand | run 命令参数 | 选项解析正确 |
| 分支覆盖 | 重复与分号分隔的程序集合并 | ParsesRepeatedAndSemicolonSeparatedAssemblies | a;b 与重复 --assembly | 合并为一个列表 |
| 状态同步 | HTTP 令牌文件优先于环境变量 | HttpTokenFileWinsOverTheEnvironment | 文件 + 环境变量 | 使用文件令牌 |
| 异常处理 | HTTP 数值选项被校验 | HttpNumbersAreValidated | 非法数值 | 拒绝 |
| 异常处理 | HTTP 证书选项必须成对出现 | HttpCertificateOptionsMustAgree | 只给证书 | 拒绝 |
| 异常处理 | 签名验证要求同时启用还原 | SignatureVerificationRequiresRestore | 验证但无 restore | 拒绝 |
| 安全权限 | 拒绝面向更高协议的插件 | RejectsAPluginThatTargetsANewerProtocol | 高版本协议 | 拒绝 |
| 异常处理 | 循环依赖被拒绝 | RejectsADependencyCycle | A→B→A | 拒绝 |
| 状态同步 | 依赖排在依赖者之前 | OrdersDependenciesBeforeDependents | A 依赖 B | B 在 A 前 |
| 状态同步 | AddMany 注册完整集合 | AddManyRegistersACompleteCollection | 多个注册项 | 全部注册 |
| 分支覆盖 | 异步插件只走异步生命周期 | AsyncPluginUsesTheAsyncLifecycleOnly | 异步插件 | 只调用异步接口 |
| 状态同步 | 释放宿主时运行异步 Dispose | AsyncDisposeRunsWhenTheHostIsDisposed | Dispose | 异步释放被调用 |
| 集成验证 | Docker worker 在容器内运行 | WorkerRunsInsideAContainer | Docker 环境 | 工作进程位于容器内 |
| 状态同步 | 释放 worker 时删除容器 | DisposingTheWorkerRemovesTheContainer | Dispose | 容器被删除 |
| 基础功能 | 从配置目录加载宿主键并解析路径 | LoadsHostKeysAndResolvesPathsFromTheConfigDirectory | 配置文件 | 相对路径按配置目录解析 |
| 异常处理 | 未知或类型错误的键按名称拒绝 | UnknownOrMistypedKeysAreRefusedByName | 错误键 | 错误包含键名 |
| 集成验证 | 令牌文件热轮换且审计覆盖鉴权与调用 | TokenFileRotatesWithoutRestartAndAuditTrailCoversAuthAndCalls | 轮换令牌 | 无需重启且审计完整 |
| 安全权限 | 作用域令牌强制作用域、归属与可见性 | ScopedTokensEnforceToolScopesOwnershipAndVisibility | 受限令牌 | 越权调用被拒 |
| 安全权限 | 限流覆盖所有端点且失败登录按 IP 锁定 | RateLimitCoversEveryEndpointAndFailedLoginsLockOutPerIp | 多次失败登录 | IP 被锁定 |
| 安全权限 | OIDC JWT 授权作用域调用并拒绝坏令牌 | OidcJwtBearerAuthorizesScopedCallsAndRejectsBadTokens | JWT | 合法通过、非法拒绝 |
| 安全权限 | mTLS 要求可信客户端证书并携带身份 | MtlsRequiresATrustedClientCertificateAndCarriesItsIdentity | 客户端证书 | 缺失或不可信时拒绝 |
| 安全权限 | 非回环明文 HTTP 需要 TLS 或可信代理 | NonLoopbackPlainHttpNeedsTlsOrTrustedProxy | http://0.0.0.0 | 拒绝启动 |
| 安全权限 | 严格安全模式禁止命令行传递密钥 | StrictSecurityRejectsSecretsOnTheCommandLine | --token 明文 | 拒绝 |
| 异常处理 | 暂停的运行可恢复并完成 | APausedRun_CanBeResumed_AndCompletes | 暂停后恢复 | 运行完成 |
| 状态同步 | 停止的运行取消并从检查点继续 | AStoppedRun_EndsCancelled_AndContinuesFromItsCheckpoint | 停止后继续 | 取消后再续跑 |
| 异常处理 | 错误重定向从上游节点重跑并完成 | AnErrorRedirect_ReRunsFromTheUpstreamNodeAndCompletes | 错误重定向 | 从上游重跑完成 |
| 安全权限 | 未列入允许哈希的插件在加载前被拒绝 | AnUnlistedHashIsRefusedBeforeLoading | 未列哈希 | 拒绝加载 |
| 状态同步 | 插件拷贝写出自有副本且不锁源文件 | PrepareCopyWritesAnOwnedCopyAndLeavesTheSourceUnlocked | 插件 DLL | 源文件未锁定 |
| 安全权限 | 工作区外的允许清单被拒绝 | AnAllowlistOutsideTheWorkspaceIsRefused | 工作区外清单 | 拒绝 |
| 安全权限 | 要求签名时未签名的托管 DLL 被拒绝 | AnUnsignedManagedDllIsRefusedWhenASignerIsRequired | 无签名 DLL | 拒绝 |
| 基础功能 | 审计文件每次工具调用写一行 JSON | AuditFileReceivesOneJsonLinePerToolCall | 工具调用 | 写出一行 JSON |
| 安全权限 | 审计文件必须位于工作区内 | AuditFileMustStayInsideTheWorkspace | 工作区外路径 | 拒绝 |
| 基础功能 | 运行日志与失败写出转义 CSV | WritesLogsAndFailuresAsEscapedCsv | 日志与失败 | CSV 转义正确 |
| 基础功能 | 释放时杀死任务进程树 | WindowsJobObjectKillsTheTreeOnDispose | Dispose | 进程树被终止 |
| 基础功能 | 技能树安装并写入清单 | InstallsTheSkillsTreeAndWritesAManifest | 技能源 | 文件与清单写入 |
| 状态同步 | 第二次技能安装为最新状态 | ASecondRunIsUpToDate | 重复安装 | 报告 up-to-date |
| 状态同步 | 远端删除的文件在本地被移除 | RemovesFilesThatLeftTheRemoteTree | 远端删文件 | 本地同步删除 |
| 分支覆盖 | 保留清理选项时不删除陈旧文件 | NoCleanKeepsStaleFiles | --no-clean | 陈旧文件保留 |
| 状态同步 | 检查模式不写文件并报告待变更 | CheckModeWritesNothingAndReportsPendingChanges | --check | 无写入且报告变更 |
| 安全权限 | 拒绝不安全的远端相对路径 | RejectsUnsafeRemotePaths | ../escape.md | 拒绝 |
| 异常处理 | 无效清单按名称报告 | InvalidManifestIsReportedByName | 坏清单 | 错误包含清单名 |
| 基础功能 | 任务创建、列表、描述、重命名与删除 | CreatesListsDescribesRenamesAndDeletes | 任务管理命令 | 全流程成功 |
| 状态同步 | 相同 requestId 返回同一任务而不重复导入 | RequestIdReturnsTheSameTaskWithoutReimporting | 重复 requestId | 返回同一任务 |
| 安全权限 | 任务数量上限与路径逃逸被拒绝 | TaskLimitAndPathEscapeAreRefused | 超限与 ../ | 拒绝 |
| 安全权限 | 只读策略隐藏变更与管理工具 | ReadOnlyPolicyHidesMutatingManagementTools | read-only 策略 | 隐藏变更工具 |
| 集成验证 | 崩溃节点只杀死自己的 worker | CrashingNodeKillsOnlyItsWorker | 节点崩溃 | 其他 worker 存活 |
| 异常处理 | 挂起节点被调用超时杀死 | HangingNodeIsKilledByTheCallTimeout | 节点挂起 | worker 被终止 |
| 状态同步 | 同一任务同一时间只有一个写者 | OneWriterAtATime | 并发获取锁 | 仅一个成功 |
| 基础功能 | 生成唯一小写 UUIDv7 标识 | GeneratesUniqueLowercaseUuidv7Values | 多次生成 | 唯一且小写 |
| 安全权限 | 拒绝不安全或大写的任务标识 | RejectsUnsafeOrUppercaseIds | ../x 与 ABC | 拒绝 |
| 安全权限 | 导入拒绝允许根之外的来源 | ImportRejectsSourcesOutsideAllowedRoots | 根外路径 | 拒绝 |
| 状态同步 | 导入拷贝并计算哈希与快照校验 | ImportCopiesHashesAndSnapshotVerifies | 任务源 | 拷贝且哈希一致 |
| 安全权限 | 只读表面不包含任何变更或管理写工具 | ReadOnlySurfaceHasNoMutationOrManagementWrites | 只读策略 | 无写工具 |
| 安全权限 | 拒绝工具从表面与调用路径中移除 | DenyToolRemovesItFromTheSurfaceAndFromInvocation | deny 配置 | 工具不可见且不可调用 |
| 分支覆盖 | 允许工具列表作为白名单 | AllowToolIsAnAllowlist | allow 配置 | 仅白名单可见 |
| 并发竞态 | 并发创建任务生成唯一标识 | ConcurrentCreatesProduceUniqueIds | 并发创建 | 无重复 id |
| 并发竞态 | 同一任务的突发调用被串行化 | InvocationBurstOnOneTaskIsSerialized | 突发调用 | 调用串行执行 |
| 状态同步 | 第二个写者被任务锁拒绝 | SecondWriterIsRefusedByTheTaskLock | 第二写者 | 拒绝 |
| 状态同步 | 保存写入源并清除脏标记 | SaveWritesSourceAndClearsDirty | Save | 写入源且清脏 |
| 基础功能 | 模板列表报告已安装本地与最新版本 | ListReportsInstalledLocalAndLatestVersions | — | 列表完整 |
| 异常处理 | 存在本地挂载时检查失败 | CheckFailsWhenALocalMountExists | 本地挂载 | 检查失败 |
| 状态同步 | 安装先清理再执行 NuGet 安装 | InstallExecutesCleanupThenInstall | 安装 | 顺序为清理后安装 |
| 状态同步 | 已安装版本相同时更新跳过安装 | UpdateSkipsTheInstallWhenTheVersionMatches | 同版本 | 跳过安装 |
| 异常处理 | 未固定版本号的包被拒绝 | RejectsUnpinnedPackageVersions | 通配版本 | 拒绝 |
| 安全权限 | 归档清单不得逃出归档目录 | AManifestMayNotEscapeTheArchiveDirectory | ../manifest | 拒绝 |
| 异常处理 | 空归档被拒绝 | AnEmptyArchiveIsRefused | 空归档 | 拒绝 |
