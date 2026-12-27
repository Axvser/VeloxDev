using System.Collections.Concurrent;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerLifecycleTests
{
    [TestMethod]
    public async Task RegistrationRunsAwakeStartAndRemovalRunsExitExactlyOnce()
    {
        var channel = $"lifecycle-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var probe = new TickProbe(stages);

        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates > 0, 3_000), "the behavior must start ticking");
            CollectionAssert.AreEqual(
                new[] { "Awake", "Start" },
                stages.Take(2).ToArray(),
                "registration settles Awake and runs Start before the first frame stages");

            TickManager.UnregisterBehaviour(probe, channel);
            Assert.IsTrue(
                await WaitUntilAsync(() => TickManager.ActiveBehaviorCount(channel) == 0 && stages.Contains("Exit"), 3_000),
                "removal settlement must run Exit and remove the behavior");

            CollectionAssert.AreEqual(
                new[] { "Awake", "Start", "Exit" },
                stages.ToArray());
            Assert.AreEqual(1, stages.Count(stage => stage == "Exit"),
                "Exit must run exactly once on removal settlement");
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    [TestMethod]
    public async Task LifecycleHookExceptionsAreIsolatedAndReported()
    {
        var channel = $"lifecycle-errors-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var errors = new ConcurrentQueue<TickBehaviorErrorEventArgs>();
        EventHandler<TickBehaviorErrorEventArgs> handler = (_, e) =>
        {
            if (e.ChannelName == channel) errors.Enqueue(e);
        };

        var probe = new TickProbe(stages)
        {
            ThrowOnAwake = true,
            ThrowOnStart = true,
            ThrowOnExit = true
        };

        TickManager.OnBehaviorError += handler;
        try
        {
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.Start(channel);

            Assert.IsTrue(
                await WaitUntilAsync(() => probe.Updates > 0 && errors.Count >= 2, 3_000),
                "a throwing Awake or Start must not skip later hooks or frames");
            CollectionAssert.AreEqual(
                new[] { "Awake", "Start" },
                stages.Take(2).ToArray());

            TickManager.UnregisterBehaviour(probe, channel);
            Assert.IsTrue(
                await WaitUntilAsync(
                    () => TickManager.ActiveBehaviorCount(channel) == 0 && errors.Count >= 3,
                    3_000),
                "a throwing hook must still be reported and must not stop removal");

            CollectionAssert.AreEqual(
                new[] { "Awake", "Start", "Exit" },
                stages.ToArray());

            var reportedStages = errors.Select(e => e.Stage).ToArray();
            CollectionAssert.AreEqual(new[] { "Awake", "Start", "Exit" }, reportedStages);
            Assert.IsTrue(errors.All(e => e.Exception is InvalidOperationException));
        }
        finally
        {
            TickManager.OnBehaviorError -= handler;
            await TickManager.StopAsync(channel);
        }
    }

    [TestMethod]
    public async Task StopRestartAndPauseDoNotRunExit()
    {
        var channel = $"lifecycle-restart-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var probe = new TickProbe(stages);

        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates > 0, 3_000));

            await TickManager.StopAsync(channel);
            Assert.IsFalse(stages.Contains("Exit"), "stopping a channel must not exit registered behaviors");

            var updatesBeforeRestart = probe.Updates;
            await TickManager.RestartAsync(channel);
            Assert.IsTrue(
                await WaitUntilAsync(() => probe.Updates > updatesBeforeRestart, 3_000),
                "a registered behavior must survive a restart");
            Assert.IsFalse(stages.Contains("Exit"), "restarting a channel must not exit registered behaviors");

            TickManager.Pause(channel);
            await Task.Delay(40);
            Assert.IsTrue(TickManager.IsPaused(channel));
            Assert.IsFalse(stages.Contains("Exit"), "pausing a channel must not exit registered behaviors");

            var updatesBeforeResume = probe.Updates;
            TickManager.Resume(channel);
            Assert.IsTrue(
                await WaitUntilAsync(() => probe.Updates > updatesBeforeResume, 3_000),
                "resuming must keep driving registered behaviors");
            Assert.IsFalse(stages.Contains("Exit"));

            CollectionAssert.AreEqual(new[] { "Awake", "Start" }, stages.ToArray());
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    [TestMethod]
    public async Task RemovedBeforeFirstFrameRunsAwakeThenExitWithoutStart()
    {
        var channel = $"lifecycle-early-remove-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var probe = new TickProbe(stages);
        var driver = new FakeFrameDriver();

        try
        {
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.UnregisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000), "the host driver must attach on Start");

            Assert.IsTrue(driver.Fire(), "the fake driver must have a callback to invoke");

            CollectionAssert.AreEqual(
                new[] { "Awake", "Exit" },
                stages.ToArray(),
                "a behavior removed before its first frame runs Awake and Exit but never Start");
            Assert.AreEqual(0, probe.Updates);
            Assert.AreEqual(0, TickManager.ActiveBehaviorCount(channel));
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task PendingStartsRunInDispatchOrderBeforeTheFirstFrameStages()
    {
        var channel = $"lifecycle-start-batch-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var high = new TickProbe(stages, "high") { Order = 5, RecordFrames = true };
        var low = new TickProbe(stages, "low") { Order = -1, RecordFrames = true };
        var driver = new FakeFrameDriver();

        try
        {
            TickManager.SetFixedUpdateInterval(5, channel);
            TickManager.SetTargetFPS(500, channel);
            TickManager.RegisterBehaviour(high, channel);
            TickManager.RegisterBehaviour(low, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000), "the host driver must attach on Start");
            await Task.Delay(30);

            Assert.IsEmpty(stages, "registration settles on the first pump iteration, not at the call");
            Assert.IsTrue(driver.Fire(), "the fake driver must have a callback to invoke");

            var recorded = stages.ToArray();
            CollectionAssert.AreEqual(
                new[] { "high:Awake", "low:Awake", "low:Start", "high:Start" },
                recorded.Take(4).ToArray(),
                "Awake settles in queue order; pending Starts batch in dispatch order before any frame stage");
            var firstFrameStage = Array.FindIndex(
                recorded,
                stage => stage.EndsWith(":FixedUpdate", StringComparison.Ordinal) ||
                         stage.EndsWith(":LateUpdate", StringComparison.Ordinal) ||
                         stage.EndsWith(":Update", StringComparison.Ordinal));
            Assert.IsGreaterThanOrEqualTo(4, firstFrameStage, "Start hooks must run before fixed and update stages");
            Assert.AreEqual(1, recorded.Count(stage => stage == "low:Start"));
            Assert.AreEqual(1, recorded.Count(stage => stage == "high:Start"));
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < timeoutMilliseconds)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }
        return condition();
    }
}
