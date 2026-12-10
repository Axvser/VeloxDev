using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 一条边为某个 token 送出的一个值。
internal readonly record struct EdgeArrival(
    object? Value,
    long TokenId,
    long RootTokenId,
    int Iteration,
    int PassEpoch,
    int EdgeId,
    INodeComponent SourceNode);

// 一条计划边的待消费队列与「本轮不再投递」标记。
// DAG 每条边一趟只有一个值；队列用于回边与 WaitAny 扇入。非线程安全：由执行器的调度循环独占访问。
internal sealed class EdgeBuffer
{
    private readonly Queue<EdgeArrival> _items = new();

    public int Count => _items.Count;

    public bool IsDead { get; private set; }

    public bool HasArrival => _items.Count > 0;

    public void Arrive(in EdgeArrival arrival)
    {
        IsDead = false;
        _items.Enqueue(arrival);
    }

    public bool TryTake(out EdgeArrival arrival)
    {
        if (_items.Count == 0)
        {
            arrival = default;
            return false;
        }

        arrival = _items.Dequeue();
        return true;
    }

    // netstandard2.0 的 Queue 没有 TryPeek。
    public bool TryPeek(out EdgeArrival arrival)
    {
        if (_items.Count == 0)
        {
            arrival = default;
            return false;
        }

        arrival = _items.Peek();
        return true;
    }

    public void MarkDead() => IsDead = true;

    public void Reset()
    {
        _items.Clear();
        IsDead = false;
    }

    public IReadOnlyList<EdgeArrival> Snapshot()
    {
        var items = new List<EdgeArrival>(_items.Count);
        foreach (var item in _items) items.Add(item);
        return items;
    }
}
