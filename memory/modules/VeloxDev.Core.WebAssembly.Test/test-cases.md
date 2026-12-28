# VeloxDev.Core.WebAssembly.Test — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 状态同步 | 页面隐藏时冻结时间线，恢复后无时间跳变 | Clock_FreezesTheTimelineWhileHiddenAndResumesWithNoGap | 隐藏后恢复 | 时间线无跳变 |
| 基础功能 | 帧节拍器以首帧锚定并在到期时触发 | Pacer_AnchorsOnTheFirstFrameAndFiresWhenDue | 首帧 | 到期触发 |
| 状态同步 | 回调内重新挂载等待会安排下一次等待 | TimerWait_ReArmingInsideTheCallbackSchedulesTheNextWait | 回调内重挂 | 下一次等待已安排 |
| 性能预算 | 无等待节拍器时帧派发零分配 | FrameDispatch_WithNoWaitingPacers_AllocatesNothing | 无等待 pacer | 零分配 |
| 分支覆盖 | 非浏览器宿主不挂接浏览器帧源 | BrowserFrames_IsNotAttachedInANonBrowserHost | 非浏览器宿主 | 不挂接 |
| 集成验证 | 驱动暴露已注册的等待调度器契约 | Driver_ExposesTheRegisteredWaitSchedulerContract | 驱动实例 | 契约成员齐全 |
| 状态同步 | 同步计算内容范围与布局事实 | Sync_ComputesContentExtentAndLayoutFacts | 工作流图 | 范围与布局事实正确 |
| 状态同步 | 缩放改变比例并在帧中预测槽位锚点 | Zoom_ChangesScaleReturnsFrameAndPredictsSlotAnchors | 缩放请求 | 帧返回且锚点预测正确 |
| 状态同步 | 滚动与平移推进视口并返回帧 | Scroll_AndPan_AdvanceViewportAndReturnFrame | 滚动与平移 | 视口按量推进 |
| 性能预算 | 未变几何的 setter 不产生分配 | ModelProxy_UnchangedGeometrySetterAllocatesNothing | 相同值 setter | 零分配 |
| 状态同步 | 选择跨同步共享并收敛被删除节点 | Selection_IsSharedAcrossSyncsAndReconcilesRemovedNodes | 删除节点 | 选择集移除该节点 |
| 分支覆盖 | 溢出时先扩展画布再应用区域滚动 | Overflow_ExpandsCanvasBeforeApplyingRegionScroll | 元素进入边缘带 | 先扩画布后滚动 |
| 状态同步 | 槽位命中测试使用核心最近槽半径 | HitTestSlot_UsesCoreNearestSlotHitRadius | 指针坐标 | 返回最近槽位 |
