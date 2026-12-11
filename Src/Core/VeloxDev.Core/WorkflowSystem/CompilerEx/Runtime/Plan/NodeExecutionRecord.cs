namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 一次节点驱动的状态。Completed 与 Skipped 在恢复时不再重驱；Pending / Failed 仍会被驱动。
internal enum NodeExecutionState
{
    Pending = 0,
    Completed = 1,
    Skipped = 2,
    Failed = 3,
}

// 执行器内存里的按节点执行记录。四元组 (NodeKey, RegionPath, Iteration, PassEpoch) 唯一确定一次驱动：
// 同一节点在不同循环轮次、不同重定向趟里是不同的键，恢复时据此判断这一趟是否已经做过。
internal sealed class NodeExecutionRecord
{
    public string NodeKey { get; set; } = "";

    // 最内层活动区域的路径键；顶层节点为空串。
    public string RegionPath { get; set; } = "";

    public int Iteration { get; set; }

    public int PassEpoch { get; set; }

    public NodeExecutionState State { get; set; }

    // 检查点写入前会经过 RuntimeContext.Normalize，换成按节点键归档的副本。
    public object? Output { get; set; }

    // 产物是否已经投递到出边。未投递的记录在恢复时补投一次，但不重驱节点。
    public bool Published { get; set; }

    // 这次驱动所在的 2PC 事务；未启用事务时为空串。补偿记录据此带上提交过的事务 id。
    public string TransactionId { get; set; } = "";

    // 四元组拼成一个字典键；分隔符不会出现在节点键、路径键或数字里。
    public static string KeyOf(string nodeKey, string regionPath, int iteration, int passEpoch)
        => nodeKey + "\u001f" + regionPath + "\u001f" + iteration + "\u001f" + passEpoch;
}
