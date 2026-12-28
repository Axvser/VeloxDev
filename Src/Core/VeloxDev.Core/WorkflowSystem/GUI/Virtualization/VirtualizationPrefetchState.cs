using System.Threading;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem;

// 预取元数据与同步处理状态：自然预取范围、小地图落点目标视口。
// 元数据快照按值保存并由同一把门保护；dirty / processing 旗标把同一时刻的预取请求合并成一趟，
// 处理中到来的新元数据只标脏，当前趟结束后按最新快照补一趟，不会与正在读的快照相撞。
internal sealed class VirtualizationPrefetchState
{
    private readonly object snapshotGate = new();
    private VirtualizationPrefetchSnapshot snapshot = VirtualizationPrefetchSnapshot.Empty;
    private int dirty;
    private int processing;

    internal VirtualizationPrefetchSnapshot Current
    {
        get
        {
            lock (snapshotGate)
            {
                return snapshot;
            }
        }
    }

    internal void SetRange(double range)
    {
        range = Math.Max(0d, range);
        lock (snapshotGate)
        {
            if (snapshot.Range == range)
            {
                return;
            }

            snapshot = new VirtualizationPrefetchSnapshot(
                snapshot.BaseViewport, snapshot.TargetViewport, snapshot.HasTarget, range);
        }
    }

    internal void SetTarget(Viewport targetViewport)
    {
        var hasTarget = !targetViewport.IsEmpty;
        lock (snapshotGate)
        {
            if (snapshot.HasTarget == hasTarget
                && snapshot.BaseViewport.IsEmpty
                && snapshot.TargetViewport.Equals(targetViewport))
            {
                return;
            }

            snapshot = new VirtualizationPrefetchSnapshot(
                default, targetViewport, hasTarget, snapshot.Range);
        }
    }

    internal void RequestTarget(ITreeComponent tree, Viewport baseViewport, Viewport targetViewport)
    {
        lock (snapshotGate)
        {
            snapshot = new VirtualizationPrefetchSnapshot(
                baseViewport, targetViewport, true, snapshot.Range);
        }

        Volatile.Write(ref dirty, 1);
        Process(tree);
    }

    internal void ClearTarget(ITreeComponent tree, Viewport baseViewport)
    {
        lock (snapshotGate)
        {
            if (!snapshot.HasTarget)
            {
                return;
            }

            snapshot = new VirtualizationPrefetchSnapshot(
                baseViewport, default, false, snapshot.Range);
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
                    var current = Current;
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
