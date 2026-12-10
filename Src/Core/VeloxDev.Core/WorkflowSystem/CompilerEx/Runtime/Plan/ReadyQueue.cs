using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 就绪节点及其排序键；Order 唯一，Epoch/Sequence 为未来并行与重定向预留。
internal readonly record struct ReadyItem(INodeComponent Node, int Order, int Epoch, long Sequence);

// 按 (Order, Epoch, Sequence) 排序的确定性最小堆。
// netstandard2.0 没有 PriorityQueue，手写二叉堆；同一张图同一输入下出队顺序可复现。
internal sealed class ReadyQueue
{
    private readonly List<ReadyItem> _heap = [];

    public int Count => _heap.Count;

    public void Clear() => _heap.Clear();

    public void Enqueue(ReadyItem item)
    {
        _heap.Add(item);
        HeapifyUp(_heap.Count - 1);
    }

    public bool TryDequeue(out ReadyItem item)
    {
        if (_heap.Count == 0)
        {
            item = default;
            return false;
        }

        item = _heap[0];
        var last = _heap.Count - 1;
        _heap[0] = _heap[last];
        _heap.RemoveAt(last);
        if (_heap.Count > 0) HeapifyDown(0);
        return true;
    }

    private void HeapifyUp(int index)
    {
        while (index > 0)
        {
            var parent = (index - 1) / 2;
            if (Compare(_heap[parent], _heap[index]) <= 0) return;
            Swap(parent, index);
            index = parent;
        }
    }

    private void HeapifyDown(int index)
    {
        while (true)
        {
            var left = (index * 2) + 1;
            if (left >= _heap.Count) return;

            var smallest = left;
            var right = left + 1;
            if (right < _heap.Count && Compare(_heap[right], _heap[left]) < 0) smallest = right;

            if (Compare(_heap[index], _heap[smallest]) <= 0) return;
            Swap(index, smallest);
            index = smallest;
        }
    }

    private void Swap(int left, int right)
    {
        var item = _heap[left];
        _heap[left] = _heap[right];
        _heap[right] = item;
    }

    private static int Compare(ReadyItem left, ReadyItem right)
    {
        var order = left.Order.CompareTo(right.Order);
        if (order != 0) return order;

        var epoch = left.Epoch.CompareTo(right.Epoch);
        if (epoch != 0) return epoch;

        return left.Sequence.CompareTo(right.Sequence);
    }
}
