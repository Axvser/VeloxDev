# VeloxDev.Core.Test — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 基础功能 | 零时长动画立即完成并采样一次 | DurationZero_JumpsToEnd_AndCompletes | TimeSpan.Zero | 动画跳到终点并完成 |
| 分支覆盖 | 零时长自动反向动画停在起点 | DurationZero_AutoReverse_EndsAtStart | AutoReverse + TimeSpan.Zero | 结束状态停在起点 |
| 基础功能 | 链式动画依次运行每个片段 | Chain_RunsEverySegment | 两个片段链 | 两段都执行 |
| 边界条件 | Repeat 为零时链只运行一次 | Repeat_Zero_RunsTheChainOnce | Repeat(0) | 链只执行一遍 |
| 状态同步 | 链重复时重放首轮捕获的端点值 | Repeat_ReplaysTheEndpointsTheFirstIterationCaptured | 重复链 | 每轮端点取首轮捕获值 |
| 基础功能 | 默认缓动在中点返回 0.5 | Default_AtHalf_ReturnsHalf | t=0.5 | 返回 0.5 |
| 分支覆盖 | 双精度采样器符合闭式解 | Double_MatchesItsClosedForm | 双精度采样器 + 多个 t | 与闭式一致 |
| 状态同步 | 时间线暂停后恢复排除暂停区间 | Timeline_PauseThenResume_ExcludesThePausedInterval | Pause/Resume | 暂停时长不计入进度 |
| 异常处理 | 负速率被拒绝 | Timeline_NegativeRate_IsRejected | rate=-1 | 抛出异常 |
| 并发竞态 | 卡住的准备阶段不阻塞无互斥动画 | AStuckPrepareDoesNotHoldUpANonMutualAnimationOnTheSameTarget | 两动画共享目标，一准备挂起 | 另一动画照常推进 |
| 备选流程 | 无帧节拍器时默认计时器保持原样 | WithoutAPacerTheDefaultTimerStaysInPlace | 无 pacer | 默认计时器不变 |
| 异常处理 | 最终回调抛异常仍释放节拍器 | AThrowingFinalCallbackIsReportedAndStillReleasesThePacer | 回调抛异常 | 异常上报且 pacer 释放 |
| 基础功能 | 多入边节点的入度计算正确 | GetNodeInDegree_MultipleIncoming_ReturnsCorrectCount | 多个入边 | 返回正确计数 |
| 异常处理 | 负索引查询入度抛异常 | GetNodeInDegree_NegativeIndex_Throws | index=-1 | 抛出异常 |
| 状态同步 | 选择集随删除、换父与重置收敛 | Selection_ReconcilesRemovalResetParentChangeAndDelete | 节点删除/换父 | 选择集同步移除 |
| 分支覆盖 | Escape 先取消进行中的步骤再清空选择 | EscapePreset_CancelsActiveStepFirstThenClearsSelection | 进行中步骤 + 选择 | 先取消步骤再清空选择 |
| 边界条件 | 越界检测只在边缘区域驱动 | Overflow_DefaultDetector_DrivesOnlyWhenElementEntersEdgeRegion | 元素进入边缘带 | 仅边缘带内驱动 |
| 异常处理 | 未挂载槽位写通道在 Debug 下抛异常 | SetChannelOnDetachedSlot_ThrowsInDebug | 未挂载 slot | 抛异常 |
| 分支覆盖 | 连接预览拒绝同一节点作为接收者 | PreviewReceiver_OnTheSameNode_IsReportedAsInvalid | 同节点接收者 | 报告无效 |
| 状态同步 | 撤销后新提交清空重做分支 | Submit_AfterUndo_ClearsRedoBranch | Undo 后 Submit | 重做栈清空 |
| 状态同步 | 同方向清理合并为一步撤销 | Connection_WithSameDirectionCleanup_IsOneUndoableStep | 建连接触发清理 | 一次 Undo 全部还原 |
| 基础功能 | 垂直滚动一格按行数乘行高换算 | ScrollBy_VerticalNotch_UsesLinesTimesLineHeight | 垂直滚轮一格 | 偏移等于行数乘行高 |
| 状态同步 | 迷你地图订阅节点、连线与槽位锚点变化 | TreeSubscriptionTracksNodesLinksAndSlotAnchors | 树变更 | 订阅同步更新 |
| 基础功能 | 返回同一视口得到相同可见项顺序 | ReturningToTheSameViewportReproducesTheSameItemsInTheSameOrder | 视口往返 | 可见项序列一致 |
| 边界条件 | 预取范围扩大查询的每一边 | PrefetchRangeWidensEverySideOfTheQuery | 预取范围大于零 | 查询向四边各扩一圈 |
| 状态同步 | 视图池按批次物化可见项 | MaterializesInBatches | 可见集 | 分批创建视图 |
| 边界条件 | 单项物化失败不阻断其余项 | OneFailingItemDoesNotStopTheRestOfTheBatch | 含失败项 | 其余项仍成功 |
| 状态同步 | 指针离开旧连线先于进入新连线通知 | Route_LeavingALink_TellsItBeforeItTellsTheNextOne | 指针从 A 移到 B | 先 A 退出后 B 进入 |
| 基础功能 | 编译运行只经 Helper 不执行节点命令 | CompiledRun_DrivesOnlyThroughHelper_NeverExecutesNodeCommands | 编译图 | 节点命令未被调用 |
| 分支覆盖 | 广播跳过访问被拒的边 | StandardBroadcast_DeliversTaskContextPerValidEdge_SkipsAccessRejectedEdge | 含拒绝边 | 合法边收到上下文 |
| 状态同步 | 一次运行会话以同一实例注入所有节点 | OneRunSession_IsInjectedAsTheSameInstance_ToEveryNode | 运行会话 | 各节点看到同一实例 |
| 异常处理 | 抛异常节点按策略重试直到停止 | AThrownException_IsDrivenAgainUntilThePolicyStops | 重试策略 | 重试后按策略结束 |
| 异常处理 | 重试等待期间取消结束运行 | CancellingDuringTheRetryWait_EndsTheRun | 重试等待 + 取消 | 运行取消 |
| 状态同步 | 停止的运行从最近成功节点逆序补偿 | AStoppedRun_HandsBackItsSuccesses_MostRecentFirst | 停止运行 | 补偿按逆序回调 |
| 状态同步 | 检查点恢复跳过已记录节点并保留产物 | Resuming_SkipsWhatTheCheckpointRecords_AndKeepsWhatThoseNodesProduced | 带 store 恢复 | 跳过已完成并保留输出 |
| 异常处理 | 检查点存储抛异常不停止运行 | AStoreThatThrows_DoesNotStopTheRun | store 抛异常 | 运行完成 |
| 并发竞态 | 扇出分支同时在途 | Branches_AreInFlightAtTheSameTime | 两分支 | 执行区间重叠 |
| 边界条件 | 最大并行分支为一串行化整组 | MaxParallelBranches_SerialisesTheGroupWhenSetToOne | cap=1 | 分支串行 |
| 状态同步 | 重定向到前驱跳过前缀并按趟计数 | RedirectToPredecessor_SkipsPrefixOnRerun_CountsNodesPerPass | 重定向到前驱 | 前缀跳过且计数正确 |
| 并发竞态 | 快照与注册输出并发不抛异常 | SnapshottingWhileDistinctOutputsAreRegistered_NeverThrows | 多线程 | 无异常 |
| 基础功能 | 串行与并行布局产生相同位置 | SerialAndParallel_ProduceTheSamePlacement | 同一张图 | 位置一致 |
| 状态同步 | 应用布局是一步可撤销并恢复全部锚点 | Apply_IsOneUndoStep_ThatRestoresEveryAnchor | 应用布局 | Undo 恢复全部锚点 |
| 边界条件 | 非有限几何被跳过且索引保持对齐 | NonFiniteGeometry_IsSkipped_AndIndicesStayAligned | NaN 节点 | 跳过且索引对齐 |
| 基础功能 | 下游范围只移动子节点 | DownstreamScopeMovesTheChild_ButNotTheStartOrAnUnrelatedNode | 下游布局 | 仅子节点移动 |
| 基础功能 | 同步 Action 命令执行完成 | Execute_SyncAction_Completes | 同步 Action | 执行完成 |
| 边界条件 | 无谓词命令 CanExecute 返回真 | CanExecute_NoPredicate_ReturnsTrue | 无谓词 | 返回 true |
| 异常处理 | 空命令构造抛异常 | Constructor_NullCommand_Throws | null | 抛出异常 |
| 并发竞态 | 信号量为一串行执行命令体 | ASemaphoreOfOne_SerializesTheBodies | SemaphoreSlim(1,1) | 顺序执行 |
| 异常处理 | 信号量小于一被拒绝 | ConstructingWithASemaphoreBelowOne_Throws | 0 | 抛出异常 |
| 状态同步 | 中断运行中的命令体只上报一次取消 | InterruptingARunningBody_ReportsCanceledExactlyOnce | Interrupt | 取消事件一次 |
| 异常处理 | 带取消令牌的 void 命令体被诊断拒绝 | AVoidBodyTakingAToken_IsRefusedWithItsOwnDiagnostic | void 体 + CancellationToken | 报告诊断 |
| 状态同步 | 集合增删重置到达生成处理器 | AddRemoveReset_ReachTheGeneratedHandler | 集合变更 | 处理器收到三类事件 |
| 状态同步 | 空集合在首次读取时才订阅 | EmptyCollection_IsSubscribedOnFirstRead | 空集合 | 读取后订阅 |
| 性能预算 | 无订阅命令所有事件订阅后每次分配小于一 | ACommandWithNoSubscribers_AllocatesLessThanOneWithEveryEventSubscribed | 无订阅 | 分配量低于 1 |
| 并发竞态 | 并发 EnsureSubscribed 只订阅一次 | ConcurrentEnsureSubscribed_SubscribesOnce | 多线程 | 仅一次订阅 |
| 边界条件 | 读取器成员名比较拒绝空名 | MemberNameComparison_RefusesNoName | 空字符串 | 抛出异常 |
| 异常处理 | 未注册引用解析为空 | AnUnregisteredReference_ResolvesToNothing | 未知引用 id | 返回空 |
| 异常处理 | 越界字符串被拒绝 | AStringThatRunsOffTheEnd_IsRefused | 截断字符串 | 抛出异常 |
| 状态同步 | 声明程序集始终赢得注册所有权 | TheDeclaringAssemblyAlwaysWins | 消费者尝试覆盖 | 保留声明程序集条目 |
| 异常处理 | 生成代码不可达成员被诊断 | AMemberGeneratedCodeCannotReach_IsReported | 私有成员 | 报告诊断 |
| 边界条件 | 超过缩进缓存的文档走循环路径 | ADocumentDeeperThanTheIndentCache_FallsBackToTheLoop | 深嵌套文档 | 缩进正确 |
| 状态同步 | 暂停的时间源不推进 | APausedSourceDoesNotAdvance | Pause | 时钟不前进 |
| 状态同步 | 源停止推进时等待挂起到恢复 | WaitWhileStalledParksUntilResume | Stall | 等待不完成 |
| 异常处理 | 取消结束挂起等待 | CancellationEndsAParkedWait | Cancel | 等待取消 |
| 分支覆盖 | 默认注册表可解析两种内建采样器 | CoreProvidesBothDefaultSamplers | 默认注册表 | 两种采样器可用 |
| 基础功能 | 回退等待不提前触发且遵守间隔 | FallbackWait_FiresNotEarly_AndHonoursTheInterval | 间隔 | 不早于间隔触发 |
| 并发竞态 | 多并发回退等待都只触发一次 | FallbackWait_ManyConcurrentWaits_AllFireOnce | 多个等待 | 各触发一次 |
| 异常处理 | 未启动渠道查询总线返回空 | BusIsNullForAChannelThatWasNeverStarted | 未启动通道名 | 返回 null |
| 基础功能 | 已启动渠道的总线稳定不变 | BusIsStableForAStartedChannel | 启动后 | 返回同一总线 |
| 状态同步 | 暂停渠道同时停止帧与锚定动画 | PausingAChannelStopsItsFramesAndTheAnimationAnchoredToIt | Pause | 两者都停止 |
| 异常处理 | 负时间倍率被拒绝而非夹取 | ANegativeTimeScaleIsRejectedRatherThanClamped | -1 | 抛出异常 |
| 状态同步 | 注册与移除的生命周期钩子各执行一次 | RegistrationRunsAwakeStartAndRemovalRunsExitExactlyOnce | 注册/移除 | Awake、Start、Exit 各一次 |
| 异常处理 | 生命周期钩子异常被隔离并上报 | LifecycleHookExceptionsAreIsolatedAndReported | 钩子抛异常 | 其余继续并上报 |
| 基础功能 | 批模式一次回调耗尽全部欠账步数 | BatchModeDrainsAllOwedStepsInOneCallbackAndPopulatesMetadata | 欠三步 | 单次回调并填充元数据 |
| 性能预算 | 所有者泵稳态帧零分配 | OwnerPumpIterationsDoNotAllocate | 稳定帧 | 每帧零分配 |
| 基础功能 | 行为按 Order 再按注册顺序执行 | BehaviorsRunByOrderThenRegistrationSequence | Order 不同 | 按 Order 与注册序 |
| 基础功能 | 主题管理器默认当前主题为 Dark | ThemeManager_DefaultCurrent_IsDark | 初始状态 | 当前为 Dark |
| 状态同步 | 主题切换落在目标值 | Switch_LandsExactlyOnTheTargetValue | Switch | 属性等于目标值 |
| 备选流程 | 无平台接缝时主题立即应用 | Switch_WithNoPlatformSeam_AppliesImmediately | 无 seam | 立即写值 |
| 状态同步 | 二次切换取代仍在解析的调度 | ASecondSwitch_SupersedesOneStillResolvingItsScheduler | 连续两次切换 | 后一次胜出 |
| 分支覆盖 | 静态主题值是共享值的独立副本 | GetStaticForType_ReturnsADetachedCopyOfTheSharedValues | 静态主题 | 返回独立副本 |
| 基础功能 | 切面代理生成到消费者程序集 | TheProxyIsGeneratedIntoTheConsumersOwnAssembly | 消费者类 | 代理位于消费者程序集 |
| 状态同步 | 三阶段切面按序执行且 Ends 返回值被丢弃 | AMethodsThreeStagesRunInOrder_AndEndsReturnIsDiscarded | 三阶段钩子 | 顺序执行并丢弃返回值 |
| 分支覆盖 | 覆盖钩子完全替换方法体 | ACoverageHookReplacesTheBodyEntirely | 覆盖钩子 | 原体不执行 |
| 异常处理 | 对未知成员安装切面抛异常 | InstallingAspectsOnAnUnknownMemberThrows | 未知成员 | 抛出异常 |
| 基础功能 | 弱缓存追加后可以读回 | AddOrUpdate_And_TryGetCache_ReturnsValue | 键与值 | 读回原值 |
| 分支覆盖 | 弱缓存缺失键返回假 | TryGetCache_Missing_ReturnsFalse | 不存在的键 | 返回 false |
| 基础功能 | 弱事件多处理器按注册顺序调用 | MultipleHandlers_InvokeInRegistrationOrder | 多个处理器 | 按注册顺序调用 |
| 边界条件 | 弱事件添加空处理器不抛异常 | AddHandler_Null_NoException | null | 无异常 |
| 状态同步 | 框架片段随模块加载注册自身 | TheFrameworkFragmentRegistersItselfWhenTheModuleLoads | 模块加载 | 片段可查 |
| 基础功能 | 类型条目按全名查找并携带成员 | ATypeEntryIsReachedByItsFullNameAndCarriesItsMembers | 类型全名 | 找到并含成员 |
| 异常处理 | 未标注类型没有条目 | AnUnannotatedTypeHasNoEntry | 普通类型 | 无条目 |
| 安全权限 | 权限要求门禁成员读写 | ARequiredPermissionGatesReadingAndWritingTheMember | RequiredPermission | 读写受限 |
| 安全权限 | None 权限成员从所有读表面移除 | ANoneMemberIsAbsentFromEveryReadSurface | None 权限 | 不可见 |
| 基础功能 | 发现公共方法时排除 Object 方法 | DiscoverMethods_ExcludesObjectMethods | 目标对象 | 不含 Object 方法 |
| 分支覆盖 | 未翻译语言回退到英文描述 | DiscoverMethods_UntranslatedLanguage_FallsBackToEnglish | 未知语言代码 | 使用英文 |
| 异常处理 | 空目标发现方法返回空集 | DiscoverMethods_NullTarget_ReturnsEmpty | null | 返回空集 |
