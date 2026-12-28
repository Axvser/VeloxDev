# VeloxDev.Extensions.Test — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 基础功能 | 文件配置存储默认路径位于应用基目录 | FileStore_DefaultPath_IsUnderTheApplicationBase | — | 路径位于基目录下 |
| 状态同步 | 权限与规则经文件存储往返持久化 | FileStore_RoundTripsPermissionsAndRules | 权限与规则 | 读回一致 |
| 备选流程 | 作用域从 DI 存储加载并写回后续变更 | Scope_LoadsFromDiStore_AndPersistsLaterChanges | DI 存储 | 加载并持久化 |
| 基础功能 | 对象工具注册时统一使用共享包装器 | CreateTools_RegistersEveryToolWithTheSharedWrapper | 目标类型 | 每个工具均已注册 |
| 异常处理 | 调用次数超限时拒绝而非抛异常 | MaxToolCalls_RefusesRatherThanThrows | 超过上限 | 返回拒绝结果 |
| 异常处理 | 抛异常的工具转换为错误结果 | ThrowingTool_BecomesAnErrorResult | 工具抛异常 | 返回错误结果 |
| 状态同步 | 会话注入的观察者收到管线事件 | Observer_ReceivesPipelineEvents | 注册观察者 | 收到事件 |
| 基础功能 | 会话拦截器改写入站消息 | Interceptor_RewritesInboundMessages | 拦截器 | 消息被改写 |
| 状态同步 | 推理内容跨更新合并进一个转录条目 | Reasoning_AccumulatesInOneEntry_AcrossUpdates | 推理流 | 合并为单一条目 |
| 分支覆盖 | 非推理模型不产生推理条目 | AModelThatDoesNotReason_ProducesNoReasoningEntry | 无推理流 | 无推理条目 |
| 状态同步 | 工具调用之后的文本开启新条目 | TextAfterAToolCall_StartsANewEntry_InsteadOfBeingDropped | 工具调用 + 文本 | 生成新文本条目 |
| 并发竞态 | MCP 配置变化在下一次调用时重建连接 | AChangedConfiguration_RebuildsOnTheNextCall | 配置变更 | 下一次调用重建 |
| 并发竞态 | 与重建竞争的调用共享同一个连接 | CallsThatRaceARebuild_ProduceOneConnection | 并发调用 | 只建一个连接 |
| 异常处理 | 不可达配置保留当前可用连接 | AConfigurationThatCannotBeReached_LeavesTheWorkingConnectionInPlace | 坏配置 | 原连接保留 |
| 基础功能 | 卸载已知错误服务器报告成功并保留注册 | UnloadMcpServer_OnAKnownErrorServer_ReportsOkAndKeepsRegistration | 错误服务器 | 返回 ok 且注册保留 |
| 分支覆盖 | 卸载未知服务器报告未找到且不改状态 | UnloadMcpServer_OnAnUnknownServer_ReportsNotFoundWithoutMutation | 未知服务器 | 返回 not found |
| 基础功能 | 内嵌源发现全部随包技能 | EmbeddedSource_DiscoversEveryShippedSkill | 内嵌技能源 | 全部技能被发现 |
| 备选流程 | 禁用技能从块中省略并在启用后恢复 | EmbeddedBlock_OmitsADisabledSkillAndRestoresItOnReEnable | 禁用一个技能 | 省略后恢复 |
| 状态同步 | 技能刷新保留启用开关 | Refresh_PreservesEnabledFlags | Refresh | 开关保持不变 |
| 基础功能 | 技能工具集注册四个技能工具 | CreateTools_RegistersTheFourSkillTools | — | 注册四个工具 |
| 异常处理 | 加载未知技能返回可操作的错误 | LoadSkill_UnknownName_IsAnActionableError | 未知技能名 | 错误包含可操作提示 |
| 安全权限 | 文件技能读取资源时拒绝路径逃逸 | ReadSkillResource_FileSkill_ReturnsTheResourceAndRefusesEscapes | ../outside.md | 拒绝读取 |
| 并发竞态 | 多个子代理同时在途运行 | SeveralChildren_AreInFlightAtOnce | 多个子代理 | 执行区间重叠 |
| 异常处理 | 等待超时时说明并保留子代理运行 | AWaitThatTimesOut_SaysSoAndLeavesThemRunning | 超时等待 | 仍在运行 |
| 异常处理 | 取消子代理记为取消而非失败 | CancellingAChild_ReadsAsCancelled_NotAsFailed | 取消 | 状态为取消 |
| 状态同步 | 子代理调用计入根调用账本 | AChildsCalls_AreCountedOnTheRootsLedger | 子代理调用 | 根账本累加 |
| 状态同步 | 根调用上限穿透兄弟而不动子自身份额 | TheRootsCap_BitesThroughASibling_NotThroughTheChildsOwnShare | 预算配置 | 根上限生效 |
| 基础功能 | 授予的技能传给子代理而拒绝的不可达 | AGrantedSkill_ReachesTheChild_AndADeniedOneDoesNot | 技能授权列表 | 授予可达、拒绝不可达 |
| 边界条件 | 空技能列表不授予技能并移除技能工具 | AnEmptySkillList_GrantsNone_AndTakesTheSkillToolsWithThem | 空列表 | 无技能且无技能工具 |
| 安全权限 | 隐藏权限要求被拒绝且不暴露 | HiddenRequirement_IsDeniedAndNeverExposed | Hidden 权限 | 拒绝且不在表面出现 |
| 分支覆盖 | 拒绝规则压过允许规则适用于所有权限集 | DenyRuleBeatsAllowAndHoldsForEveryPermissionSet | Deny + Allow | 始终拒绝 |
| 状态同步 | 会话中切换权限作用于下一次调用 | PermissionsSwitchMidSession_GovernsTheVeryNextCall | 切换权限 | 下一次调用生效 |
| 基础功能 | ArrangeLayout 应用树注册的布局求解器 | ArrangeLayout_AppliesTheRegisteredSolution | 布局工具调用 | applied 为真且节点移动 |
| 备选流程 | 布局工具使用注册求解器与默认选项 | ArrangeLayout_UsesTheSolverRegisteredOnTheTreeWithDefaultOptions | 自定义求解器 | 求解器被调用且选项默认 |
| 分支覆盖 | 布局工具分类只包含 ArrangeLayout | LayoutCategory_HasOnlyArrangeLayout | — | 只有一个工具 |
| 状态同步 | 枚举节点选择器类型往返保留 | TreeWithEnumNode_RoundTripsSelectorType | 枚举选择器节点 | 选择器类型保留 |
| 状态同步 | 视口偏移不被布局更新清零并经保存往返 | TreeWithAViewport_RoundTripsItsViewportOffset | 带视口偏移的树 | 偏移往返保留 |
| 状态同步 | 连线映射的嵌套容器往返保留 | TreeWithAConnection_RoundTripsItsLinksMap | 含连线树 | 往返一致 |
| 状态同步 | 缩放后保存仍保持世界坐标锚点与尺寸 | TreeZoomedBeforeSave_NodesVisibleAfterRoundTrip | 缩放后的树 | 节点仍可见 |
| 状态同步 | Agent 工具保存再加载得到同一棵树 | AgentTools_RoundTripTheWholeTree | 序列化/加载工具 | 树一致 |
| 并发竞态 | 写操作持有门时查询等待 | Query_WaitsWhileAWriteHoldsTheGate | 写操作持门 | 查询挂起直到释放 |
| 分支覆盖 | 多个查询之间互不等待 | Queries_DoNotWaitForEachOther | 两个查询 | 并行完成 |
| 并发竞态 | 失败的查询仍把树标记为脏 | FailedCall_MarksTheTreeDirty | 失败调用 | 树标记为脏 |
| 状态同步 | 注册工具跨 await 保持调用上下文 | RegisteredTool_StaysOnTheContextAcrossAnAwait | 注册工具 | 线程上下文不变 |
| 并发竞态 | 挂起的确认门等待期间保持上下文 | RegisteredTool_StaysOnContextAcrossASuspendingConfirmationGate | 确认门 | 上下文不变 |
| 基础功能 | 校验工作流把环报告为错误 | ValidateWorkflow_ReportsACycleAsAnError | 含环图 | 报告 error |
| 状态同步 | 加载工作流使用宿主加载器并触发树变更 | LoadWorkflow_UsesTheHostLoader_AndRaisesTreeChanged | 自定义加载器 | 使用加载器并触发变更 |
| 并发竞态 | 并发读取变更恰好一个返回完整 | ConcurrentChangeReads_SerialiseSoExactlyOneReturnsFull | 两个并发读者 | 仅一个得到完整结果 |
| 状态同步 | 仪表盘列出全部工作流工具与四个技能工具 | Create_ListsEveryWorkflowTool_AndTheFourSkillTools | — | 工具清单完整 |
| 分支覆盖 | 取消勾选工具从回合工具集移除并可恢复 | UncheckingATool_TakesItOutOfTheTurnToolSet_AndRestores | 切换勾选 | 移除后再恢复 |
| 安全权限 | 被拒绝工具上报模型且不计入调用次数 | ARefusedTool_IsReportedToTheModel_AndDoesNotCountAsACall | 被拒工具 | 上报且不计数 |
| 状态同步 | 工具调用从 JSON 结果解析状态 | ToolCall_ParsesStatusOutOfTheResult | JSON 结果 | 状态被解析 |
| 状态同步 | 非 JSON 工具结果不抛异常 | ToolCall_WithANonJsonResult_DoesNotThrow | 纯文本结果 | 不抛异常 |
| 异常处理 | 流式跨更新拆分的信封仍合成一个调用 | Streaming_SplitAcrossUpdates_StillProducesOneCall | 两段分片 | 生成一个调用 |
| 分支覆盖 | 流末尾损坏的信封被丢弃 | Streaming_ABrokenEnvelopeAtEndOfStream_IsDropped | 半截信封 | 不生成调用 |
| 状态同步 | 整树序列化与冻结金文件一致 | AWholeTree_MatchesItsGoldenFile | 金样 tree.json | 字节一致 |
| 状态同步 | 生成序列化器往返整树 | TheTreeRoundTripsThroughTheGeneratedSerializer | 工作流树 | 往返一致 |
| 状态同步 | 非有限数序列化为字符串 | ANonFiniteNumber_IsWrittenAsAString | NaN 与 Infinity | 写成字符串 |
| 状态同步 | 忽略字段选项不移入文档成员 | IgnoreField_LeavesTheMemberOutOfTheDocument | IgnoreField 标注 | 文档不含该成员 |
| 异常处理 | 反序列化空内容被拒绝 | DeserializingNothing_IsRefused | 空内容 | 拒绝反序列化 |
| 状态同步 | 压缩与缩进输出只差空白 | CompactAndIndented_DifferOnlyInWhitespace | 同一对象 | 仅空白差异 |
| 并发竞态 | 多线程同时读写注册表始终看到完整表 | ManyThreads_ReadTheRegistryAtOnceAndAlwaysSeeAWholeTable | 多线程 | 无异常且结果完整 |
| 兼容性 | 无模式旧检查点按 Pnfj 载入 | ALegacyCheckpointWithoutMode_LoadsAsPnfj | 无版本号 JSON | 默认模式 |
| 状态同步 | 文件检查点存储跨实例保持位置 | FileCheckpointStore_KeepsThePlace_AcrossInstances | 两个实例 | 位置一致 |
| 集成验证 | Demo 图的脚本遵循 Helper 约定 | TheGraphsScripts_HonourTheConventionsTheHelperImplements | Demo 图 | 约定成立 |
| 状态同步 | 分叉克隆控制器与计时器及配置连线 | Fork_ClonesControllerAndTimer_WithConfigurationAndLink | 选中节点 | 克隆配置与连接 |
| 备选流程 | 组框拖动跨刷新复用同一组 | NodeSelection_GroupFrameDrag_ReusesTheGroupAcrossFlushes | 拖动组框 | 复用组对象 |
