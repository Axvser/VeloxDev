using System.Collections.Generic;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 任意跨区域重定向的判定结果：目标落到哪个区域、从哪重入、重置哪些节点与区域。
// 全部按引擎 id 表达：RootRegionId 是目标区域；ResetRootRegionId 是实际要重置并重开的区域子树根，
// Downward 时它比 RootRegionId 更外——从当前外层轮次能到达的最近后代区域，进入它会把整棵子树一并铺开。
internal enum RedirectMode
{
    Upward,
    Downward,
    Sideways,
    Into,
    Out,
    Acyclic,
    // 横跨互不相交的顶层区域：退出活动链并进入目标区域。
    Escape,
}

internal sealed class RedirectPlan
{
    public RedirectMode Mode { get; init; }

    // 目标区域 id，或 -1（目标在循环外）。
    public int RootRegionId { get; init; } = -1;

    // 实际重置并重开的区域 id；Acyclic/Out 为 -1。
    public int ResetRootRegionId { get; init; } = -1;

    // 重置作用域内的引擎节点 id（含前向锥与区域子树）。
    public HashSet<int> ResetNodeIds { get; init; } = [];

    // 需要归零迭代/回边/外部产物的区域 id（ResetRoot 及其后代，Out 时含所有活动帧）。
    public List<int> ResetRegionIds { get; init; } = [];

    // 目标的前向锥（不含回边），Out 判断入口边是否仍属于重跑范围时用。
    public HashSet<int> ForwardCone { get; init; } = [];

    // 重入点：区域模式是 header，Acyclic/Out 是目标节点。
    public int EntryNodeId { get; init; } = -1;

    public bool EnterAtHeader { get; init; }

    // 目标区域是扁平不可约回退或未来的多入口簇 ⇒ 整簇重开，发一次粗粒度警告。
    public bool Coarse { get; init; }
}
