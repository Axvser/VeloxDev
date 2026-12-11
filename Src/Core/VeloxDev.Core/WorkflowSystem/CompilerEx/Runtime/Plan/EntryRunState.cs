using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 多入口 / 环簇区域里一个 entry 的运行状态。迭代只在自己的回边到达时前进；
// 自己的 Body 单独重置，因此重叠节点会在任一 entry 前进时被重新驱动。拓扑来自 EngineLoopEntry。
internal sealed class EntryRunState
{
    public EntryRunState(EngineLoopEntry entry, int regionId, string pathKey, LoopRegion loopView, HashSet<int> bodySet)
    {
        Entry = entry;
        RegionId = regionId;
        PathKey = pathKey;
        LoopView = loopView;
        BodySet = bodySet;
    }

    public EngineLoopEntry Entry { get; }

    public int RegionId { get; }

    // 检查点键：regionPath@entryHeaderKey。自然区域的路径键永远不含 @。
    public string PathKey { get; }

    // 引擎节点 id 集合。
    public HashSet<int> BodySet { get; }

    // 策略只读 MaxIterations / Policy / Header；组件表建一次，宿主 ILoopPolicy 也能直接用。
    public LoopRegion LoopView { get; }

    // -1 = 还没进入过；进入第一轮时置 0。
    public int Iteration { get; set; } = -1;

    public bool Exited { get; set; }

    public List<EdgeArrival> BackArrivals { get; } = [];
}
