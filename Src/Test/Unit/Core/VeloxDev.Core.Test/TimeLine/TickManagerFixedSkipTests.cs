using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using VeloxDev.TimeLine;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerFixedSkipTests
{
    [TestMethod]
    public async Task StepModeDebtBeyondMaxStepsIsRetainedUntilSkipped()
    {
        const int stepMs = 10;
        const int maxStepsPerCall = 3;
        var channel = $"skip-external-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var snapshots = new ConcurrentQueue<StepSnapshot>();
        var probe = new TickProbe
        {
            FixedUpdateCallback = e => snapshots.Enqueue(StepSnapshot.Capture(e))
        };

        TickManager.SetFixedUpdateInterval(stepMs, channel);
        TickManager.SetFixedUpdateMaxSteps(maxStepsPerCall, channel);
        TickManager.SetFixedUpdateMode(TickFixedMode.Step, channel);
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.SetFrameDriver(driver, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));

            Thread.Sleep(125);
            Assert.IsTrue(driver.Fire());

            var afterFirst = ReadFixedSampler(channel);
            Assert.AreEqual(maxStepsPerCall, probe.FixedUpdates, "one Advance delivers at most MaxStepsPerCall steps");
            Assert.IsGreaterThan((long)maxStepsPerCall, afterFirst.EarnedSteps,
                "the sleep must earn more steps than the per-call bound");
            Assert.AreEqual(afterFirst.EarnedSteps - maxStepsPerCall, afterFirst.PendingSteps,
                "steps beyond the per-call bound stay owed instead of being dropped");
            Assert.AreEqual(0L, afterFirst.SkippedSteps);

            var stats = TickManager.GetStatistics(channel);
            Assert.IsNotNull(stats);
            Assert.AreEqual(afterFirst.PendingSteps, stats.FixedPendingSteps);
            Assert.AreEqual(0L, stats.FixedSkippedSteps);

            var deliveredBeforeSkip = afterFirst.DeliveredSteps;
            TickManager.SkipFixedSteps(1_000_000, channel);
            Assert.AreEqual(afterFirst.PendingSteps, ReadFixedSampler(channel).PendingSteps,
                "the request is queued and consumed by the pump, not by the caller");

            Assert.IsTrue(driver.Fire());
            var afterSkip = ReadFixedSampler(channel);
            Assert.AreEqual(0L, afterSkip.PendingSteps, "the skip request must clear the remaining debt");
            Assert.IsGreaterThan(0L, afterSkip.SkippedSteps);
            Assert.AreEqual(afterSkip.EarnedSteps, afterSkip.DeliveredSteps);
            Assert.AreEqual(
                afterSkip.DeliveredSteps - afterSkip.SkippedSteps,
                (long)probe.FixedUpdates,
                "only skipped steps lack a hook invocation");
            Assert.IsGreaterThan(deliveredBeforeSkip, afterSkip.DeliveredSteps,
                "the wake still delivers its per-call slice before consuming the skip request");

            var finalStats = TickManager.GetStatistics(channel);
            Assert.IsNotNull(finalStats);
            Assert.AreEqual(0L, finalStats.FixedPendingSteps);
            Assert.AreEqual(afterSkip.SkippedSteps, finalStats.FixedSkippedSteps);

            // 清空记录，验证跳过后的下一步序号从已记账的交付数之后继续。
            while (snapshots.TryDequeue(out _)) { }
            var deliveredAfterSkip = afterSkip.DeliveredSteps;
            Thread.Sleep(25);
            Assert.IsTrue(driver.Fire());
            Assert.IsTrue(snapshots.TryDequeue(out var next));
            Assert.AreEqual(deliveredAfterSkip + 1, next.FixedStepIndex,
                "step numbering continues after the accounted skips");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task SkipFixedStepsInsideHookIsPickedUpBeforeBatchEnds()
    {
        const int stepMs = 10;
        const int maxStepsPerCall = 3;
        var channel = $"skip-inside-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var snapshots = new ConcurrentQueue<StepSnapshot>();
        var hookCalls = 0;
        var probe = new TickProbe
        {
            FixedUpdateCallback = e =>
            {
                snapshots.Enqueue(StepSnapshot.Capture(e));
                if (Interlocked.Increment(ref hookCalls) == 1)
                    TickManager.SkipFixedSteps(1_000_000, channel);
            }
        };

        TickManager.SetFixedUpdateInterval(stepMs, channel);
        TickManager.SetFixedUpdateMaxSteps(maxStepsPerCall, channel);
        TickManager.SetFixedUpdateMode(TickFixedMode.Step, channel);
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.SetFrameDriver(driver, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));
            Thread.Sleep(125);
            Assert.IsTrue(driver.Fire());

            var sampler = ReadFixedSampler(channel);
            Assert.AreEqual(maxStepsPerCall, probe.FixedUpdates,
                "the current per-step slice is already delivered and keeps invoking hooks");
            Assert.AreEqual(0L, sampler.PendingSteps,
                "the in-hook skip request must be consumed between steps, not deferred to the next wake");
            Assert.IsGreaterThan(0L, sampler.SkippedSteps);
            Assert.AreEqual(sampler.EarnedSteps, sampler.DeliveredSteps);
            Assert.AreEqual(sampler.DeliveredSteps - sampler.SkippedSteps, (long)probe.FixedUpdates);

            var steps = snapshots.ToArray();
            Assert.AreEqual(maxStepsPerCall, steps.Length);
            Assert.AreEqual(0L, steps[0].FixedSkippedSteps, "the skip lands after the first hook returns");
            Assert.AreEqual(steps[0].FixedEarnedSteps - 1, steps[0].FixedPendingSteps);

            var last = steps[^1];
            Assert.AreEqual((long)maxStepsPerCall, last.FixedStepIndex);
            Assert.AreEqual(sampler.SkippedSteps, last.FixedSkippedSteps);
            Assert.AreEqual(0L, last.FixedPendingSteps,
                "pending reported after the skipped debt is accounted is drained down to zero");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task PendingDebtUsesCooperativeCatchUpWait()
    {
        var scheduler = new ManualScheduler();
        TimerCore.RegisterTimerWaitScheduler(scheduler);
        var channel = $"skip-catchup-{Guid.NewGuid():N}";
        try
        {
            TickManager.SetUseAsyncLoop(true, channel);
            TickManager.SetTargetFPS(1, channel);
            TickManager.SetFixedUpdateInterval(200, channel);
            TickManager.SetFixedUpdateMaxSteps(1, channel);
            TickManager.SetFixedUpdateMode(TickFixedMode.Step, channel);
            var probe = new TickProbe();
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.Start(channel);

            var wait = await WaitForArmedAsync(scheduler);
            Assert.IsNotNull(wait, "the async pump must arm its wait on the registered backend");

            Thread.Sleep(650);
            var schedulesBefore = wait!.ScheduleCount;
            Assert.IsTrue(wait.Fire());
            Assert.IsTrue(
                await WaitUntilAsync(() => wait.ScheduleCount > schedulesBefore, 5_000),
                "the pump must re-arm after a frame");
            Assert.IsTrue(
                wait.LastInterval > TimeSpan.Zero && wait.LastInterval <= TimeSpan.FromMilliseconds(2),
                $"owed debt must arm the cooperative catch-up yield instead of spinning; armed {wait.LastInterval.TotalMilliseconds:F2}ms");

            var catchUpWakes = 0;
            var drained = false;
            for (var i = 0; i < 20; i++)
            {
                if (ReadFixedSampler(channel).PendingSteps == 0)
                {
                    drained = true;
                    break;
                }

                var before = wait.ScheduleCount;
                Assert.IsTrue(wait.Fire(), "precondition: the catch-up wait must be armed");
                Assert.IsTrue(
                    await WaitUntilAsync(() => wait.ScheduleCount > before, 5_000),
                    "the pump must re-arm while repaying debt");

                if (ReadFixedSampler(channel).PendingSteps > 0)
                {
                    Assert.IsTrue(
                        wait.LastInterval > TimeSpan.Zero && wait.LastInterval <= TimeSpan.FromMilliseconds(2),
                        $"every catch-up wake must wait the cooperative yield; armed {wait.LastInterval.TotalMilliseconds:F2}ms");
                    catchUpWakes++;
                    continue;
                }

                drained = true;
                Assert.IsTrue(
                    wait.LastInterval > TimeSpan.FromMilliseconds(2),
                    $"after the debt is repaid the pump returns to the step boundary wait; armed {wait.LastInterval.TotalMilliseconds:F2}ms");
                break;
            }

            Assert.IsTrue(drained, "debt must drain across bounded catch-up iterations");
            Assert.IsGreaterThan(0, catchUpWakes, "precondition: the hitch leaves pending debt to repay");
            var drainedSampler = ReadFixedSampler(channel);
            Assert.AreEqual(0L, drainedSampler.PendingSteps, "retained debt must eventually be repaid");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
            TimerCore.UnregisterTimerWaitScheduler();
        }
    }

    [TestMethod]
    public void SkipFixedStepsIgnoresNonPositiveAndDoesNotCreateAbsentChannel()
    {
        var absent = $"skip-absent-{Guid.NewGuid():N}";
        Assert.IsFalse(TickManager.ChannelNames.Contains(absent));

        TickManager.SkipFixedSteps(5, absent);
        TickManager.SkipFixedSteps(0, absent);
        TickManager.SkipFixedSteps(-3, absent);

        Assert.IsFalse(TickManager.ChannelNames.Contains(absent), "skip must not create an absent channel");
        Assert.IsNull(TickManager.GetStatistics(absent));
    }

    private static async Task<ManualWait?> WaitForArmedAsync(ManualScheduler scheduler, int timeoutMilliseconds = 3_000)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < timeoutMilliseconds)
        {
            var waits = scheduler.Snapshot();
            for (var i = waits.Length - 1; i >= 0; i--)
            {
                if (waits[i].IsArmed && waits[i].ScheduleCount > 0) return waits[i];
            }
            await Task.Delay(5);
        }
        return null;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < timeoutMilliseconds)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }
        return condition();
    }

    private static ICompensatingTimeSampler ReadFixedSampler(string channel)
    {
        var channels = typeof(TickManager)
            .GetField("_channels", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;

        var tryGetValue = channels.GetType().GetMethod("TryGetValue")!;
        var arguments = new object?[] { channel, null };
        Assert.IsTrue(tryGetValue.Invoke(channels, arguments) is true);

        var loop = arguments[1]!;
        return (ICompensatingTimeSampler)loop
            .GetType()
            .GetField("_fixedSampler", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(loop)!;
    }

    private readonly record struct StepSnapshot(
        long FixedStepIndex,
        long FixedEarnedSteps,
        long FixedPendingSteps,
        long FixedSkippedSteps)
    {
        public static StepSnapshot Capture(FrameEventArgs e)
            => new(
                e.FixedStepIndex,
                e.FixedEarnedSteps,
                e.FixedPendingSteps,
                e.FixedSkippedSteps);
    }
}
