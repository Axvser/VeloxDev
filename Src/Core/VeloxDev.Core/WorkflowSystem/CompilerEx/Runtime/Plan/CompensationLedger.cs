using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 一轮运行里仍立着的节点效果，按登记（完成）顺序。登记只在节点有补偿器时发生；
// 同一 Order 的新登记会顶掉旧记录（重驱取代旧效果），所以一个节点不会被补偿两次。
internal sealed class CompensationLedger
{
    private readonly List<CompensationRecord> _records = [];

    public IReadOnlyList<CompensationRecord> Records => _records;

    public int Count => _records.Count;

    public void Register(CompensationRecord record)
    {
        for (var i = _records.Count - 1; i >= 0; i--)
        {
            if (_records[i].Order != record.Order) continue;
            _records.RemoveAt(i);
        }

        _records.Add(record);
    }

    public void Restore(CompensationRecord record) => Register(record);

    public void Clear() => _records.Clear();
}
