# VeloxDev.Core.NetStandard.Tests — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 兼容性 | 测试宿主加载 netstandard2.0 资产 | TheTestHost_LoadsTheNetStandardAsset | netstandard2.0 | 目标框架为 .NETStandard 2.0 |
| 兼容性 | 旧资产命令执行并触发 Exited 事件 | VeloxCommand_ExecutesAndRaisesExit | 命令 | 执行完成并触发事件 |
| 兼容性 | netstandard 资产不含 ValueTask 命令工厂 | NetStandard_OmitsTheValueTaskCommandFactory | 反射查找 | 成员不存在 |
| 兼容性 | 工作流链在旧资产上编译通过 | WorkflowChain_Compiles | 工作流图 | 编译成功 |
| 兼容性 | 执行检查点 JSON 在旧资产上往返 | ExecutionCheckpoint_RoundTrips | 检查点对象 | 往返一致 |
| 兼容性 | netstandard 资产不含数值采样器 | NetStandard_OmitsTheNumericsSamplers | 反射查找 | 采样器不存在 |
| 兼容性 | 旧资产默认节拍器 60 FPS 均值与尾延迟在预算内 | DefaultPacer_At60Fps_KeepsMeanAndBoundedTail | 60 FPS | 均值与尾部达标 |
| 兼容性 | 旧资产默认节拍器 120 FPS 均值与尾延迟在预算内 | DefaultPacer_At120Fps_KeepsAverageAndBoundedTail | 120 FPS | 均值与尾部达标 |
| 性能预算 | 旧资产默认节拍器每帧零分配 | DefaultPacer_DoesNotAllocatePerFrame | 稳定帧 | 零分配 |
| 兼容性 | 取消动画后停止帧且不标记完成 | CancellingTheAnimation_StopsFramesWithoutCompleting | 取消 | 停止且未完成 |
| 兼容性 | net5 与 netcoreapp3.0 宿主加载预期 TFM 资产 | TheTestHost_LoadsTheExpectedAsset | net5.0 / netcoreapp3.0 | 资产与宿主匹配 |
| 兼容性 | 现代资产保留 ValueTask 命令工厂 | ModernAsset_KeepsTheValueTaskCommandFactory | net5.0 | 工厂存在 |
