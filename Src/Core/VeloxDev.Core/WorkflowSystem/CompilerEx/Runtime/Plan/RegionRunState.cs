using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 一个循环区域的运行状态。区域是递归驱动的：外层正在跑时，内层只可能由外层的某一轮进入。
// BackArrivals 只装本区域自己的回边；离开所有活动区域的产物先存在最外层区域的 ExternalOutputs，
// 等它正常退出时一次性投递。拓扑全部来自不可变的 EngineLoopRegion。
internal sealed class RegionRunState
{
    public RegionRunState(EngineLoopRegion region, string pathKey)
    {
        Region = region;
        PathKey = pathKey;
    }

    public EngineLoopRegion Region { get; }

    // 检查点键路径：headerKey / innerHeaderKey，与区域 Id 无关。
    public string PathKey { get; }

    // -1 = 还没进入过；进入第一轮时置 0。
    public int Iteration { get; set; } = -1;

    public bool Prepared { get; set; }
    public bool Finished { get; set; }
    public bool Resumed { get; set; }

    // 任意跨区域重定向用：父区域要求本区域在当前外层轮次里强制进入（Downward），
    // 或本区域要原地重开（同一/祖先目标）。Aborted 用于循环内跳到循环外：所有活动帧逐层退到顶层。
    public bool RestartRequested { get; set; }
    public bool ForceEntry { get; set; }
    public bool Aborted { get; set; }

    public List<EdgeArrival> BackArrivals { get; } = [];

    // 多入口 / 环簇：entry id → 运行状态。自然区域为空。
    public Dictionary<int, EntryRunState> EntryStates { get; } = [];

    public Dictionary<int, (bool Active, object? Value, WorkflowToken Token)> ExternalOutputs { get; } = [];
}
