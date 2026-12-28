# VeloxDev.Extensions.DependencyInjection.Test — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 分支覆盖 | GraphOnly 处理器对应用根不可见 | GraphOnlyHandler_IsHiddenFromTheApplicationRoot | GraphOnly 注册 | 根作用域解析不到 |
| 状态同步 | GraphOnly 处理器在图与运行作用域可见 | GraphOnlyHandler_IsVisibleInGraphAndRun | GraphOnly 注册 | 图与运行均可解析 |
| 分支覆盖 | RuntimeOnly 处理器在图中隐藏、运行中可见 | RuntimeOnlyHandler_IsHiddenFromGraphAndVisibleInRun | RuntimeOnly 注册 | 图不可见、运行可见 |
| 异常处理 | 同一类型注册两个 Kind 在注册时抛异常 | RegisteringTheSameTypeUnderTwoKinds_ThrowsAtRegistration | 重复类型 | 抛出异常 |
| 状态同步 | 同类多处理器保留注册顺序 | MultipleHandlersUnderOneKind_KeepRegistrationOrder | 两个处理器 | 顺序保持 |
| 基础功能 | 编译作用域替换内建计划编译器工厂 | CompileScope_PlanCompilerFactory_ReplacesTheBuiltInCompiler | DI 注册替换 | 使用替换实现 |
| 异常处理 | 无入口节点时编译抛入口未找到 | CompileAsync_Tree_ThrowsEntryNotFound_WhenNoEntryPointIsRegistered | 无入口树 | 抛 EntryNotFound |
| 异常处理 | 编译未挂载节点抛异常 | CompileAsync_Nodes_ThrowsEntryNotMounted | 未挂载节点 | 抛 EntryNotMounted |
| 异常处理 | 编译器失败被包装后抛出 | CompileAsync_WrapsCompilerFailures | 编译器抛异常 | 异常被包装 |
| 分支覆盖 | 批次编译只编译入口节点 | CompileAsync_Nodes_CompilesOnlyEntryPointsInTheBatch | 多个节点 | 仅入口被编译 |
| 状态同步 | 图作用域解析注册的节点行为 | GraphScope_ResolvesTheRegisteredNodeBehaviour | 图作用域注册 | 解析到注册实现 |
| 状态同步 | 不同树的图作用域互相隔离 | GraphScopes_AreIsolated | 两棵树 | 服务互不可见 |
| 状态同步 | 运行作用域填充上下文服务且显式值优先 | RunScope_PopulatesContextServicesAndExplicitValuesStillWin | 运行 + 显式值 | 显式值覆盖 |
| 状态同步 | 运行作用域是树图作用域的子级 | RunScope_IsAChildOfTheTreesGraphScope | 父子作用域 | 可解析父级服务 |
| 状态同步 | 释放树时图作用域只关闭并释放一次 | Tree_Dispose_ClosesAndDisposesTheGraphScopeExactlyOnce | Dispose | 只调用一次 |
| 并发竞态 | 并发绑定树时每棵树创建一个作用域 | ConcurrentTreeBinding_CreatesOneScopePerTree | 并发绑定 | 每树一个作用域 |
| 性能预算 | 无处理器时接收集合零分配 | NoHandlers_ReceiveAllocatesNothing | 无处理器 | 零分配 |
| 性能预算 | 单同步处理器接收不产生额外分配 | OneSynchronousHandler_ReceivesWithoutPerCallAllocation | 一个处理器 | 零分配 |
| 状态同步 | 节点事件转发到作用域处理器 | NodeEventHandler_SeesSlotAdded | 添加槽位 | 处理器收到事件 |
| 备选流程 | 显式 Helper 不转发到作用域处理器 | ExplicitHelper_DoesNotForwardToScopeHandlers | 显式 Helper | 不触发作用域 |
| 备选流程 | 无容器时容器 Helper 回退标准行为 | NoContainer_ContainerHelperFallsBackToStandardBehaviour | 无 DI 容器 | 标准行为 |
| 状态同步 | 溢出策略显式配置优先于图作用域 | ExplicitOverflowPolicies_WinOverGraphScope | 显式策略 | 显式策略生效 |
| 状态同步 | 重新绑定树后使用新提供程序转发 | RebindingTheTree_UsesTheNewProvider | 换树绑定 | 使用新作用域 |
