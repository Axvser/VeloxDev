# VeloxDev.SamplerTest — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 基础功能 | 每个注册采样器在多个时间点匹配闭式解 | EverySampler_MatchesItsClosedForm_AtEveryTime | 多个采样时间 | 全部一致 |
| 分支覆盖 | 注册表覆盖全部采样规则 | EveryRule_IsExercised | 注册表规则集合 | 每种规则都有代表 |
| 基础功能 | 每个随包采样器都被计入注册或不可达表 | EveryShippedSampler_IsAccountedFor | 适配器程序集 | 无遗漏 |
| 分支覆盖 | 每个不可达采样器都说明无法构造的原因 | EveryUnreachableSampler_NeedsAValueThatCannotBeBuiltHere | 不可达表 | 原因齐全 |
| 基础功能 | 每个注册条目只列一次 | EveryRegistryEntry_IsListedOnce | 注册表 | 无重复 |
| 分支覆盖 | 注册与不可达列表互斥 | NoSampler_IsBothRegisteredAndDeclaredUnreachable | 两张表 | 交集为空 |
| 状态同步 | 类型键解析到声明的采样器且接受对应值 | EveryEntry_SamplerTheRegistryResolves_AcceptsAValueOfThatKey | 类型键表 | 解析一致 |
| 基础功能 | 为基类型注册的采样器交给它时返回实际家族 | ASamplerRegisteredForABaseType_HandsBackTheFamilyItWasGiven | 基类型值 | 返回给定家族 |
