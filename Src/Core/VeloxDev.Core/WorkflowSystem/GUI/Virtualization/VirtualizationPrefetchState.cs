using System.Threading;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem;

// 预取元数据与同步处理状态：自然预取范围、小地图落点目标视口。
// 元数据用不可变快照引用替换；dirty / processing 旗标把同一时刻的预取请求合并成一趟，
// 处理中到来的新元数据只标脏，当前趟结束后按最新快照补一趟，不会与正在读的快照相撞。
internal sealed class VirtualizationPrefetchState
{
    private VirtualizationPrefetchSnapshot snapshot = VirtualizationPrefetchSnapshot.Empty;
    private int dirty;
    private int processing;

    internal VirtualizationPrefetchSnapshot Current => Volatile.Read(ref snapshot);

    internal void SetRange(double range)
    {
        range = Math.Max(0d, range);
        while (true)
        {
            var current = Volatile.Read(ref snapshot);
            if (current.Range == range)
            {
                return;
            }

            var next = new VirtualizationPrefetchSnapshot(
                current.BaseViewport, current.TargetViewport, current.HasTarget, range);
            if (ReferenceEquals(Interlocked.CompareExchange(ref snapshot, next, current), current))
            {
                return;
            }
        }
    }

    internal void SetTarget(Viewport targetViewport)
    {
        var hasTarget = !targetViewport.IsEmpty;
        while (true)
        {
            var current = Volatile.Read(ref snapshot);
            if (current.HasTarget == hasTarget
                && current.BaseViewport.IsEmpty
                && current.TargetViewport.Equals(targetViewport))
            {
                return;
            }

            var next = new VirtualizationPrefetchSnapshot(
                default, targetViewport, hasTarget, current.Range);
            if (ReferenceEquals(Interlocked.CompareExchange(ref snapshot, next, current), current))
            {
                return;
            }
        }
    }

    internal void RequestTarget(ITreeComponent tree, Viewport baseViewport, Viewport targetViewport)
    {
        while (true)
        {
            var current = Volatile.Read(ref snapshot);
            var next = new VirtualizationPrefetchSnapshot(
                baseViewport, targetViewport, true, current.Range);
            if (ReferenceEquals(Interlocked.CompareExchange(ref snapshot, next, current), current))
            {
                break;
            }
        }

        Volatile.Write(ref dirty, 1);
        Process(tree);
    }

    internal void ClearTarget(ITreeComponent tree, Viewport baseViewport)
    {
        while (true)
        {
            var current = Volatile.Read(ref snapshot);
            if (!current.HasTarget)
            {
                return;
            }

            var next = new VirtualizationPrefetchSnapshot(
                baseViewport, default, false, current.Range);
            if (ReferenceEquals(Interlocked.CompareExchange(ref snapshot, next, current), current))
            {
                break;
            }
        }

        Volatile.Write(ref dirty, 1);
        Process(tree);
    }

    private void Process(ITreeComponent tree)
    {
        while (Volatile.Read(ref dirty) != 0)
        {
            if (Interlocked.CompareExchange(ref processing, 1, 0) != 0)
            {
                return;
            }

            try
            {
                while (Interlocked.Exchange(ref dirty, 0) != 0)
                {
                    var current = Volatile.Read(ref snapshot);
                    tree.Virtualize(current.BaseViewport);
                }
            }
            finally
            {
                Volatile.Write(ref processing, 0);
            }
        }
    }
}
