using Microsoft.UI.Dispatching;
using System;

namespace VeloxDev.WorkflowSystem.ViewHosting;

/// <summary>Runs materialization batches on the WinUI dispatcher and yields a frame after a continuous burst.</summary>
/// <remarks>
/// <para>
/// The pool already slices materialization by its time budget; the scheduler decides how promptly the next slice
/// may run. A batch posted at <see cref="DispatcherQueuePriority.Low"/> is drained together with the frame work, so
/// a large visible set materializes roughly one frame per batch. The first batch of a burst therefore goes out at
/// <see cref="DispatcherQueuePriority.Normal"/>, and the batches the pool schedules while that callback runs are
/// executed by <see cref="ViewBatchPump{TPriority}"/> instead of taking another dispatcher round trip. After the
/// continuous budget the pump posts itself at <see cref="DispatcherQueuePriority.Low"/> so rendering and input get
/// a turn.
/// </para>
/// <para>
/// A batch is never invoked from <see cref="Schedule"/> itself, and a refused post — including the yield post
/// during dispatcher shutdown — leaves no pending batch behind: the pump runs the remaining batches inline.
/// </para>
/// </remarks>
public sealed class ViewScheduler : IViewScheduler<DispatcherQueuePriority>
{
    private readonly Func<DispatcherQueue?>? _queueProvider;
    private ViewBatchPump<DispatcherQueuePriority>? _pump;
    private bool _resolved;

    // 面板的 DispatcherQueue 由 ViewSourcePipeline 传入；脱离 UI 线程时可能为 null。
    internal ViewScheduler(DispatcherQueue? queue)
        => _queueProvider = queue is null ? null : () => queue;

    // 面板在构造时可能还没挂上 UI 线程：队列推迟到第一次 Schedule 再取，取到之前每一次都重试。
    internal ViewScheduler(Func<DispatcherQueue?> queueProvider)
        => _queueProvider = queueProvider ?? throw new ArgumentNullException(nameof(queueProvider));

    /// <inheritdoc />
    public DispatcherQueuePriority BatchPriority => DispatcherQueuePriority.Normal;

    /// <inheritdoc />
    public bool Schedule(Action batch, DispatcherQueuePriority priority)
    {
        var pump = ResolvePump();
        return pump is not null && pump.Schedule(batch, priority);
    }

    private ViewBatchPump<DispatcherQueuePriority>? ResolvePump()
    {
        if (_resolved && _pump is not null)
        {
            return _pump;
        }

        var queue = _queueProvider?.Invoke();
        if (queue is null)
        {
            // 还没拿到队列：保持未解析，下一次 Schedule 继续尝试（否则这一批永远被拒）。
            return null;
        }

        _pump = new ViewBatchPump<DispatcherQueuePriority>(
            (priority, action) => queue.TryEnqueue(priority, () => action()),
            DispatcherQueuePriority.Low);
        _resolved = true;
        return _pump;
    }
}
