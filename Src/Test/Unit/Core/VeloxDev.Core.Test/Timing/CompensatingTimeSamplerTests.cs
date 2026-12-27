using VeloxDev.Timing;

namespace VeloxDev.Core.Test.Timing;

/// <summary>
/// The contract that makes this sampler worth having: the number of steps delivered equals
/// <c>floor(elapsed / step)</c>, and it stays that way when the source jumps, when the clock stalls, and when the
/// per-call cap bites.
/// </summary>
/// <remarks>
/// Every assertion here is an exact integer comparison against a hand-driven clock. That is the point of the
/// <see cref="FakeTimeSource"/> rig: the behaviour under test is arithmetic, and a test that measured it against
/// real time could only ever assert a ratio.
/// </remarks>
[TestClass]
public class CompensatingTimeSamplerTests
{
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(10);

    /// <summary>A sampler with the per-call bound lifted, so the pure count invariant is what is being observed.</summary>
    private static CompensatingTimeSampler Unbounded(FakeTimeSource source)
        => new(source, Step) { MaxStepsPerCall = int.MaxValue };

    [TestMethod]
    public void DoesNotPushUntilAStepIsOwed()
    {
        var source = new FakeTimeSource();
        var sampler = Unbounded(source);

        Assert.AreEqual(0, sampler.Advance(out var sample));
        Assert.AreEqual(default(TimeSample), sample, "nothing owed must report an empty sample, not a zero-length step");

        source.Advance(TimeSpan.FromMilliseconds(9));
        Assert.AreEqual(0, sampler.Advance(out _));
        Assert.AreEqual(0, sampler.PendingSteps);
    }

    [TestMethod]
    public void CarriesTheSubStepRemainderAcrossCalls()
    {
        var source = new FakeTimeSource();
        var sampler = Unbounded(source);

        // 6ms 不够一步——按「每次取整、余数丢掉」的写法这 6ms 会永远消失。
        source.Advance(TimeSpan.FromMilliseconds(6));
        Assert.AreEqual(0, sampler.Advance(out _));

        // 再给 4ms，凑满第一步。余数被携带，所以这一步才存在。
        source.Advance(TimeSpan.FromMilliseconds(4));
        Assert.AreEqual(1, sampler.Advance(out var first));
        Assert.AreEqual(Step, first.Delta);
        Assert.AreEqual(1, first.Step);
        Assert.AreEqual(Step, first.Total);

        source.Advance(TimeSpan.FromMilliseconds(6));
        Assert.AreEqual(0, sampler.Advance(out _));
        source.Advance(TimeSpan.FromMilliseconds(4));
        Assert.AreEqual(1, sampler.Advance(out var second));
        Assert.AreEqual(2, second.Step);
        Assert.AreEqual(TimeSpan.FromMilliseconds(20), second.Total);
    }

    [TestMethod]
    public void TheDeliveredCountEqualsFloorOfElapsedOverStep()
    {
        var source = new FakeTimeSource();
        var sampler = Unbounded(source);

        // 一段不规则的推进序列：如果哪一步用了取整或者丢余数，累计值就会在这里对上不上。
        long[] advances = [3, 4, 6, 1, 11, 2, 7, 5, 9, 4, 13, 6, 2, 8];
        long elapsedTicks = 0;
        long delivered = 0;

        foreach (var ms in advances)
        {
            source.Advance(TimeSpan.FromMilliseconds(ms));
            elapsedTicks += TimeSpan.FromMilliseconds(ms).Ticks;

            var count = sampler.Advance(out var sample);
            delivered += count;

            Assert.AreEqual(
                elapsedTicks / Step.Ticks,
                delivered,
                $"after {ms}ms the delivered count must still be floor(elapsed/step)");

            if (count <= 0) continue;

            // 固定步长而不是实测增量：消费方每步拿到的间隔必须一样，否则积分出来的轨迹不可复现。
            Assert.AreEqual(Step, sample.Delta);
            Assert.AreEqual(delivered, sample.Step);

            // Total 由步数派生，所以它永远不吃余数——这正是它能当积分基准的原因。
            Assert.AreEqual(TimeSpan.FromTicks(delivered * Step.Ticks), sample.Total);
            Assert.IsTrue(
                source.Position - sample.Total < Step,
                $"the sub-step remainder must stay out of Total (position {source.Position}, total {sample.Total})");
        }
    }

