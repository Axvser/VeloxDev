# VeloxDev.Extensions.Telemetry.Test — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 基础功能 | 记录运行与节点指标 | RunAndNodeMetricsAreRecorded | 一次运行 | 指标已记录 |
| 状态同步 | Span 形成运行、分支与节点层级 | SpansFormRunBranchAndNodeHierarchy | 运行 span | 父子层级正确 |
| 状态同步 | 扇出时为每个分支发出结束事件 | EngineFanOutEmitsBranchEndedForEveryBranch | 扇出运行 | 每分支一条事件 |
| 分支覆盖 | 错误汇默认附带结构化事件且不带消息 | ErrorSinkAddsStructuredEventWithoutMessageByDefault | 错误事件 | 无 message 字段 |
| 状态同步 | 挂接组合已有观察者并在释放时恢复 | AttachComposesExistingObserverAndRestoresOnDispose | 已有观察者 | 两者都收到、释放后恢复 |
| 状态同步 | 检查点装饰器记录成功、失败与上次成功 | CheckpointDecoratorRecordsSuccessFailureAndLastSuccess | 检查点保存 | 计数正确 |
| 状态同步 | 健康统计跟踪活跃运行与节点 | HealthTracksActiveRunsAndNodes | 活跃运行 | 计数正确 |
| 备选流程 | 导出禁用时仍记录但不连接收集器 | ExportDisabledStillRecordsWithoutACollector | 导出禁用 | 记录存在、无导出 |
| 集成验证 | OTLP HTTP 导出器发送 trace 与 metric | OtlpHttpExporterPostsTraceAndMetricPayloads | 本地收集器 | 收到两类负载 |
| 异常处理 | 导出失败计数且不阻塞引擎 | ExportFailureIsCountedAndDoesNotBlockTheEngine | 导出失败 | 计数增加且运行完成 |
| 性能预算 | 一万次观察的开销在预算内 | OverheadSmokeForTenThousandObservationsIsBounded | 一万次观察 | 开销不超过预算 |
| 异常处理 | 非法遥测选项被拒绝 | InvalidOptionsAreRejected | 非法选项 | 抛出异常 |
| 状态同步 | 遥测 DI 挂接在创建运行时自动附加 | AddVeloxTelemetry_AttachesWhenTheRunIsCreated | DI 注册 | 运行创建即挂接 |
