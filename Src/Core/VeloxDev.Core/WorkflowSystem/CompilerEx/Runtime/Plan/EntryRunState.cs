using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 多入口 / 环簇区域里一个 entry 的运行状态。迭代只在自己的回边到达时前进；
// 自己的 Body 单独重置，因此重叠节点会在任一 entry 前进时被重新驱动。
internal sealed class EntryRunState
{
    public EntryRunState(LoopRegion region, LoopEntry entry, string pathKey)
    {
        Region = region;
        Entry = entry;
        PathKey = pathKey;
        BodySet = new HashSet<INodeComponent>(entry.Body, WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

        // 策略只读 MaxIterations / Policy / Header，这里给 entry 一份区域视图，宿主 ILoopPolicy 也能直接用。
        LoopView = new LoopRegion(
            entry.Id,
            entry.Header,
            entry.Body,
            entry.BackEdges,
            entry.MaxIterations,
            entry.Policy,
            region.Id,
            0);
    }

    public LoopRegion Region { get; }

    public LoopEntry Entry { get; }

    // 检查点键：regionPath@entryHeaderKey。自然区域的路径键永远不含 @。
    public string PathKey { get; }

    public HashSet<INodeComponent> BodySet { get; }

    public LoopRegion LoopView { get; }

    // -1 = 还没进入过；进入第一轮时置 0。
    public int Iteration { get; set; } = -1;

    public bool Exited { get; set; }

    public List<EdgeArrival> BackArrivals { get; } = [];
}
