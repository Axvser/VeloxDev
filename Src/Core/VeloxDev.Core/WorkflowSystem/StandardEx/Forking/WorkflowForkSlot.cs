using VeloxDev.Serialization;

namespace VeloxDev.WorkflowSystem.StandardEx;

// 插槽描述：类型键、通道、锚点与拓扑无关的归档状态；状态位随重建后的连线重算。
[Archivable]
internal sealed class WorkflowForkSlot
{
    public string TypeKey { get; set; } = "";

    public string? HelperTypeKey { get; set; }

    public SlotChannel Channel { get; set; }

    public string StateJson { get; set; } = "";

    public double AnchorX { get; set; }

    public double AnchorY { get; set; }

    public int AnchorLayer { get; set; }
}
