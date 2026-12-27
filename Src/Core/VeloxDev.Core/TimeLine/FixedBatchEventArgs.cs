namespace VeloxDev.TimeLine;

/// <summary>
/// The event args a tick pump hands to a behaviour's <see cref="ITickable.InvokeFixedBatch"/> hook when the channel
/// runs in <see cref="TickFixedMode.Batch"/> mode. One pooled instance covers every fixed step of one pump wake and
/// is shared across all behaviours of that wake, so a hook must not hold on to it.
/// </summary>
/// <remarks>
/// Inherited <see cref="TimeLineEventArgs.DeltaTime"/> is the whole batch span (<see cref="Steps"/> times
/// <see cref="FrameEventArgs.FixedStep"/>), inherited <see cref="TimeLineEventArgs.TotalTime"/> is the virtual time
/// after the batch, and inherited <see cref="FrameEventArgs.FixedStepIndex"/> is the ordinal of the last step in the
/// batch. <see cref="FrameEventArgs.FixedPendingSteps"/> is zero because the wake delivered every owed step.
/// </remarks>
public sealed class FixedBatchEventArgs : FrameEventArgs
{
    /// <summary>The 1-based ordinal of the first fixed step in this batch.</summary>
    public long FirstStepIndex { get; internal set; } = 0;

    /// <summary>The number of fixed steps delivered by this batch; at least one.</summary>
    public long Steps { get; internal set; } = 0;
}
