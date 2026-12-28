# VeloxDev.AT — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 集成验证 | 各平台 demo 的观察面可达且持续跳帧 | ObservationSurface_IsReachableAndTicking | 真实窗口 demo | 观察面可达且帧推进 |
| 集成验证 | 各平台加载模式符合库语义 | LoadModes_MatchTheLibrarySemantics | 加载模式切换 | 与库语义一致 |
| 集成验证 | 各平台显示每个采样器结果与闭式解一致 | EverySamplerMatchesItsClosedForm | 每个采样器 | 与闭式解一致 |
| 集成验证 | 时间线控件驱动运行中的动画 | TimelineControl_SteersTheRunningAnimation | 时间线操作 | 动画受控 |
| 集成验证 | Blazor 采样器基准绘制与采样颜色一致 | SamplerBench_PaintsTheColourTheSamplerProduced | Blazor 页面 | 绘制颜色一致 |
| 集成验证 | 每个被驱动的平台都有运行用例 | EveryDrivenPlatform_HasARunningCase | 平台表 | 全覆盖 |
| 集成验证 | 驱动 demo 的套件都成对打开并关闭窗口 | EverySuiteThatDrivesADemo_OpensAndClosesIt | 套件执行 | 开闭成对 |
| 压力长稳 | demo 忙碌时重新激活行保持稳定 | Stress_ReactivatingARowWhileTheDemoIsBusy | 忙碌时激活 | 不崩溃且状态正确 |