    [TestMethod]
    public void TheCapDefersTheBurstInsteadOfDiscardingIt()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step) { MaxStepsPerCall = 4 };

        source.AdvanceSteps(10, Step);

        Assert.AreEqual(4, sampler.Advance(out _));
        Assert.AreEqual(6, sampler.PendingSteps, "the cap must leave the rest owed, not forgive it");

        // 时钟不再前进，欠账仍要补完。今天的 FixedUpdateLoop 正是在这个位置丢步：它推完一次就把
        // lastFixedUpdateTime 设为当前时间，超出的余数直接消失，于是推送总数永久少于墙钟。
        Assert.AreEqual(4, sampler.Advance(out _));
        Assert.AreEqual(2, sampler.Advance(out _));
        Assert.AreEqual(0, sampler.Advance(out _));
        Assert.AreEqual(0, sampler.PendingSteps);
        Assert.AreEqual(0, sampler.SkippedSteps, "deferring is not skipping");
    }

    [TestMethod]
    public void PendingStepsTellATruncationFromBeingCaughtUp()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step) { MaxStepsPerCall = 4 };

        // 刚好在上限内：推完之后没有欠账，与「被上限截断」必须能区分开——否则无从判断欠了多少。
        source.AdvanceSteps(4, Step);
        Assert.AreEqual(4, sampler.Advance(out _));
        Assert.AreEqual(0, sampler.PendingSteps);

        source.AdvanceSteps(6, Step);
        Assert.AreEqual(4, sampler.Advance(out _));
        Assert.AreEqual(2, sampler.PendingSteps);
    }

    [TestMethod]
    public void DebtPastTheOldPendingBoundIsRetainedAndRepaid()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step) { MaxStepsPerCall = 2 };

        // 一次欠 50 步：不再有积欠上限，欠账全部保留，按 MaxStepsPerCall 分批偿还。
        source.AdvanceSteps(50, Step);

        Assert.AreEqual(2, sampler.Advance(out _));
        Assert.AreEqual(48, sampler.PendingSteps, "no step is dropped by the sampler");
        Assert.AreEqual(50, sampler.EarnedSteps);
        Assert.AreEqual(2, sampler.DeliveredSteps);
        Assert.AreEqual(0, sampler.SkippedSteps);

        var delivered = 2;
        int count;
        while ((count = sampler.Advance(out _)) > 0) delivered += count;

        Assert.AreEqual(50, delivered, "every owed step is repaid");
        Assert.AreEqual(0, sampler.PendingSteps);
        Assert.AreEqual(50, sampler.DeliveredSteps);
        Assert.AreEqual(0, sampler.SkippedSteps);
    }

    [TestMethod]
    public void AdvanceAllDeliversEveryPendingStepInOneCall()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step) { MaxStepsPerCall = 2 };

        source.AdvanceSteps(75, Step);

        var count = sampler.AdvanceAll(out var sample);
        Assert.AreEqual(75L, count, "AdvanceAll ignores MaxStepsPerCall and drains all owed steps");
        Assert.AreEqual(0L, sampler.PendingSteps);
        Assert.AreEqual(75L, sampler.DeliveredSteps);
        Assert.AreEqual(75L, sampler.EarnedSteps);
        Assert.AreEqual(Step, sample.Delta);
        Assert.AreEqual(TimeSpan.FromTicks(75 * Step.Ticks), sample.Total);
        Assert.AreEqual(75L, sample.Step);
        Assert.AreEqual(sampler.Epoch, sample.Epoch);

        Assert.AreEqual(0L, sampler.AdvanceAll(out var empty), "nothing owed delivers nothing");
        Assert.AreEqual(default(TimeSample), empty);
    }

    [TestMethod]
    public void AdvanceAllKeepsTheSubStepRemainder()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step) { MaxStepsPerCall = 1 };

        source.Advance(TimeSpan.FromMilliseconds(36));
        Assert.AreEqual(3L, sampler.AdvanceAll(out var sample));
        Assert.AreEqual(0.6, sampler.AccumulatorFraction, 1e-9, "6 ms of remainder over a 10 ms step");
        Assert.AreEqual(TimeSpan.FromMilliseconds(30), sample.Total);

        source.Advance(TimeSpan.FromMilliseconds(4));
        Assert.AreEqual(1L, sampler.AdvanceAll(out var second));
        Assert.AreEqual(4L, second.Step);
        Assert.AreEqual(0d, sampler.AccumulatorFraction, 1e-12);
    }

    [TestMethod]
    public void AdvanceAllReturnsZeroAfterAnEpochRebase()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step);

        source.AdvanceSteps(5, Step);
        sampler.SkipPendingSteps(0);
        source.Seek(TimeSpan.Zero);

        Assert.AreEqual(0L, sampler.AdvanceAll(out var sample));
        Assert.AreEqual(default(TimeSample), sample);
        Assert.AreEqual(0L, sampler.PendingSteps);
        Assert.AreEqual(0L, sampler.DeliveredSteps);
    }

    [TestMethod]
    public void SkipPendingStepsAccountsForDebtWithoutCallbacks()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step) { MaxStepsPerCall = 2 };

        source.AdvanceSteps(10, Step);
        Assert.AreEqual(2, sampler.Advance(out var beforeSkip));
        Assert.AreEqual(8, sampler.PendingSteps);
        Assert.AreEqual(2, beforeSkip.Step);

        Assert.AreEqual(5L, sampler.SkipPendingSteps(5));
        Assert.AreEqual(3, sampler.PendingSteps);
        Assert.AreEqual(7, sampler.DeliveredSteps, "skipped steps advance the delivered count");
        Assert.AreEqual(5, sampler.SkippedSteps);

        Assert.AreEqual(3L, sampler.SkipPendingSteps(100), "skips clamp to the owed steps");
        Assert.AreEqual(0, sampler.PendingSteps);
        Assert.AreEqual(10, sampler.DeliveredSteps);
        Assert.AreEqual(8, sampler.SkippedSteps);

        Assert.AreEqual(0L, sampler.SkipPendingSteps(5), "nothing left to skip is a no-op");
        Assert.AreEqual(0L, sampler.SkipPendingSteps(0));
        Assert.AreEqual(0L, sampler.SkipPendingSteps(-3));
        Assert.AreEqual(8, sampler.SkippedSteps);

        // 之后交付的步序号接着被跳过的欠账往后走，虚拟总时间按交付计数派生。
        source.AdvanceSteps(2, Step);
        Assert.AreEqual(2, sampler.Advance(out var afterSkip));
        Assert.AreEqual(12, afterSkip.Step);
        Assert.AreEqual(TimeSpan.FromTicks(12 * Step.Ticks), afterSkip.Total);
    }

    [TestMethod]
    public void MetadataReadsExposeTheSamplerAccounting()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step) { MaxStepsPerCall = 1 };

        var initialEpoch = sampler.Epoch;
        Assert.AreEqual(0L, sampler.EarnedSteps);
        Assert.AreEqual(0L, sampler.DeliveredSteps);
        Assert.AreEqual(0L, sampler.SkippedSteps);
        Assert.AreEqual(0d, sampler.AccumulatorFraction);

        source.Advance(TimeSpan.FromMilliseconds(26));
        Assert.AreEqual(1, sampler.Advance(out _));
        Assert.AreEqual(2L, sampler.EarnedSteps);
        Assert.AreEqual(1L, sampler.DeliveredSteps);
        Assert.AreEqual(1L, sampler.PendingSteps);
        Assert.AreEqual(0.6, sampler.AccumulatorFraction, 1e-9);
        Assert.AreEqual(initialEpoch, sampler.Epoch);

        source.Pause();
        source.Resume();
        Assert.AreEqual(0, sampler.Advance(out _), "a rebase discards the debt instead of paying it");
        Assert.AreEqual(initialEpoch + 2, sampler.Epoch);
        Assert.AreEqual(sampler.DeliveredSteps, sampler.EarnedSteps,
            "the rebase re-anchors earned debt to the delivered count");
        Assert.AreEqual(0d, sampler.AccumulatorFraction, 1e-12);

        sampler.SkipPendingSteps(1);
        Assert.AreEqual(0L, sampler.SkippedSteps, "no debt to skip after the rebase reset");
    }

    [TestMethod]
    public void ARebaseDiscardsTheDebtInsteadOfPayingIt()
    {
        var source = new FakeTimeSource();
        var sampler = Unbounded(source);

        source.AdvanceSteps(5, Step);
        Assert.AreEqual(5, sampler.Advance(out _));

        // 往回跳：这是 rebase。照常结算会还出负账——「次数永远精确」唯独经不起这一条。
        source.Seek(TimeSpan.Zero);
        Assert.AreEqual(0, sampler.Advance(out _));
        Assert.AreEqual(0, sampler.PendingSteps);

        // 步序号跨过 seek 保持连续，位置从原点重新攒起。
        source.AdvanceSteps(2, Step);
        Assert.AreEqual(2, sampler.Advance(out var sample));
        Assert.AreEqual(7, sample.Step);
    }

    [TestMethod]
    public void PausingDiscardsTheSubStepRemainderRatherThanBankingIt()
    {
        var source = new FakeTimeSource();
        var sampler = Unbounded(source);

        source.Advance(TimeSpan.FromMilliseconds(9));
        Assert.AreEqual(0, sampler.Advance(out _));

        // 暂停是一次 rebase。那 9ms 在暂停期间既不该被偿还，也不该攒到恢复之后——
        // 恢复后它不再是新基准下的一段时间。
        source.Pause();
        source.Resume();

        Assert.AreEqual(0, sampler.Advance(out _));
        source.Advance(TimeSpan.FromMilliseconds(10));
        Assert.AreEqual(1, sampler.Advance(out _));
    }

    [TestMethod]
    public void ChangingTheStepDropsTheRemainderMeasuredInTheOldStep()
    {
        var source = new FakeTimeSource();
        var sampler = Unbounded(source);

        source.Advance(TimeSpan.FromMilliseconds(9));
        Assert.AreEqual(0, sampler.Advance(out _));

        // 运行时换挡（SetFixedUpdateInterval）：9ms 是旧步长的九成，不是新步长的九成。
        sampler.Step = TimeSpan.FromMilliseconds(25);
        Assert.AreEqual(0, sampler.Advance(out _));

        source.Advance(TimeSpan.FromMilliseconds(25));
        Assert.AreEqual(1, sampler.Advance(out var sample));
        Assert.AreEqual(TimeSpan.FromMilliseconds(25), sample.Delta, "the reported delta follows the new step");
    }

    [TestMethod]
    public void ResetRePrimesTheClockAndClearsEveryCounter()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step) { MaxStepsPerCall = 1 };

        source.AdvanceSteps(5, Step);
        Assert.AreEqual(1, sampler.Advance(out _));
        Assert.IsTrue(sampler.PendingSteps > 0);

        sampler.Reset();

        Assert.AreEqual(0, sampler.PendingSteps);
        Assert.AreEqual(0, sampler.SkippedSteps);
        Assert.AreEqual(0, sampler.Advance(out _), "the step numbering restarts from the new anchor");
        source.AdvanceSteps(1, Step);
        Assert.AreEqual(1, sampler.Advance(out var sample));
        Assert.AreEqual(1, sample.Step);
    }

    [TestMethod]
    public void AStepOfZeroOrLessIsRejected()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CompensatingTimeSampler(source, TimeSpan.Zero));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CompensatingTimeSampler(source, TimeSpan.FromMilliseconds(-10)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => sampler.Step = TimeSpan.Zero);
    }

    [TestMethod]
    public void MaxStepsPerCallMustAllowAtLeastOne()
    {
        var source = new FakeTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => sampler.MaxStepsPerCall = 0);
    }

    [TestMethod]
    public void ANullSourceIsRejected()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new CompensatingTimeSampler(null!, Step));
    }

    [TestMethod]
    public void AgainstTheDefaultSourceTheStepsTrackItsOwnClock()
    {
        // 手驱动的替身证明了算术，这一条证明单位换算没有错：默认源以 Stopwatch 频率计数，而步长是 TimeSpan，
        // 两者一旦弄混就会出现上千倍的偏差，而那在替身上看不出来。
        var source = new TimeSourceCore();
        var sampler = new CompensatingTimeSampler(source, Step) { MaxStepsPerCall = 1024 };

        System.Threading.Thread.Sleep(60);

        long pushed = 0;
        int count;
        while ((count = sampler.Advance(out var sample)) > 0)
        {
            Assert.AreEqual(Step, sample.Delta);
            pushed += count;
        }

        // 推完之后不再有欠账，所以剩下的未成步余数必然小于一步。
        var pushedTime = TimeSpan.FromTicks(pushed * Step.Ticks);
        Assert.IsTrue(pushedTime <= source.Position, "steps must never run ahead of the source");
        Assert.IsTrue(
            source.Position - pushedTime < TimeSpan.FromMilliseconds(11),
            $"after draining, at most a sub-step may remain (position {source.Position}, pushed {pushedTime})");
    }

    [TestMethod]
    public void ARebaseBetweenTheEpochAndTicksReadsIsNotPaidAsABurst()
    {
        var source = new ScriptedTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step)
        {
            MaxStepsPerCall = int.MaxValue,
        };

        source.Advance(TimeSpan.FromTicks(Step.Ticks * 3));
        Assert.AreEqual(3, sampler.Advance(out _));

        // 下一次 Advance 会在「读完 epoch、还没读 ticks」的窗口里发生一次向前 seek。两次读各自都对，
        // 但配起来是「旧 epoch + 新位置」——照常结算就会补出一串从未发生过的步。
        source.OnTicksRead = s => s.Rebase(s.Ticks + TimeSpan.FromSeconds(5).Ticks);

        Assert.AreEqual(
            0,
            sampler.Advance(out _),
            "a rebase landing between the two reads must be seen, not paid as a burst");
    }

    [TestMethod]
    public void ResetDoesNotBankARebaseThatLandsBetweenItsReads()
    {
        var source = new ScriptedTimeSource();
        var sampler = new CompensatingTimeSampler(source, Step);

        source.Advance(TimeSpan.FromTicks(Step.Ticks * 3));
        Assert.AreEqual(3, sampler.Advance(out _));

        // Reset 的两次读之间来一次向前 seek。只按先后存下两次读，就会把「新 epoch + 旧位置」当成基准，
        // 于是下一次 Advance 把这 5 秒全部结算成欠账。
        source.OnEpochRead = s => s.Rebase(s.Ticks + TimeSpan.FromSeconds(5).Ticks);

        sampler.Reset();

        Assert.AreEqual(0, sampler.Advance(out _), "Reset must anchor after the rebase, not before it");
    }
}

