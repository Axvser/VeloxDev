using System.Collections.Concurrent;
using System.Diagnostics;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerFrameDriverTests
{
    [TestMethod]
    public async Task HostFramesRunFixedThenUpdateThenLateUpdateAndReplaceTheTimer()
    {
        var channel = $"driver-order-{Guid.NewGuid():N}";
        var order = new ConcurrentQueue<string>();
        var probe = new TickProbe
        {
            FixedUpdateCallback = _ => order.Enqueue("fixed"),
            UpdateCallback = _ => order.Enqueue("update"),
            LateUpdateCallback = _ => order.Enqueue("late")
        };
        var driver = new FakeFrameDriver();

        try
        {
            TickManager.SetFixedUpdateInterval(5, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);

            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000), "the host driver must attach on Start");
            await Task.Delay(30);

            Assert.AreEqual(0, probe.Updates, "the built-in timer pump must not run while a host driver is attached");
            Assert.IsTrue(driver.Fire(), "the fake driver must have a callback to invoke");

            var events = order.ToArray();
            Assert.IsGreaterThan(0, probe.FixedUpdates, "fixed steps due before the frame must run");
            Assert.AreEqual(1, probe.Updates, "the due update frame must run");
            Assert.IsNotEmpty(events);
            Assert.AreEqual("update", events[^2], "Update must run before LateUpdate");
            Assert.AreEqual("late", events[^1], "LateUpdate must follow Update");
            var updateIndex = Array.IndexOf(events, "update");
            for (var i = 0; i < updateIndex; i++)
                Assert.AreEqual("fixed", events[i], "fixed steps must run before Update");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task HostFiringFasterThanTargetFpsIsGated()
    {
        var channel = $"driver-fps-{Guid.NewGuid():N}";
        var probe = new TickProbe();
        var driver = new FakeFrameDriver();

        try
        {
            TickManager.SetTargetFPS(20, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));

            await Task.Delay(20);
            driver.Fire();
            Assert.AreEqual(1, probe.Updates, "the first due frame must run");

            driver.Fire();
            await Task.Delay(15);
            driver.Fire();
            Assert.AreEqual(1, probe.Updates, "host frames faster than TargetFPS must not produce extra updates");

            await Task.Delay(80);
            driver.Fire();
            Assert.AreEqual(2, probe.Updates, "a host frame after the target period must produce the next update");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task DetachingDriverRestoresTheTimerPump()
    {
        var channel = $"driver-detach-{Guid.NewGuid():N}";
        var probe = new TickProbe();
        var driver = new FakeFrameDriver();

        try
        {
            TickManager.SetUseAsyncLoop(true, channel);
            TickManager.SetTargetFPS(200, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));

            await Task.Delay(40);
            Assert.AreEqual(0, probe.Updates, "the timer pump must be replaced while the host driver is attached");

            TickManager.SetFrameDriver(null, channel);
            Assert.AreEqual(1, driver.DetachCount, "detaching must call Detach on the host driver");
            Assert.IsNull(TickManager.GetFrameDriver(channel));
            Assert.IsTrue(
                await WaitUntilAsync(() => probe.Updates >= 3, 3_000),
                "removing the host driver must restore the built-in timer pump");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task HotSwapKeepsChannelStateAndDropsCallbacksFromTheOldDriver()
    {
        var channel = $"driver-swap-{Guid.NewGuid():N}";
        var probe = new TickProbe();
        var first = new FakeFrameDriver();
        var second = new FakeFrameDriver();

        try
        {
            TickManager.SetTargetFPS(200, channel);
            TickManager.SetFixedUpdateInterval(5, channel);
            TickManager.SetTimeScale(2f, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(first, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => first.IsAttached, 3_000));

            await Task.Delay(30);
            first.Fire();
            var updatesBeforeSwap = probe.Updates;
            var fixedBeforeSwap = probe.FixedUpdates;
            var framesBeforeSwap = TickManager.TotalFrames(channel);
            Assert.IsGreaterThan(0, updatesBeforeSwap);
            Assert.IsGreaterThan(0, fixedBeforeSwap, "the fixed accumulator must have produced steps before the swap");

            TickManager.SetFrameDriver(second, channel);

            Assert.AreEqual(1, first.DetachCount, "the old driver must be detached by the swap");
            Assert.IsTrue(second.IsAttached, "the new driver must be attached during the swap");
            Assert.IsTrue(TickManager.IsRunning(channel), "a hot swap must not stop the channel");
            Assert.AreEqual(1, TickManager.ActiveBehaviorCount(channel), "registered behaviours must survive the swap");
            Assert.AreEqual(2f, TickManager.TimeScale(channel), "the time bus rate must survive the swap");
            Assert.IsGreaterThanOrEqualTo(framesBeforeSwap, TickManager.TotalFrames(channel));
            Assert.IsGreaterThanOrEqualTo(fixedBeforeSwap, probe.FixedUpdates);

            await Task.Delay(25);
            for (var i = 0; i < 3; i++)
            {
                Assert.IsTrue(first.FireStale(), "precondition: the old callback is still invocable");
            }
            Assert.AreEqual(updatesBeforeSwap, probe.Updates, "old driver callbacks must not run frames after detach");
            Assert.AreEqual(fixedBeforeSwap, probe.FixedUpdates, "old driver callbacks must not run fixed steps after detach");

            second.Fire();
            Assert.IsGreaterThan(updatesBeforeSwap, probe.Updates, "the new driver must drive the channel after the swap");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task StopAndStartReattachTheConfiguredDriverAndKeepPauseAndRateAcrossSwap()
    {
        var channel = $"driver-lifecycle-{Guid.NewGuid():N}";
        var probe = new TickProbe();
        var first = new FakeFrameDriver();
        var second = new FakeFrameDriver();

        try
        {
            TickManager.SetTargetFPS(200, channel);
            TickManager.SetTimeScale(1.5f, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(first, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => first.IsAttached, 3_000));

            TickManager.Pause(channel);
            TickManager.SetFrameDriver(second, channel);
            Assert.AreEqual(1, first.DetachCount);
            Assert.IsTrue(second.IsAttached, "a driver can be swapped while the channel is paused");
            Assert.IsTrue(TickManager.IsPaused(channel), "pause must survive a hot swap");
            Assert.AreEqual(1.5f, TickManager.TimeScale(channel), "rate must survive a hot swap");

            await Task.Delay(20);
            second.Fire();
            Assert.AreEqual(0, probe.Updates, "a paused channel must not run hooks from a host frame");

            TickManager.Resume(channel);
            await Task.Delay(20);
            second.Fire();
            Assert.AreEqual(1, probe.Updates, "resuming must let the attached host driver run frames");

            Assert.IsTrue(await TickManager.TryStopAsync(channel));
            Assert.AreEqual(1, second.DetachCount, "stopping the channel must detach the active host driver");
            Assert.IsFalse(TickManager.IsRunning(channel));
            var updatesAtStop = probe.Updates;

            await Task.Delay(20);
            second.FireStale();
            Assert.AreEqual(updatesAtStop, probe.Updates, "a host callback after stop must be ignored");

            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => second.IsAttached && second.AttachCount == 2, 3_000),
                "a later Start must reattach the still-configured host driver");
            await Task.Delay(20);
            second.Fire();
            Assert.IsGreaterThan(updatesAtStop, probe.Updates, "the reattached driver must drive frames after restart");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task DriverCanBeConfiguredWhileStoppedAndAttachDetachWhileIdleOrPaused()
    {
        var channel = $"driver-idle-{Guid.NewGuid():N}";
        var probe = new TickProbe();
        var driver = new FakeFrameDriver();

        try
        {
            TickManager.SetFrameDriver(driver, channel);
            Assert.AreSame(driver, TickManager.GetFrameDriver(channel));
            Assert.AreEqual(0, driver.AttachCount, "configuring a stopped channel must not attach yet");
            Assert.IsFalse(TickManager.IsRunning(channel));

            TickManager.SetFrameDriver(null, channel);
            Assert.IsNull(TickManager.GetFrameDriver(channel));
            TickManager.SetFrameDriver(driver, channel);

            TickManager.SetTargetFPS(200, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));

            TickManager.Pause(channel);
            Assert.IsTrue(await TickManager.TryStopAsync(channel));
            Assert.AreEqual(1, driver.DetachCount, "stopping while paused must still detach the driver");
            Assert.IsFalse(TickManager.IsPaused(channel), "stopping clears pause for the next lifecycle");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
            Assert.IsNull(TickManager.GetFrameDriver(channel));
        }
    }

    [TestMethod]
    public async Task ReentrantAndOverlappingHostCallbacksAreDropped()
    {
        var channel = $"driver-reentrant-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var updateCalls = 0;
        var recursiveFired = 0;
        var probe = new TickProbe();
        probe.UpdateCallback = _ =>
        {
            Interlocked.Increment(ref updateCalls);
            if (Interlocked.Exchange(ref recursiveFired, 1) == 0)
                driver.Fire();
        };

        try
        {
            TickManager.SetTargetFPS(1000, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));

            await Task.Delay(10);
            driver.Fire();
            Assert.AreEqual(1, updateCalls, "a reentrant callback from inside a hook must not start a second iteration");

            await Task.Delay(10);
            driver.Fire();
            Assert.AreEqual(2, updateCalls, "a later callback must run normally after the first iteration finishes");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task OverlappingCallbacksFromAnotherThreadAreDropped()
    {
        var channel = $"driver-overlap-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var probe = new TickProbe();
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var enteredOnce = 0;
        var updateCalls = 0;
        probe.UpdateCallback = _ =>
        {
            Interlocked.Increment(ref updateCalls);
            if (Interlocked.Exchange(ref enteredOnce, 1) == 0)
            {
                entered.Set();
                release.Wait(5_000);
            }
        };

        try
        {
            TickManager.SetTargetFPS(1000, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));

            await Task.Delay(10);
            var first = Task.Run(() => driver.Fire());
            Assert.IsTrue(entered.Wait(3_000), "the first host frame must enter the hook");
            Assert.IsTrue(driver.Fire(), "the overlapping callback must return without blocking");
            Assert.AreEqual(1, updateCalls, "overlapping callbacks must be dropped while an iteration runs");
            release.Set();
            await first;
            Assert.AreEqual(1, updateCalls);
        }
        finally
        {
            release.Set();
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task SteadyHostDrivenFramesDoNotAllocate()
    {
        var channel = $"driver-alloc-{Guid.NewGuid():N}";
        var probe = new TickProbe();
        var driver = new FakeFrameDriver();

        try
        {
            TickManager.SetTargetFPS(1000, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000));

            await Task.Delay(10);
            driver.Fire();
            Assert.IsGreaterThanOrEqualTo(1, probe.Updates);

            // 先跑一段把 JIT/池预热掉，再量稳态。
            for (var i = 0; i < 30; i++)
            {
                Thread.Sleep(1);
                driver.Fire();
            }

            var allocated = 0L;
            var noisyFrames = 0;
            for (var i = 0; i < 50; i++)
            {
                Thread.Sleep(1);
                var frameBefore = GC.GetAllocatedBytesForCurrentThread();
                driver.Fire();
                var delta = GC.GetAllocatedBytesForCurrentThread() - frameBefore;
                allocated += delta;
                if (delta != 0) noisyFrames++;
            }

            // 逐帧回归会每帧都分配；偶发运行时初始化最多影响一帧。
            Assert.IsTrue(
                noisyFrames <= 1,
                $"steady host-driven frames must not allocate per frame; observed {allocated} bytes on {noisyFrames} of 50 frames");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public void FrameDriverQueryDoesNotCreateAbsentChannel()
    {
        var absent = $"driver-absent-{Guid.NewGuid():N}";
        Assert.IsNull(TickManager.GetFrameDriver(absent));
        Assert.IsFalse(TickManager.ChannelNames.Contains(absent));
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
}
