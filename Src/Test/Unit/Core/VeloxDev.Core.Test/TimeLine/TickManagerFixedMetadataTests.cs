using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using VeloxDev.TimeLine;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerFixedMetadataTests
{
    [TestMethod]
    public async Task StepModePopulatesFixedMetadataForEachStepAndUpdate()
    {
        const int stepMs = 10;
        const int maxStepsPerCall = 4;
        var channel = $"step-meta-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var fixedSnapshots = new ConcurrentQueue<FrameSnapshot>();
        var updateSnapshots = new ConcurrentQueue<FrameSnapshot>();
        var lateSnapshots = new ConcurrentQueue<FrameSnapshot>();
        var probe = new TickProbe
        {
            FixedUpdateCallback = e => fixedSnapshots.Enqueue(FrameSnapshot.Capture(e)),
            UpdateCallback = e => updateSnapshots.Enqueue(FrameSnapshot.Capture(e)),
            LateUpdateCallback = e => lateSnapshots.Enqueue(FrameSnapshot.Capture(e))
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

            Thread.Sleep(70);
            Assert.IsTrue(driver.Fire());

            var sampler = ReadFixedSampler(channel);
            var steps = fixedSnapshots.ToArray();
            Assert.AreEqual(maxStepsPerCall, steps.Length,
                "a wake slices delivery to MaxStepsPerCall and leaves the rest owed");
            Assert.AreEqual(maxStepsPerCall, probe.FixedUpdates);
            Assert.AreEqual(0, probe.FixedBatches);
            Assert.IsGreaterThan((long)maxStepsPerCall, sampler.EarnedSteps,
                "the sleep must earn more steps than the per-call bound");
            Assert.AreEqual(sampler.EarnedSteps - maxStepsPerCall, sampler.PendingSteps);

            var earned = steps[0].FixedEarnedSteps;
            Assert.AreEqual(sampler.EarnedSteps, earned);
            Assert.AreEqual(sampler.AccumulatorFraction, steps[0].FixedAccumulatorFraction, 1e-12);
            Assert.AreEqual(sampler.Epoch, steps[0].FixedEpoch);

            for (var i = 0; i < steps.Length; i++)
            {
                var step = steps[i];
                var index = i + 1L;
                Assert.AreEqual(index, step.FixedStepIndex, "FixedUpdate reports the current step ordinal");
                Assert.AreEqual(earned, step.FixedEarnedSteps);
                Assert.AreEqual(earned - index, step.FixedPendingSteps,
                    "pending reports the steps still owed after this step's delivered work");
                Assert.AreEqual(TimeSpan.FromMilliseconds(stepMs), step.FixedStep);
                Assert.AreEqual(TimeSpan.FromMilliseconds(stepMs), step.DeltaTime);
                Assert.AreEqual(TimeSpan.FromTicks(index * step.FixedStep.Ticks), step.TotalTime);
                Assert.AreEqual(0d, step.FixedInterpolationAlpha);
                Assert.AreEqual(sampler.AccumulatorFraction, step.FixedAccumulatorFraction, 1e-12);
                Assert.AreEqual(sampler.Epoch, step.FixedEpoch);
                Assert.AreEqual(0L, step.FixedSkippedSteps);
            }

            Assert.IsTrue(updateSnapshots.TryDequeue(out var update));
            Assert.IsTrue(lateSnapshots.TryDequeue(out var late));
            foreach (var frame in new[] { update, late })
            {
                Assert.AreEqual((long)maxStepsPerCall, frame.FixedStepIndex,
                    "Update/LateUpdate report the most recently delivered fixed step");
                Assert.AreEqual(earned, frame.FixedEarnedSteps);
                Assert.AreEqual(sampler.PendingSteps, frame.FixedPendingSteps);
                Assert.AreEqual(TimeSpan.FromMilliseconds(stepMs), frame.FixedStep);
                Assert.AreEqual(sampler.AccumulatorFraction, frame.FixedAccumulatorFraction, 1e-12);
                Assert.AreEqual(sampler.Epoch, frame.FixedEpoch);
                Assert.AreEqual(0L, frame.FixedSkippedSteps);
                Assert.AreEqual(0d, frame.FixedInterpolationAlpha,
                    "interpolation alpha stays zero while fixed steps are still owed");
            }
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task UpdateReportsZeroFixedStepIndexBeforeAnyStepIsDelivered()
    {
        var channel = $"step-meta-none-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var updateSnapshots = new ConcurrentQueue<FrameSnapshot>();
        var probe = new TickProbe
        {
            UpdateCallback = e => updateSnapshots.Enqueue(FrameSnapshot.Capture(e))
        };

        TickManager.SetTargetFPS(1000, channel);
        TickManager.SetFixedUpdateInterval(1000, channel);
        TickManager.SetFixedUpdateMode(TickFixedMode.Step, channel);
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.SetFrameDriver(driver, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));
            Thread.Sleep(25);
            Assert.IsTrue(driver.Fire());

            var sampler = ReadFixedSampler(channel);
            Assert.AreEqual(0L, sampler.DeliveredSteps, "precondition: no fixed step was delivered");
            Assert.IsTrue(updateSnapshots.TryDequeue(out var update));
            Assert.AreEqual(0L, update.FixedStepIndex, "no fixed step yet reports ordinal zero");
            Assert.AreEqual(0L, update.FixedEarnedSteps);
            Assert.AreEqual(0L, update.FixedPendingSteps);
            Assert.AreEqual(TimeSpan.FromSeconds(1), update.FixedStep);
            Assert.AreEqual(sampler.AccumulatorFraction, update.FixedAccumulatorFraction, 1e-12);
            Assert.AreEqual(update.FixedAccumulatorFraction, update.FixedInterpolationAlpha, 1e-12);
            Assert.AreEqual(sampler.Epoch, update.FixedEpoch);
            Assert.AreEqual(0L, update.FixedSkippedSteps);
            Assert.AreEqual(0, probe.FixedUpdates);
            Assert.AreEqual(0, probe.FixedBatches);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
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

    private readonly record struct FrameSnapshot(
        long FixedStepIndex,
        long FixedEarnedSteps,
        long FixedPendingSteps,
        TimeSpan FixedStep,
        double FixedAccumulatorFraction,
        long FixedEpoch,
        long FixedSkippedSteps,
        TimeSpan DeltaTime,
        TimeSpan TotalTime,
        double FixedInterpolationAlpha)
    {
        public static FrameSnapshot Capture(FrameEventArgs e)
            => new(
                e.FixedStepIndex,
                e.FixedEarnedSteps,
                e.FixedPendingSteps,
                e.FixedStep,
                e.FixedAccumulatorFraction,
                e.FixedEpoch,
                e.FixedSkippedSteps,
                e.DeltaTime,
                e.TotalTime,
                e.FixedInterpolationAlpha);
    }
}
