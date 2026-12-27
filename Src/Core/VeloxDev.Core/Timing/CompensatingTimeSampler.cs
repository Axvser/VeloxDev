namespace VeloxDev.Timing;

/// <summary>
/// Default <see cref="ICompensatingTimeSampler"/>: a fixed-step accumulator whose delivered step count equals
/// <c>floor(elapsed / <see cref="Step"/>)</c> with no drift.
/// </summary>
/// <remarks>
/// Three quantities, kept apart on purpose, because collapsing any two of them is what makes a fixed-step loop
/// drift:
/// <list type="bullet">
/// <item><c>_acc</c> — time not yet worth a whole step. Carried, never rounded away; this is the no-drift part.</item>
/// <item><c>_earned</c> — steps time has paid for. Under a cap this runs ahead of what has been handed out.</item>
/// <item><c>_delivered</c> — steps actually reported or accounted for. The virtual clock is this times
/// <see cref="Step"/>, so it stays a function of the integer count and never of a measured interval.</item>
/// </list>
/// <para>
/// All arithmetic is in the source's integer ticks: no float, so no accumulation error however long it runs, and
/// the count comparison is exact rather than approximate.
/// </para>
/// </remarks>
public sealed class CompensatingTimeSampler : TimeSamplerCore, ICompensatingTimeSampler
{
    /// <summary>Catch-up burst allowed per call when nothing else is specified.</summary>
    public const int DefaultMaxStepsPerCall = 8;

    private long _stepTicks;
    private TimeSpan _step;

    private int _maxStepsPerCall = DefaultMaxStepsPerCall;

    private long _lastTicks;
    private long _epoch;
    private long _acc;
    private long _earned;
    private long _delivered;
    private long _skipped;

    /// <summary>Creates the sampler over <paramref name="source"/> with the fixed <paramref name="step"/>.</summary>
    public CompensatingTimeSampler(ITimeSource source, TimeSpan step) : base(source)
    {
        Step = step;
        Reset();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Changing the step drops the sub-step remainder, which was measured as a fraction of the old step and is not
    /// a fraction of the new one. Steps already delivered are untouched, so the count stays continuous.
    /// </remarks>
    public TimeSpan Step
    {
        get => _step;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A fixed step must be positive.");
            }

            _step = value;
            _stepTicks = ToTicks(value);
            if (_stepTicks <= 0) _stepTicks = 1; // 总线单位比 TimeSpan 的 100ns 还粗时，一步至少占一个 tick
            _acc = 0;
        }
    }

    /// <inheritdoc />
    public int MaxStepsPerCall
    {
        get => _maxStepsPerCall;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "At least one step per call must be allowed.");
            }

            _maxStepsPerCall = value;
        }
    }

    /// <inheritdoc />
    public long PendingSteps => _earned - _delivered;

    /// <inheritdoc />
    public long EarnedSteps => _earned;

    /// <inheritdoc />
    public long DeliveredSteps => _delivered;

    /// <inheritdoc />
    public double AccumulatorFraction => _stepTicks > 0 ? _acc / (double)_stepTicks : 0d;

    /// <inheritdoc />
    public long Epoch => _epoch;

    /// <inheritdoc />
    public long SkippedSteps => _skipped;

    /// <inheritdoc />
    public TimeSpan TimeToNextStep
        => _earned > _delivered ? TimeSpan.Zero : ToTimeSpan(_stepTicks - _acc);

    /// <inheritdoc />
    public void Reset()
    {
        var (epoch, ticks) = ReadCoherentSample();
        _lastTicks = ticks;
        _epoch = epoch;
        _acc = 0;
        _earned = 0;
        _delivered = 0;
        _skipped = 0;
    }

    /// <inheritdoc />
    public int Advance(out TimeSample sample)
    {
        if (!TryAccumulate(out var epoch))
        {
            sample = default;
            return 0;
        }

        var pending = _earned - _delivered;
        var count = (int)Math.Min(pending, _maxStepsPerCall);
        _delivered += count;

        // Total 由交付步数派生，永远不吃余数——这正是它比「实测累计时间」更适合做积分基准的原因。
        sample = count > 0 ? CreateSample(_delivered, epoch) : default;
        return count;
    }

    /// <inheritdoc />
    public long AdvanceAll(out TimeSample sample)
    {
        if (!TryAccumulate(out var epoch))
        {
            sample = default;
            return 0;
        }

        var pending = _earned - _delivered;
        if (pending <= 0)
        {
            sample = default;
            return 0;
        }

        _delivered += pending;
        sample = CreateSample(_delivered, epoch);
        return pending;
    }

    /// <inheritdoc />
    public long SkipPendingSteps(long steps)
    {
        if (steps <= 0) return 0;

        var pending = _earned - _delivered;
        if (pending <= 0) return 0;

        var skipped = Math.Min(steps, pending);
        _delivered += skipped;
        _skipped += skipped;
        return skipped;
    }

    // 取源并推进累加器；返回 false 表示 epoch 已变、基准已重置，本次不交付任何步。
    private bool TryAccumulate(out long epoch)
    {
        var (currentEpoch, now) = ReadCoherentSample();

        // 总线 rebase（pause/resume/seek/SetRate）后累计基准失效：欠账按 epoch 丢弃，绝不事后补还。
        // 向后 seek 若照常结算会还出负账，向前 seek 会凭空补出一串从未发生过的步。
        // 暂停也走这条路，于是「暂停期间一步不欠」是构造性的，不需要额外判断。
        if (currentEpoch != _epoch)
        {
            _epoch = currentEpoch;
            _lastTicks = now;
            _acc = 0;
            _earned = _delivered;
            epoch = currentEpoch;
            return false;
        }

        var elapsed = now - _lastTicks;
        if (elapsed > 0)
        {
            _lastTicks = now;
            _acc += elapsed;

            // 先整步后余数：中间量都不超过累计值本身。
            _earned += _acc / _stepTicks;
            _acc %= _stepTicks;
        }

        epoch = currentEpoch;
        return true;
    }

    // Total 由交付步数派生，永远不吃余数——这正是它比「实测累计时间」更适合做积分基准的原因。
    private TimeSample CreateSample(long delivered, long epoch)
        => new(_step, TimeSpan.FromTicks(delivered * _step.Ticks), delivered, epoch);

    // epoch 与 ticks 必须来自同一时刻：先读 epoch、再读 ticks、再复核 epoch，两次 epoch 相等才接受。
    // rebase 只让 epoch 变，所以重试到稳定即可；否则夹在两次读之间的 rebase 会把旧 epoch 配上新位置，
    // 向前跳被结算成一大段欠账，向后跳被结算成负账。
    private (long Epoch, long Ticks) ReadCoherentSample()
    {
        if (Source is ICoherentTimeSource coherent)
            return coherent.ReadCoherentSample();

        while (true)
        {
            var epoch = Source.Epoch;
            var ticks = Source.Ticks;
            if (epoch == Source.Epoch)
                return (epoch, ticks);

            Thread.Sleep(1);
        }
    }
}
