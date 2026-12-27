namespace VeloxDev.TimeLine;

/// <summary>
/// An immutable snapshot of a tick channel's frame timing, fixed-step load and frame-budget counters, returned by
/// <see cref="TickManager.GetStatistics(string)"/>.
/// </summary>
/// <remarks>
/// <para>
/// The frame-interval statistics cover a rolling window of the most recent <see cref="IntervalWindowSize"/> intervals
/// between consecutive produced Update frames, measured in wall-clock time on the pump thread. The first frame of a
/// session has no preceding frame, so it contributes no interval. Percentiles use the nearest-rank definition.
/// </para>
/// <para>
/// Fixed-step counters are the sampler's values published by the pump after each advance. Counters and the interval
/// window reset when the channel stops; configuration such as <see cref="TargetFPS"/> and
/// <see cref="FrameBudgetMilliseconds"/> persists until it is changed or the channel is removed.
/// </para>
/// </remarks>
public sealed class TickChannelStatistics
{
    /// <summary>The number of recent frame intervals kept for the rolling statistics.</summary>
    public const int IntervalWindowSize = 256;

    internal TickChannelStatistics(
        int currentFPS,
        int targetFPS,
        long totalFrames,
        double averageFrameMilliseconds,
        double p50FrameMilliseconds,
        double p95FrameMilliseconds,
        double p99FrameMilliseconds,
        double maxFrameMilliseconds,
        long fixedPendingSteps,
        long fixedSkippedSteps,
        long longFrameCount,
        double frameBudgetMilliseconds)
    {
        CurrentFPS = currentFPS;
        TargetFPS = targetFPS;
        TotalFrames = totalFrames;
        AverageFrameMilliseconds = averageFrameMilliseconds;
        P50FrameMilliseconds = p50FrameMilliseconds;
        P95FrameMilliseconds = p95FrameMilliseconds;
        P99FrameMilliseconds = p99FrameMilliseconds;
        MaxFrameMilliseconds = maxFrameMilliseconds;
        FixedPendingSteps = fixedPendingSteps;
        FixedSkippedSteps = fixedSkippedSteps;
        LongFrameCount = longFrameCount;
        FrameBudgetMilliseconds = frameBudgetMilliseconds;
    }

    /// <summary>The number of Update frames the channel produced per wall-clock second.</summary>
    public int CurrentFPS { get; }

    /// <summary>The number of Update frames per second the channel was asked to produce.</summary>
    public int TargetFPS { get; }

    /// <summary>The number of Update frames produced since the channel last started.</summary>
    public long TotalFrames { get; }

    /// <summary>The mean wall-clock interval of the frames in the rolling window, in milliseconds.</summary>
    public double AverageFrameMilliseconds { get; }

    /// <summary>The 50th percentile of the frame intervals in the rolling window, in milliseconds.</summary>
    public double P50FrameMilliseconds { get; }

    /// <summary>The 95th percentile of the frame intervals in the rolling window, in milliseconds.</summary>
    public double P95FrameMilliseconds { get; }

    /// <summary>The 99th percentile of the frame intervals in the rolling window, in milliseconds.</summary>
    public double P99FrameMilliseconds { get; }

    /// <summary>The longest frame interval in the rolling window, in milliseconds.</summary>
    public double MaxFrameMilliseconds { get; }

    /// <summary>The number of fixed steps currently owed by the fixed-step sampler.</summary>
    public long FixedPendingSteps { get; }

    /// <summary>The number of fixed steps accounted without callbacks through <see cref="TickManager.SkipFixedSteps(long, string)"/> since the channel last started.</summary>
    public long FixedSkippedSteps { get; }

    /// <summary>
    /// The number of produced Update frames whose wall-clock interval exceeded
    /// <see cref="FrameBudgetMilliseconds"/> since the channel last started.
    /// </summary>
    public long LongFrameCount { get; }

    /// <summary>
    /// The frame budget in milliseconds, or <c>0</c> when budget accounting is disabled.
    /// </summary>
    public double FrameBudgetMilliseconds { get; }
}
