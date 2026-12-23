using System.Collections.Generic;
using VeloxDev.Serialization;

namespace VeloxDev.WorkflowSystem.StandardEx;

// 一次 Fork 的可序列化载荷：节点与连线两套集合；节点的插槽内嵌在节点描述里。
[Archivable]
internal sealed class WorkflowForkDocument
{
    public List<WorkflowForkNode> Nodes { get; set; } = [];

    public List<WorkflowForkLink> Links { get; set; } = [];
}
