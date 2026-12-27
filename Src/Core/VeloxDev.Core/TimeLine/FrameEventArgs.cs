namespace VeloxDev.TimeLine;

/// <summary>The event args a tick pump hands to a tick behaviour's hooks, carrying the two clock readings and the
/// frame-rate pair. One instance is reused for every hook of a frame, so a hook must not hold on to it.</summary>
public class FrameEventArgs : TimeLineEventArgs
{
    /// <summary>Frames the pump actually produced per second.</summary>
    public int CurrentFPS { get; internal set; } = 0;

    /// <summary>Frames per second the channel was asked for.</summary>
    public int TargetFPS { get; internal set; } = 0;

    /// <summary>
    /// How far the channel's fixed-step clock has advanced into the next fixed step, as a fraction in [0, 1), for
    /// interpolating between the previous and the latest fixed states.
    /// </summary>
    /// <remarks>
    /// It is <c>0</c> for a FixedUpdate frame because a fixed step sits on the boundary, <c>0</c> while fixed steps
    /// are still owed (see <see cref="VeloxDev.Timing.ICompensatingTimeSampler.PendingSteps"/>), and
    /// <see cref="FixedAccumulatorFraction"/> for a FixedBatch frame. Like the rest of this pooled object, the value
    /// belongs to the frame that produced it and must not be cached across frames.
    /// </remarks>
    public double FixedInterpolationAlpha { get; internal set; } = 0d;

    /// <summary>
    /// The 1-based ordinal of the last fixed step delivered by this callback or stage, or zero when no fixed step
    /// has been delivered. FixedUpdate reports the current step, FixedBatch the last step of the batch, and
    /// Update/LateUpdate the most recently delivered fixed step.
    /// </summary>
    public long FixedStepIndex { get; internal set; } = 0;

    /// <summary>Total fixed steps earned from elapsed time since the sampler's epoch basis.</summary>
    public long FixedEarnedSteps { get; internal set; } = 0;

    /// <summary>The fixed steps still owed after the work delivered by this callback.</summary>
    public long FixedPendingSteps { get; internal set; } = 0;

    /// <summary>The nominal fixed step duration, or <see cref="TimeSpan.Zero"/> when unset.</summary>
    public TimeSpan FixedStep { get; internal set; } = TimeSpan.Zero;

    /// <summary>The sub-step remainder as a fraction of <see cref="FixedStep"/>, in [0, 1).</summary>
    public double FixedAccumulatorFraction { get; internal set; } = 0d;

    /// <summary>The time-source epoch the fixed-step sampler is anchored to.</summary>
    public long FixedEpoch { get; internal set; } = 0;

    /// <summary>Cumulative fixed steps accounted without callbacks since the sampler was reset.</summary>
    public long FixedSkippedSteps { get; internal set; } = 0;
}
