using System.Diagnostics;
using VeloxDev.Timing;

namespace VeloxDev.TransitionSystem;

/// <summary>
/// A <see cref="FramePacerCore"/> that waits on the shared high-resolution timer and posts the continuation to a UI
/// dispatcher supplied by the adapter.
/// </summary>
/// <remarks>
/// <para>
/// Platform timers inherit the OS timer resolution (about 15.6 ms on Windows by default) or the thread-pool timer
/// queue (millisecond granularity with multi-millisecond jitter on Unix). Waiting on the shared <c>VeloxDev.Timing</c>
/// scheduler instead and posting the result to the UI thread keeps both the cadence and the single-threaded
/// continuation contract the sampling loop needs.
/// </para>
/// <para>
/// A stale post from a superseded arm is rejected by comparing against the current deadline, and a refused post runs
/// the continuation on the waiting thread instead, matching the fallback a closed dispatcher already received.
/// </para>
/// </remarks>
public abstract class DispatchedFramePacer : FramePacerCore
{
    private readonly PreciseTimerWait _wait = new();
    private readonly Action _fireChecked;
    private long _deadline = long.MaxValue;
    private volatile bool _disposed;

    /// <summary>Creates the pacer; the adapter supplies the dispatcher through <see cref="TryPost"/>.</summary>
    protected DispatchedFramePacer()
    {
        _fireChecked = FireChecked;
    }

    /// <summary>Posts <paramref name="action"/> to the host's UI dispatcher; returns <see langword="false"/> when the queue refuses it.</summary>
    /// <param name="action">The continuation to enqueue on the UI thread.</param>
    protected abstract bool TryPost(Action action);

    /// <inheritdoc />
    protected override void Arm(TimeSpan interval)
    {
        if (_disposed)
        {
            Fire();
            return;
        }

        if (interval <= TimeSpan.Zero) interval = TimeSpan.FromTicks(1);
        var delta = TimeConversion.SpanToTicks(interval, TimeConversion.DefaultTicksPerSecond);
        if (delta <= 0) delta = 1;

        Volatile.Write(ref _deadline, Stopwatch.GetTimestamp() + delta);
        _wait.CancelPending();
        _wait.Schedule(
            OnDue,
            TimeConversion.TicksToTimeSpan(delta, TimeConversion.DefaultTicksPerSecond),
            CancellationToken.None);
    }

    /// <inheritdoc />
    protected override void Disarm()
    {
        Volatile.Write(ref _deadline, long.MaxValue);
        _wait.CancelPending();
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _disposed = true;
        base.Dispose();
        _wait.Dispose();
    }

    // 定时器线程到期：投回 UI 线程；队列拒绝时就地放行，调用方会走自己的编组回退。
    private void OnDue()
    {
        if (_disposed) return;
        if (TryPost(_fireChecked)) return;
        FireChecked();
    }

    private void FireChecked()
    {
        if (_disposed) return;

        var deadline = Volatile.Read(ref _deadline);
        if (deadline == long.MaxValue) return;

        // 0.1ms 容差吸收 Stopwatch ticks 与 TimeSpan 100ns 单位之间的取整；更早到达的是被取代的旧投递。
        var tolerance = Math.Max(1L, TimeConversion.DefaultTicksPerSecond / 10_000L);
        if (Stopwatch.GetTimestamp() + tolerance < deadline) return;

        Volatile.Write(ref _deadline, long.MaxValue);
        Fire();
    }
}
