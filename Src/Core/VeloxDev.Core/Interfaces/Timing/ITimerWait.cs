namespace VeloxDev.Timing;

/// <summary>
/// One reusable wait on an <see cref="ITimerWaitScheduler"/>.
/// </summary>
public interface ITimerWait : IDisposable
{
    /// <summary>
    /// Arms, or replaces, the pending wait so <paramref name="callback"/> is invoked once the interval has elapsed,
    /// at the host's earliest wake-up point at or after the deadline.
    /// </summary>
    /// <param name="interval">How long to wait before completing the wait.</param>
    /// <param name="callback">The action that completes the wait.</param>
    /// <exception cref="ArgumentNullException"><paramref name="callback"/> is null.</exception>
    void Schedule(TimeSpan interval, Action callback);

    /// <summary>Ends the pending wait without invoking its callback.</summary>
    void Cancel();
}
