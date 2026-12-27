namespace VeloxDev.TimeLine;

/// <summary>
/// A host-owned render or vsync frame source that delivers frames to a consumer in place of its own timer.
/// </summary>
/// <remarks>
/// <para>
/// A consumer attaches to a driver to run on the host's own frame callbacks: <see cref="TickManager.SetFrameDriver(ITickFrameDriver?, string)"/>
/// replaces a tick channel's built-in timer pump, and <see cref="VeloxDev.TransitionSystem.HostFramePacer"/> drives a
/// transition sampling loop from the same source. Exactly one consumer may be attached to a driver at a time. The
/// consumer calls <see cref="Attach"/> once with a callback and calls <see cref="Detach"/> when it stops, when another
/// driver replaces this one, or when it is disposed.
/// </para>
/// <para>
/// The driver invokes the callback once per host frame — from a render, vsync or animation callback offered by the
/// host. Each invocation runs one step of the consumer on the calling thread. Each consumer still applies its own
/// pacing rules: a tick channel enforces its target frame rate and fixed-step catch-up rules, and a host frame pacer
/// quantizes the sampling loop's deadline grid to the observed host frame interval. A driver that calls back faster
/// than the target rate therefore does not raise the produced frame rate, and a driver that calls back slower produces
/// late frames rather than a catch-up burst.
/// </para>
/// <para>
/// <see cref="Attach"/> must return promptly and should not invoke the callback synchronously from inside
/// <see cref="Attach"/>; delivering the first frame after the call returns keeps attach and detach atomic with
/// respect to the consumer. Implementations cache any delegate created for the subscription once per attach so that
/// steady frames allocate nothing on the consumer's side; thread affinity belongs to the implementation, and the
/// callback is invoked on the thread the host raises frames on.
/// </para>
/// <para>
/// A callback invoked after <see cref="Detach"/> is ignored by the consumer, so even a driver that delivers a late
/// frame cannot run work after detach. Overlapping or reentrant callback invocations are dropped by a tick channel
/// while an iteration is already running; they are never run concurrently.
/// </para>
/// </remarks>
public interface ITickFrameDriver
{
    /// <summary>Starts delivering frames to <paramref name="onFrame"/>.</summary>
    /// <param name="onFrame">The callback to invoke once per host frame.</param>
    void Attach(Action onFrame);

    /// <summary>Stops delivering frames and releases whatever the host subscription holds.</summary>
    void Detach();
}
