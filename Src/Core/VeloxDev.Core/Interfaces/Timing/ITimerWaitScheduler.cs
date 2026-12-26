namespace VeloxDev.Timing;

/// <summary>
/// A host-provided wake-up backend for the timing module's internal waits, used instead of the module's own scheduler
/// thread when a host owns a frame source.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="TimerCore.RegisterTimerWaitScheduler"/> installs one process-wide backend. Waits created through the
/// default wait constructor are then handed to it; waits constructed with an explicit scheduler argument, hosts that
/// never register one, and older target frameworks keep the existing timing path.
/// </para>
/// <para>
/// The scheduler only decides when a wait completes. Cancellation, re-arming and releasing the continuation stay
/// with the wait object, so an implementation never receives a cancellation token and must not invoke a callback
/// after <see cref="ITimerWait.Cancel"/> or <see cref="IDisposable.Dispose"/> was called.
/// </para>
/// </remarks>
public interface ITimerWaitScheduler
{
    /// <summary>Creates one reusable wait handle for a single sampling loop.</summary>
    /// <returns>The wait handle owned by that loop until it is disposed.</returns>
    ITimerWait CreateWait();
}
