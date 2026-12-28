# Headless — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 状态同步 | WPF 表面挂载后解析命名部件并写入画布变换 | Attach_ResolvesNamedParts_AndWritesCanvasTransform | WPF 表面 | 命名部件解析且变换写入 |
| 分支覆盖 | WPF 表面禁用时刷新为空操作 | Refresh_WhileDisabled_IsANoOp | IsEnabled=false | 不写模型 |
| 状态同步 | WPF 滚动写入视口并持久化偏移 | Scroll_WritesTheViewport_AndPersistsTheOffset | 滚动 | 视口与偏移一致 |
| 状态同步 | WPF 挂载后恢复视口偏移到滚动条 | ViewportRestore_IsAppliedAfterAttach | 已保存偏移 | 滚动条恢复 |
| 基础功能 | WPF 虚拟化排除视口外节点 | Virtualization_ExcludesNodesOutsideTheViewport | 远距离节点 | 可见集排除 |
| 基础功能 | WPF 视图池为每个可见项建立一个视图 | ViewPool_CreatesOneViewPerVisibleItem | 可见集 | 视图数与可见项数一致 |
| 状态同步 | WPF 脱离后停止写入视口 | Detach_StopsWritingTheViewport | 脱离 | 停止写模型 |
| 集成验证 | WPF 定位把节点滚动到视口中心 | Locate_ScrollsTheNodeToTheViewportCenter | 定位节点 | 节点位于视口中心 |
| 基础功能 | 表面契约七个角色都存在于程序集 | SevenRoles_ArePresent | 契约反射 | 七个类型都找到 |
| 基础功能 | 表面暴露全部附着点成员 | Surface_ExposesEveryAttachedPoint | 契约反射 | 成员齐全 |
| 性能预算 | 400 节点表面滚动保持在分配与时间预算内 | ScrollingA400NodeSurface_StaysWithinAllocationAndTimeBudgets | 400 节点 | 预算达标 |
| 状态同步 | Avalonia Ctrl+滚轮缩放方向正确且比例被夹取 | CtrlWheel_ZoomsIn_AndTheScaleStaysClamped | Ctrl + 滚轮 | 方向正确且在 0.1 到 10 内 |
| 状态同步 | Avalonia 节点拖拽按视口增量移动节点 | NodeDrag_MovesTheNodeByTheViewDelta | 拖拽 | 锚点按增量移动 |
| 状态同步 | Avalonia 迷你地图拖拽移动表面滚动容器 | MinimapPipeline_Drag_MovesTheSurfaceScrollViewer | 拖拽迷你地图 | 容器滚动 |
| 状态同步 | WinForms 禁用清空滚动器并持久化世界视口 | Disabling_PersistsTheWorldViewport | 禁用 | 世界视口持久化 |
| 状态同步 | WinForms 世界视口设置经 Helper 往返 | SetWorldViewport_RoundTripsThroughTheHelper | 设置视口 | 读回一致 |
| 状态同步 | WinForms 世界与表面坐标相互转换往返 | WorldToSurface_RoundTripsThroughSurfaceToWorld | 坐标 | 往返一致 |
| 集成验证 | WinForms 槽位按下移动释放创建连线 | SlotConnection_PressMoveRelease_CreatesTheLink | 指针序列 | 生成连线 |
| 状态同步 | WinForms 信息浮层显示视口世界与原点 | InfoOverlay_ShowsViewportWorldAndOriginInSurfaceUnits | 表面数据 | 文本数值正确 |
| 分支覆盖 | WinForms 非正缩放比例显示回退为一 | InfoOverlay_NonPositiveZoomFallsBackToOne | 0 或负数 | 显示 1 |
| 异常处理 | WinForms SVG 未知命令停止解析且不抛异常 | UnknownCommand_StopsWithoutThrowing | 未知命令 | 中止且无异常 |
| 集成验证 | Razor 表面渲染画布宿主 | Surface_RendersTheCanvasHost | Render | 宿主元素存在 |
| 状态同步 | Razor 滚轮缩放方向正确且比例被夹取 | WheelZoom_ZoomsIn_AndClamps | 滚轮 | 方向正确且夹取 |
| 状态同步 | Razor 缩放到达夹取边界时不发送帧 | WheelZoom_AtClampBound_DoesNotSendAFrame | 边界缩放 | 不产生帧 |
| 状态同步 | Razor 指针移动路由局部坐标、层、修饰键与节点目标 | PointerInput_MoveRoutesLocalCoordsLayerModifiersAndNodeTarget | 指针移动 | 各字段正确 |
| 状态同步 | Razor 悬停生命周期只在变化与离开时路由 | PointerInput_HoverLifecycleRoutesEnteredAndExitedOnChangesAndLeave | 指针移动 | 进入与离开事件正确 |
| 异常处理 | Razor 被拒的节点拖拽回滚并清除拖拽状态 | NodeDrag_RejectedMove_RollsBackAndClearsDragging | 拒绝移动 | 回滚并清除 |
| 分支覆盖 | Razor 过期会话帧被忽略 | NodeDrag_StaleSessionFramesAreIgnored | 旧会话帧 | 忽略 |
| 性能预算 | Razor 400 节点视口网格渲染在预算内 | RenderingAGridOverA400NodeViewport_StaysWithinBudgets | 400 节点 | 预算达标 |
| 状态同步 | Jalium 挂载发布画布变换 | Attach_PublishesTheCanvasTransform | 挂载 | 变换发布 |
| 状态同步 | Jalium 滚动把指标推给网格装饰器 | Scroll_PushesTheMetricsIntoTheGridDecorator | 滚动 | 指标推送 |
| 状态同步 | Jalium 命名槽位按测量中心得到锚点 | NamedSlots_GetAnchorsFromTheirMeasuredCentres | 槽位测量 | 锚点为测量中心 |
| 状态同步 | Jalium 定位将节点滚动到视口中心 | Locate_ScrollsTheNodeToTheViewportCenter | 定位节点 | 节点居中 |
| 异常处理 | Jalium 调度器关闭时测量宿主投递返回假 | MeasurementHost_PostReturnsFalseWhenTheDispatcherIsShutDown | 调度器关闭 | 返回 false |
