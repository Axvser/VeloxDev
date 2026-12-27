using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using VeloxDev.TimeLine;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerFixedBatchTests
{
    [TestMethod]
    public async Task BatchModeDrainsAllOwedStepsInOneCallbackAndPopulatesMetadata()
    {
        const int stepMs = 10;
        const int maxStepsPerCall = 2;
        var channel = $"batch-drain-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var snapshots = new ConcurrentQueue<BatchSnapshot>();
        var updateSnapshots = new ConcurrentQueue<FrameSnapshot>();
        var stepCalls = 0;
        var probe = new TickProbe
        {
            FixedUpdateCallback = _ => Interlocked.Increment(ref stepCalls),
            FixedBatchCallback = e => snapshots.Enqueue(BatchSnapshot.Capture(e)),
            UpdateCallback = e => updateSnapshots.Enqueue(FrameSnapshot.Capture(e))
        };

        TickManager.SetFixedUpdateInterval(stepMs, channel);
        TickManager.SetFixedUpdateMaxSteps(maxStepsPerCall, channel);
        TickManager.SetFixedUpdateMode(TickFixedMode.Batch, channel);
        TickManager.SetTargetFPS(60, channel);
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.SetFrameDriver(driver, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000), "the host driver must attach on Start");

            Thread.Sleep(65);
            Assert.IsTrue(driver.Fire());

            Assert.AreEqual(0, Volatile.Read(ref stepCalls), "Batch mode must not invoke the per-step hook");
            Assert.IsTrue(snapshots.TryDequeue(out var first));
            Assert.IsFalse(snapshots.TryDequeue(out _), "one wake must deliver one batch callback");
            Assert.IsGreaterThan(maxStepsPerCall, first.Steps, "the batch must drain more steps than MaxStepsPerCall");
            Assert.AreEqual(1L, first.FirstStepIndex);
            Assert.AreEqual(first.FirstStepIndex + first.Steps - 1, first.FixedStepIndex);
            Assert.AreEqual(first.Steps, first.FixedEarnedSteps);
            Assert.AreEqual(0L, first.FixedPendingSteps, "a full-drain batch leaves no pending step");
            Assert.AreEqual(TimeSpan.FromMilliseconds(stepMs), first.FixedStep);
            Assert.AreEqual(TimeSpan.FromTicks(first.Steps * first.FixedStep.Ticks), first.DeltaTime,
                "batch DeltaTime must be the whole batch span");
            Assert.AreEqual(TimeSpan.FromTicks(first.FixedStepIndex * first.FixedStep.Ticks), first.TotalTime,
                "batch TotalTime must be the virtual time after the batch");
            Assert.AreEqual(first.FixedAccumulatorFraction, first.FixedInterpolationAlpha, 1e-12);
            Assert.IsTrue(first.FixedAccumulatorFraction >= 0d && first.FixedAccumulatorFraction < 1d);
            Assert.AreEqual(60, first.TargetFPS);
            Assert.AreEqual(0L, first.FixedSkippedSteps);
            Assert.IsFalse(first.Handled);

            var sampler = ReadFixedSampler(channel);
            Assert.AreEqual(sampler.DeliveredSteps, first.FixedStepIndex);
            Assert.AreEqual(sampler.EarnedSteps, first.FixedEarnedSteps);
            Assert.AreEqual(sampler.PendingSteps, first.FixedPendingSteps);
            Assert.AreEqual(sampler.Epoch, first.FixedEpoch);
            Assert.AreEqual(sampler.AccumulatorFraction, first.FixedAccumulatorFraction, 1e-12);

            Assert.IsTrue(updateSnapshots.TryDequeue(out var update));
            Assert.AreEqual(first.FixedStepIndex, update.FixedStepIndex,
                "Update reports the most recently delivered fixed step");
            Assert.AreEqual(first.FixedEarnedSteps, update.FixedEarnedSteps);
            Assert.AreEqual(0L, update.FixedPendingSteps);
            Assert.AreEqual(first.FixedStep, update.FixedStep);
            Assert.AreEqual(first.FixedAccumulatorFraction, update.FixedAccumulatorFraction, 1e-12);
            Assert.AreEqual(first.FixedEpoch, update.FixedEpoch);
            Assert.AreEqual(0L, update.FixedSkippedSteps);

            var stats = TickManager.GetStatistics(channel);
            Assert.IsNotNull(stats);
            Assert.AreEqual(0L, stats.FixedPendingSteps);
            Assert.AreEqual(0L, stats.FixedSkippedSteps);

            // 下一批从上一批最后一 step 之后继续，序号连续。
            Thread.Sleep(35);
            Assert.IsTrue(driver.Fire());
            Assert.IsTrue(snapshots.TryDequeue(out var second));
            Assert.AreEqual(first.FixedStepIndex + 1, second.FirstStepIndex);
            Assert.AreEqual(second.FirstStepIndex + second.Steps - 1, second.FixedStepIndex);
            Assert.AreEqual(0L, second.FixedPendingSteps);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task BatchDispatchRunsInOrderThenRegistrationSequence()
    {
        var channel = $"batch-order-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var seen = new ConcurrentQueue<string>();
        var stepEvents = new ConcurrentQueue<string>();

        TickManager.SetFixedUpdateInterval(10, channel);
        TickManager.SetFixedUpdateMode(TickFixedMode.Batch, channel);
        TickManager.RegisterBehaviour(CreateProbe(10, "high-first", seen, stepEvents), channel);
        TickManager.RegisterBehaviour(CreateProbe(0, "default", seen, stepEvents), channel);
        TickManager.RegisterBehaviour(CreateProbe(-5, "low", seen, stepEvents), channel);
        TickManager.RegisterBehaviour(CreateProbe(10, "high-second", seen, stepEvents), channel);
        TickManager.SetFrameDriver(driver, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));
            Thread.Sleep(35);
            Assert.IsTrue(driver.Fire());

            CollectionAssert.AreEqual(
                new[] { "low", "default", "high-first", "high-second" },
                seen.ToArray(),
                "batch behaviours must run by (Order, registration sequence)");
            Assert.AreEqual(0, stepEvents.Count, "Batch mode must not fall back to per-step callbacks");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }

        static TickProbe CreateProbe(int order, string label, ConcurrentQueue<string> seen, ConcurrentQueue<string> stepEvents)
            => new()
            {
                Order = order,
                FixedBatchCallback = _ => seen.Enqueue(label),
                FixedUpdateCallback = _ => stepEvents.Enqueue(label)
            };
    }

    [TestMethod]
    public async Task HandledInBatchStopsRemainingBehavioursForThatBatchOnly()
    {
        var channel = $"batch-handled-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var events = new ConcurrentQueue<string>();
        var handledOnce = 0;
        var low = new TickProbe
        {
            Order = -5,
            FixedBatchCallback = e =>
            {
                events.Enqueue("low");
                if (Interlocked.Exchange(ref handledOnce, 1) == 0) e.Handled = true;
            }
        };
        var high = new TickProbe
        {
            Order = 5,
            FixedBatchCallback = _ => events.Enqueue("high")
        };

        TickManager.SetFixedUpdateInterval(10, channel);
        TickManager.SetFixedUpdateMode(TickFixedMode.Batch, channel);
        TickManager.RegisterBehaviour(low, channel);
        TickManager.RegisterBehaviour(high, channel);
        TickManager.SetFrameDriver(driver, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));

            Thread.Sleep(25);
            Assert.IsTrue(driver.Fire());
            CollectionAssert.AreEqual(new[] { "low" }, events.ToArray(), "Handled must stop the remaining batch behaviours");
            Assert.AreEqual(1, low.FixedBatches);
            Assert.AreEqual(0, high.FixedBatches);

            Thread.Sleep(25);
            Assert.IsTrue(driver.Fire());
            CollectionAssert.AreEqual(
                new[] { "low", "low", "high" },
                events.ToArray(),
                "Handled resets per batch and does not carry over to the next wake");
            Assert.AreEqual(2, low.FixedBatches);
            Assert.AreEqual(1, high.FixedBatches);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task BatchHookExceptionIsIsolatedAndTimeStillAccountedWithoutReplay()
    {
        var channel = $"batch-error-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var errors = new ConcurrentQueue<TickBehaviorErrorEventArgs>();
        var goodSnapshots = new ConcurrentQueue<BatchSnapshot>();
        EventHandler<TickBehaviorErrorEventArgs> handler = (_, e) =>
        {
            if (e.ChannelName == channel) errors.Enqueue(e);
        };
        var bad = new TickProbe
        {
            Order = -1,
            FixedBatchCallback = _ => throw new InvalidOperationException("batch boom")
        };
        var good = new TickProbe
        {
            Order = 1,
            FixedBatchCallback = e => goodSnapshots.Enqueue(BatchSnapshot.Capture(e))
        };

        TickManager.OnBehaviorError += handler;
        TickManager.SetFixedUpdateInterval(10, channel);
        TickManager.SetFixedUpdateMode(TickFixedMode.Batch, channel);
        TickManager.RegisterBehaviour(bad, channel);
        TickManager.RegisterBehaviour(good, channel);
        TickManager.SetFrameDriver(driver, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));

            Thread.Sleep(35);
            Assert.IsTrue(driver.Fire());

            Assert.AreEqual(1, errors.Count);
            Assert.IsTrue(errors.TryDequeue(out var error));
            Assert.AreEqual("FixedBatch", error.Stage);
            Assert.IsInstanceOfType<InvalidOperationException>(error.Exception);

            Assert.IsTrue(goodSnapshots.TryDequeue(out var first));
            Assert.IsGreaterThanOrEqualTo(1L, first.Steps, "later behaviours must still receive the batch");
            Assert.AreEqual(0L, first.FixedPendingSteps);

            var sampler = ReadFixedSampler(channel);
            Assert.AreEqual(0L, sampler.PendingSteps, "the throwing hook must not leave owed steps behind");
            Assert.AreEqual(sampler.EarnedSteps, sampler.DeliveredSteps);

            Thread.Sleep(25);
            Assert.IsTrue(driver.Fire());
            Assert.IsTrue(goodSnapshots.TryDequeue(out var second));
            Assert.AreEqual(first.FixedStepIndex + 1, second.FirstStepIndex,
                "accounted time must advance the next batch without replaying the failed one");
        }
        finally
        {
            TickManager.OnBehaviorError -= handler;
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task StartRunsBeforeFirstBatch()
    {
        var channel = $"batch-start-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var stages = new ConcurrentQueue<string>();
        var probe = new TickProbe(stages) { RecordFrames = true };

        TickManager.SetFixedUpdateInterval(10, channel);
        TickManager.SetFixedUpdateMode(TickFixedMode.Batch, channel);
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.SetFrameDriver(driver, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));
            Thread.Sleep(25);
            Assert.IsTrue(driver.Fire());

            var recorded = stages.ToArray();
            var startIndex = Array.IndexOf(recorded, "Start");
            var batchIndex = Array.IndexOf(recorded, "FixedBatch");
            Assert.IsGreaterThanOrEqualTo(0, startIndex, $"Start must run; recorded: {string.Join(",", recorded)}");
            Assert.IsGreaterThanOrEqualTo(0, batchIndex, $"FixedBatch must run; recorded: {string.Join(",", recorded)}");
            Assert.IsLessThan(batchIndex, startIndex, "Start must run before the first fixed stage");
            Assert.AreEqual("Awake", recorded[0]);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task BatchModeHonoursOwnerBackgroundAndMixedThreadRouting()
    {
        var channel = $"batch-threads-{Guid.NewGuid():N}";
        var context = new ManualTickContext();
        var events = new ConcurrentQueue<string>();
        var threadByBehavior = new ConcurrentDictionary<string, int>();
        var stepsByBehavior = new ConcurrentDictionary<string, long>();
        var owner = new TickProbe
        {
            Order = 0,
            FixedBatchCallback = e =>
            {
                threadByBehavior["owner"] = Environment.CurrentManagedThreadId;
                stepsByBehavior["owner"] = e.Steps;
                events.Enqueue("owner");
            }
        };
        var background = new TickProbe
        {
            Order = 1,
            FixedBatchCallback = e =>
            {
                threadByBehavior["background"] = Environment.CurrentManagedThreadId;
                stepsByBehavior["background"] = e.Steps;
                events.Enqueue("background");
            }
        };

        try
        {
            TickManager.SetTargetFPS(1000, channel);
            TickManager.SetFixedUpdateInterval(5, channel);
            TickManager.SetFixedUpdateMode(TickFixedMode.Batch, channel);
            RegisterWithContext(channel, owner, context, TickThreadMode.Owner);
            TickManager.RegisterBehaviour(background, channel);
            TickManager.Start(channel);

            Assert.IsTrue(await WaitUntilAsync(() => context.PendingCount > 0, 3_000), "the owner pump must post an iteration");
            await Task.Delay(30);
            var pumpThreadId = Environment.CurrentManagedThreadId;
            context.RunPending();

            Assert.IsTrue(
                await WaitUntilAsync(() => owner.FixedBatches > 0 && background.FixedBatches > 0, 3_000),
                "both behaviours must receive the batch");
            CollectionAssert.AreEqual(new[] { "owner", "background" }, events.ToArray(),
                "mixed thread modes must preserve dispatch order");
            Assert.AreEqual(pumpThreadId, threadByBehavior["owner"], "the matched Owner behaviour runs on its context thread");
            Assert.AreNotEqual(pumpThreadId, threadByBehavior["background"],
                "the Background behaviour runs off the owner context");
            Assert.AreEqual(stepsByBehavior["owner"], stepsByBehavior["background"],
                "all batch behaviours of one wake share the same batch span");
            Assert.IsGreaterThanOrEqualTo(1L, stepsByBehavior["owner"]);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task FixedModeConflictReportsErrorAndKeepsExistingMode()
    {
        var channel = $"batch-mode-conflict-{Guid.NewGuid():N}";
        var errors = new ConcurrentQueue<TickBehaviorErrorEventArgs>();
        EventHandler<TickBehaviorErrorEventArgs> handler = (_, e) =>
        {
            if (e.ChannelName == channel) errors.Enqueue(e);
        };
        var probe = new TickProbe();
        var driver = new FakeFrameDriver();

        TickManager.OnBehaviorError += handler;
        try
        {
            TickManager.SetFixedUpdateInterval(10, channel);
            TickManager.SetFixedUpdateMode(TickFixedMode.Batch, channel);
            TickManager.SetFixedUpdateMode(TickFixedMode.Batch, channel);
            Assert.AreEqual(0, errors.Count, "binding the same mode again must be a no-op");

            TickManager.SetFixedUpdateMode(TickFixedMode.Step, channel);
            Assert.AreEqual(1, errors.Count, "a differing mode on an already-bound channel must be reported");
            Assert.IsTrue(errors.TryDequeue(out var stoppedConflict));
            Assert.AreEqual("FixedMode", stoppedConflict.Stage);
            Assert.IsInstanceOfType<InvalidOperationException>(stoppedConflict.Exception);

            TickManager.SetFixedUpdateMode((TickFixedMode)99, channel);
            Assert.AreEqual(1, errors.Count, "an unknown mode normalizes to Step and conflicts with Batch");

            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));

            TickManager.SetFixedUpdateMode(TickFixedMode.Step, channel);
            Assert.AreEqual(2, errors.Count, "a differing mode while running must also be reported");

            Thread.Sleep(25);
            Assert.IsTrue(driver.Fire());
            Assert.AreEqual(1, probe.FixedBatches, "the bound Batch mode must be kept");
            Assert.AreEqual(0, probe.FixedUpdates);
        }
        finally
        {
            TickManager.OnBehaviorError -= handler;
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task UnknownFixedModeNormalizesToStep()
    {
        var channel = $"batch-mode-unknown-{Guid.NewGuid():N}";
        var errors = new ConcurrentQueue<TickBehaviorErrorEventArgs>();
        EventHandler<TickBehaviorErrorEventArgs> handler = (_, e) =>
        {
            if (e.ChannelName == channel) errors.Enqueue(e);
        };
        var probe = new TickProbe();
        var driver = new FakeFrameDriver();

        TickManager.OnBehaviorError += handler;
        try
        {
            TickManager.SetFixedUpdateInterval(10, channel);
            TickManager.SetFixedUpdateMode((TickFixedMode)99, channel);
            TickManager.SetFixedUpdateMode(TickFixedMode.Step, channel);
            Assert.AreEqual(0, errors.Count, "unknown mode normalizes to Step, so Step matches the binding");

            TickManager.SetFixedUpdateMode(TickFixedMode.Batch, channel);
            Assert.AreEqual(1, errors.Count, "unknown mode bound the channel to Step");
            Assert.AreEqual("FixedMode", errors.Single().Stage);

            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));
            Thread.Sleep(25);
            Assert.IsTrue(driver.Fire());
            Assert.IsGreaterThan(0, probe.FixedUpdates, "Step mode invokes the per-step hook");
            Assert.AreEqual(0, probe.FixedBatches);
        }
        finally
        {
            TickManager.OnBehaviorError -= handler;
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    private static void RegisterWithContext(string channel, ITickable behavior, SynchronizationContext context, TickThreadMode mode)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            TickManager.RegisterBehaviour(behavior, channel, mode, context);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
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

    private readonly record struct BatchSnapshot(
        long FirstStepIndex,
        long Steps,
        long FixedStepIndex,
        long FixedEarnedSteps,
        long FixedPendingSteps,
        TimeSpan FixedStep,
        double FixedAccumulatorFraction,
        long FixedEpoch,
        long FixedSkippedSteps,
        TimeSpan DeltaTime,
        TimeSpan TotalTime,
        double FixedInterpolationAlpha,
        int TargetFPS,
        bool Handled)
    {
        public static BatchSnapshot Capture(FixedBatchEventArgs e)
            => new(
                e.FirstStepIndex,
                e.Steps,
                e.FixedStepIndex,
                e.FixedEarnedSteps,
                e.FixedPendingSteps,
                e.FixedStep,
                e.FixedAccumulatorFraction,
                e.FixedEpoch,
                e.FixedSkippedSteps,
                e.DeltaTime,
                e.TotalTime,
                e.FixedInterpolationAlpha,
                e.TargetFPS,
                e.Handled);
    }

    private readonly record struct FrameSnapshot(
        long FixedStepIndex,
        long FixedEarnedSteps,
        long FixedPendingSteps,
        TimeSpan FixedStep,
        double FixedAccumulatorFraction,
        long FixedEpoch,
        long FixedSkippedSteps)
    {
        public static FrameSnapshot Capture(FrameEventArgs e)
            => new(
                e.FixedStepIndex,
                e.FixedEarnedSteps,
                e.FixedPendingSteps,
                e.FixedStep,
                e.FixedAccumulatorFraction,
                e.FixedEpoch,
                e.FixedSkippedSteps);
    }
}