/// <summary>
/// A hand-driven source whose reads can run a scripted action before the value is returned.
/// </summary>
/// <remarks>
/// A plain field cannot expose the window between <see cref="Epoch"/> and <see cref="Ticks"/>: two reads of plain
/// fields are indistinguishable from a coherent pair. This source lets a test make a rebase land inside that window,
/// which is the only way the sampler's missing coherence check is observable.
/// </remarks>
internal sealed class ScriptedTimeSource : ITimeSource
{
    private long _ticks;
    private long _epoch;

    public long TicksPerSecond => TimeSpan.TicksPerSecond;

    public long Ticks
    {
        get
        {
            var hook = OnTicksRead;
            OnTicksRead = null;
            hook?.Invoke(this);
            return _ticks;
        }
    }

    public TimeSpan Position => TimeConversion.TicksToTimeSpan(_ticks, TicksPerSecond);

    public double Rate => 1d;

    public bool IsPaused => false;

    public bool IsAdvancing => true;

    public long Epoch
    {
        get
        {
            var hook = OnEpochRead;
            OnEpochRead = null;
            hook?.Invoke(this);
            return _epoch;
        }
    }

    /// <summary>Runs once, inside the next <see cref="Ticks"/> read, before the value is returned.</summary>
    public Action<ScriptedTimeSource>? OnTicksRead { get; set; }

    /// <summary>Runs once, inside the next <see cref="Epoch"/> read, before the value is returned.</summary>
    public Action<ScriptedTimeSource>? OnEpochRead { get; set; }

    /// <summary>Moves the position without rebasing.</summary>
    public void Advance(TimeSpan amount) => _ticks += amount.Ticks;

    /// <summary>Moves the position and bumps the epoch together, as a seek does.</summary>
    public void Rebase(long ticks)
    {
        _ticks = ticks;
        _epoch++;
    }

    public Task WaitWhileStalledAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
