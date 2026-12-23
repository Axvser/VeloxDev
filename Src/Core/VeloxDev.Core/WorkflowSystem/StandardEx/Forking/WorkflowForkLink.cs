using VeloxDev.Serialization;

namespace VeloxDev.WorkflowSystem.StandardEx;

// 连线描述：类型键与归档状态，两端用所属节点/插槽的下标指向。
[Archivable]
internal sealed class WorkflowForkLink
{
    public string TypeKey { get; set; } = "";

    public string? HelperTypeKey { get; set; }

    public string StateJson { get; set; } = "";

    public bool IsVisible { get; set; }

    public int SenderNodeIndex { get; set; }

    public int SenderSlotIndex { get; set; }

    public int ReceiverNodeIndex { get; set; }

    public int ReceiverSlotIndex { get; set; }
}
