using System.Collections.Generic;
using VeloxDev.Serialization;

namespace VeloxDev.WorkflowSystem.StandardEx;

// 节点描述：类型键、拓扑无关的归档状态、世界坐标几何与它的插槽描述。
[Archivable]
internal sealed class WorkflowForkNode
{
    public string TypeKey { get; set; } = "";

    public string? HelperTypeKey { get; set; }

    public string StateJson { get; set; } = "";

    public double AnchorX { get; set; }

    public double AnchorY { get; set; }

    public int AnchorLayer { get; set; }

    public double SizeWidth { get; set; }

    public double SizeHeight { get; set; }

    public List<WorkflowForkSlot> Slots { get; set; } = [];
}
