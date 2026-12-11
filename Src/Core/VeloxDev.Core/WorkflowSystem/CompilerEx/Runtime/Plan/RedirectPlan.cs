using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 任意跨区域重定向的判定结果：目标落到哪个区域、从哪重入、重置哪些节点与区域。
// Root 是目标区域（Into/Upward/Sideways/Downward 非空）；ResetRoot 是实际要重置并重开的区域子树根，
// Downward 时它比 Root 更外——从当前外层轮次能到达的最近后代区域，进入它会把整棵子树一并铺开。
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

    // 目标区域，或 null（目标在循环外）。
    public RegionRunState? Root { get; init; }

    // 实际重置并重开的区域；Acyclic/Out 为 null。
    public RegionRunState? ResetRoot { get; init; }

    // 重置作用域内的节点（含前向锥与区域子树）。
    public HashSet<INodeComponent> ResetNodes { get; init; } = [];

    // 需要归零迭代/回边/外部产物的区域（ResetRoot 及其后代，Out 时含所有活动帧）。
    public List<RegionRunState> ResetRegions { get; init; } = [];

    // 目标的前向锥（不含回边），Out 判断入口边是否仍属于重跑范围时用。
    public HashSet<INodeComponent> ForwardCone { get; init; } = [];

    // 重入点：区域模式是 header，Acyclic/Out 是目标节点。
    public INodeComponent EntryNode { get; init; } = null!;

    public bool EnterAtHeader { get; init; }

    // 目标区域是扁平不可约回退或未来的多入口簇 ⇒ 整簇重开，发一次粗粒度警告。
    public bool Coarse { get; init; }
}
