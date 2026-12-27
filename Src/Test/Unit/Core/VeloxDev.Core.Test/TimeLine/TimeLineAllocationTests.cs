using System.Diagnostics;
using System.Reflection;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

/// <summary>
/// Per-frame allocation guards for the tick pumps and dispatch paths. Every test warms the JIT, pools and
/// participating threads before sampling; each steady-state regression allocates on every iteration, so a small
/// outlier budget absorbs one-off runtime tiering / thread-pool bootstrap allocations without hiding it.
/// </summary>
[TestClass]
[DoNotParallelize]   // 多项测量用进程级 GC.GetTotalAllocatedBytes，并行时其他用例的分配会落进窗口
public class TimeLineAllocationTests
{
    private const int OwnerWarmupIterations = 400;
    private const int OwnerMeasuredIterations = 100;
    private const int MaxRuntimeOutlierFrames = 5;

    [TestMethod]
    public void OwnerPumpIterationsDoNotAllocate()
    {
        var channel = $"alloc-owner-{Guid.NewGuid():N}";
        var context = new ZeroAllocTickContext();
        var probe = new TickProbe();

        try
        {
            WarmThreadPool();
            TickManager.SetTargetFPS(1000, channel);
            RegisterWithContext(channel, probe, context, TickThreadMode.Owner);
            TickManager.Start(channel);

            for (var i = 0; i < OwnerWarmupIterations; i++)
            {
                WaitForPost(context);
                context.RunPending();
            }

            context.ResetPostDiagnostics();
            var beforeProcess = GC.GetTotalAllocatedBytes(precise: true);
            var callbackBytes = 0L;
            var callbackNonZeroFrames = 0;
            var processNonZeroFrames = 0;
            for (var i = 0; i < OwnerMeasuredIterations; i++)
            {
                var iterationBefore = GC.GetTotalAllocatedBytes(precise: true);
                WaitForPost(context);
                var threadBefore = GC.GetAllocatedBytesForCurrentThread();
                context.RunPending();
                var threadDelta = GC.GetAllocatedBytesForCurrentThread() - threadBefore;
                callbackBytes += threadDelta;
                if (threadDelta != 0) callbackNonZeroFrames++;
                if (GC.GetTotalAllocatedBytes(precise: true) != iterationBefore) processNonZeroFrames++;
            }

            var processBytes = GC.GetTotalAllocatedBytes(precise: true) - beforeProcess;

            Assert.IsGreaterThan(0, probe.Updates, "the owner pump must have produced frames during the measurement");
            Assert.IsTrue(
                callbackNonZeroFrames <= MaxRuntimeOutlierFrames,
                $"the posted owner iteration callback must stay allocation-free on the context thread; observed " +
                $"{callbackBytes} B across {callbackNonZeroFrames} of {OwnerMeasuredIterations} frames");
            Assert.IsTrue(
                context.PostAllocationCount <= MaxRuntimeOutlierFrames,
                $"the owner pump thread must not allocate between posts; observed {context.PostThreadAllocated} B on " +
                $"{context.PostAllocationCount} of {OwnerMeasuredIterations} iterations");
            Assert.IsTrue(
                processNonZeroFrames <= OwnerMeasuredIterations / 10,
                $"owner pump steady iterations must not allocate per frame; observed {processBytes} B on " +
                $"{processNonZeroFrames} of {OwnerMeasuredIterations} frames");
        }
        finally
        {
            TickManager.TryStopAsync(channel).GetAwaiter().GetResult();
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public void HostDrivenOffOwnerPostedFramesDoNotAllocate()
    {
        var channel = $"alloc-host-post-{Guid.NewGuid():N}";
        var context = new ZeroAllocTickContext();
        var probe = new TickProbe();
        var driver = new FakeFrameDriver();
        using var updated = new ManualResetEventSlim(false);
        var updateThreadId = 0;
        probe.UpdateCallback = _ =>
        {
            Volatile.Write(ref updateThreadId, Environment.CurrentManagedThreadId);
            updated.Set();
        };

        var registrar = new Thread(() => RegisterWithContext(channel, probe, context, TickThreadMode.Owner));
        registrar.Start();
        registrar.Join();

        var runnerStop = 0;
        var runner = new Thread(() =>
        {
            while (Volatile.Read(ref runnerStop) == 0)
            {
                if (context.RunPending() == 0) Thread.SpinWait(50);
            }
        })
        {
            IsBackground = true,
            Name = "VeloxDev.Test.OwnerContextRunner"
        };
        runner.Start();

        try
        {
            TickManager.SetTargetFPS(1000, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(WaitUntil(() => driver.IsAttached, 3_000), "the host driver must attach on Start");

            for (var i = 0; i < 30; i++)
            {
                updated.Reset();
                Thread.Sleep(2);
                driver.Fire();
                Assert.IsTrue(updated.Wait(3_000), "warmup frame must be posted to the owner context and run");
            }

            var callerThread = Environment.CurrentManagedThreadId;
            var allocated = 0L;
            var noisyFrames = 0;
            for (var i = 0; i < 50; i++)
            {
                updated.Reset();
                Thread.Sleep(2);
                var frameBefore = GC.GetAllocatedBytesForCurrentThread();
                driver.Fire();
                if (!updated.Wait(3_000))
                    Assert.Fail("a posted host frame did not reach the owner context");
                var delta = GC.GetAllocatedBytesForCurrentThread() - frameBefore;
                allocated += delta;
                if (delta != 0) noisyFrames++;
            }

            Assert.IsGreaterThan(0, probe.Updates);
            Assert.AreNotEqual(
                callerThread,
                Volatile.Read(ref updateThreadId),
                "precondition: frames must run on the owner context thread, not the firing thread");
            Assert.IsTrue(
                noisyFrames <= 1,
                $"off-owner host frames must not allocate a closure per frame; observed {allocated} B on " +
                $"{noisyFrames} of 50 frames");
        }
        finally
        {
            Volatile.Write(ref runnerStop, 1);
            runner.Join(3_000);
            TickManager.TryStopAsync(channel).GetAwaiter().GetResult();
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public void MixedModeOwnerPumpFramesDoNotAllocate()
    {
        var channel = $"alloc-mixed-{Guid.NewGuid():N}";
        var context = new ZeroAllocTickContext();
        var owner = new TickProbe();
        var background = new TickProbe();

        try
        {
            TickManager.SetTargetFPS(1000, channel);
            RegisterWithContext(channel, owner, context, TickThreadMode.Owner);
            TickManager.RegisterBehaviour(background, channel);
            TickManager.Start(channel);

            for (var i = 0; i < OwnerWarmupIterations; i++)
            {
                WaitForPost(context);
                context.RunPending();
            }

            context.ResetPostDiagnostics();
            var contextBytes = 0L;
            var contextNonZeroFrames = 0;
            var processNonZeroFrames = 0;
            for (var i = 0; i < OwnerMeasuredIterations; i++)
            {
                var iterationBefore = GC.GetTotalAllocatedBytes(precise: true);
                WaitForPost(context);
                Thread.Sleep(2);
                var threadBefore = GC.GetAllocatedBytesForCurrentThread();
                context.RunPending();
                var threadDelta = GC.GetAllocatedBytesForCurrentThread() - threadBefore;
                contextBytes += threadDelta;
                if (threadDelta != 0) contextNonZeroFrames++;
                if (GC.GetTotalAllocatedBytes(precise: true) != iterationBefore) processNonZeroFrames++;
            }

            Assert.IsGreaterThan(0, owner.Updates);
            Assert.IsGreaterThan(0, background.Updates, "the background behaviour must run in mixed mode");
            Assert.IsTrue(
                contextNonZeroFrames <= 1,
                $"mixed-mode dispatch must not allocate on the owner context thread; observed {contextBytes} B on " +
                $"{contextNonZeroFrames} of {OwnerMeasuredIterations} frames");
            Assert.IsTrue(
                context.PostAllocationCount <= MaxRuntimeOutlierFrames,
                $"the owner pump thread must not allocate between posts in mixed mode; observed " +
                $"{context.PostThreadAllocated} B on {context.PostAllocationCount} of {OwnerMeasuredIterations} iterations");
            Assert.IsTrue(
                processNonZeroFrames <= OwnerMeasuredIterations / 10,
                $"mixed-mode steady frames must not allocate on any thread; observed {processNonZeroFrames} of " +
                $"{OwnerMeasuredIterations} frames with allocation");
        }
        finally
        {
            TickManager.TryStopAsync(channel).GetAwaiter().GetResult();
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public void RunOnOwnerContextSyncDoesNotAllocatePerCall()
    {
        var channel = $"alloc-owner-sync-{Guid.NewGuid():N}";
        var context = new InlineTickContext();
        var probe = new TickProbe();

        var previousContext = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            var registrar = new Thread(() =>
            {
                SynchronizationContext.SetSynchronizationContext(null);
                TickManager.RegisterBehaviour(probe, channel, TickThreadMode.Owner, context);
            });
            registrar.Start();
            registrar.Join();

            var loop = GetChannel(channel);
            var method = loop.GetType().GetMethod(
                "RunOnOwnerContextSync",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "RunOnOwnerContextSync must exist on LoopChannel");
            var dispatch = (Action<ITickable, FrameEventArgs?, string>)Delegate.CreateDelegate(
                typeof(Action<ITickable, FrameEventArgs?, string>),
                loop,
                method!);

            for (var i = 0; i < 64; i++)
            {
                dispatch(probe, null, "Awake");
            }

            const int measurements = 1000;
            var allocated = 0L;
            var noisyCalls = 0;
            for (var i = 0; i < measurements; i++)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                dispatch(probe, null, "Awake");
                var delta = GC.GetAllocatedBytesForCurrentThread() - before;
                allocated += delta;
                if (delta != 0) noisyCalls++;
            }

            Assert.IsGreaterThanOrEqualTo(64, context.PostCount, "the behaviour must have been marshaled to the owner context");
            Assert.IsTrue(
                noisyCalls <= 1,
                $"RunOnOwnerContextSync must reuse its dispatch state; observed {allocated} B on {noisyCalls} of " +
                $"{measurements} calls");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public void BackgroundSyncPumpFramesDoNotAllocate()
    {
        var channel = $"alloc-sync-pump-{Guid.NewGuid():N}";
        const int startFrame = 50;
        const int endFrame = startFrame + 100;
        var done = 0;
        var frame = 0;
        var lastBytes = 0L;
        var allocated = 0L;
        var noisyFrames = 0;
        var probe = new TickProbe
        {
            UpdateCallback = _ =>
            {
                frame++;
                if (frame == startFrame)
                {
                    lastBytes = GC.GetAllocatedBytesForCurrentThread();
                    return;
                }

                if (frame > startFrame && frame <= endFrame)
                {
                    var now = GC.GetAllocatedBytesForCurrentThread();
                    var delta = now - lastBytes;
                    allocated += delta;
                    if (delta != 0) noisyFrames++;
                    lastBytes = now;
                }

                if (frame == endFrame)
                    Volatile.Write(ref done, 1);
            }
        };

        try
        {
            TickManager.SetUseAsyncLoop(false, channel);
            TickManager.SetTargetFPS(1000, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.Start(channel);

            WaitForFlag(ref done, 10_000, "the sync pump must reach the measured frame window");
            Assert.IsTrue(
                noisyFrames <= MaxRuntimeOutlierFrames,
                $"the synchronous pump thread must not allocate between steady frames; observed {allocated} B on " +
                $"{noisyFrames} of 100 frames");
        }
        finally
        {
            TickManager.TryStopAsync(channel).GetAwaiter().GetResult();
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public void BatchFixedStageSteadyFramesDoNotAllocate()
    {
        var channel = $"alloc-batch-{Guid.NewGuid():N}";
        var driver = new FakeFrameDriver();
        var probe = new TickProbe();

        try
        {
            TickManager.SetTargetFPS(1000, channel);
            TickManager.SetFixedUpdateInterval(5, channel);
            TickManager.SetFixedUpdateMaxSteps(1, channel);
            TickManager.SetFixedUpdateMode(TickFixedMode.Batch, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.SetFrameDriver(driver, channel);
            TickManager.Start(channel);
            Assert.IsTrue(WaitUntil(() => driver.IsAttached, 3_000), "the host driver must attach on Start");

            for (var i = 0; i < 64; i++)
            {
                Thread.Sleep(2);
                driver.Fire();
            }

            Assert.IsGreaterThan(0, probe.FixedBatches, "precondition: batch callbacks must run before measuring");
            var batchesBefore = probe.FixedBatches;
            var allocated = 0L;
            var noisyFrames = 0;
            for (var i = 0; i < 100; i++)
            {
                Thread.Sleep(2);
                var before = GC.GetAllocatedBytesForCurrentThread();
                driver.Fire();
                var delta = GC.GetAllocatedBytesForCurrentThread() - before;
                allocated += delta;
                if (delta != 0) noisyFrames++;
            }

            Assert.IsGreaterThan(batchesBefore, probe.FixedBatches, "the measured window must have produced batches");
            Assert.IsTrue(
                noisyFrames <= MaxRuntimeOutlierFrames,
                $"steady batch frames must reuse pooled args and allocate nothing; observed {allocated} B on " +
                $"{noisyFrames} of 100 frames");
        }
        finally
        {
            TickManager.TryStopAsync(channel).GetAwaiter().GetResult();
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public void BackgroundAsyncPumpFramesDoNotAllocate()
    {
        var channel = $"alloc-async-pump-{Guid.NewGuid():N}";
        const int startFrame = 50;
        const int endFrame = startFrame + 100;
        var done = 0;
        var frame = 0;
        var lastBytes = 0L;
        var allocated = 0L;
        var noisyFrames = 0;
        var probe = new TickProbe
        {
            UpdateCallback = _ =>
            {
                frame++;
                if (frame == startFrame)
                {
                    lastBytes = GC.GetTotalAllocatedBytes(precise: true);
                    return;
                }

                if (frame > startFrame && frame <= endFrame)
                {
                    var now = GC.GetTotalAllocatedBytes(precise: true);
                    var delta = now - lastBytes;
                    allocated += delta;
                    if (delta != 0) noisyFrames++;
                    lastBytes = now;
                }

                if (frame == endFrame)
                    Volatile.Write(ref done, 1);
            }
        };

        try
        {
            TickManager.SetUseAsyncLoop(true, channel);
            TickManager.SetTargetFPS(1000, channel);
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.Start(channel);

            // 测量线程零分配等待：不用 Task.Delay/事件超时，避免把测试自身的分配算进进程级计数。
            WaitForFlag(ref done, 15_000, "the async pump must reach the measured frame window");
            Assert.IsTrue(
                noisyFrames <= MaxRuntimeOutlierFrames,
                $"process-wide allocations across 100 async pump frames must stay at runtime noise; observed " +
                $"{allocated} B on {noisyFrames} of 100 frames");
        }
        finally
        {
            TickManager.TryStopAsync(channel).GetAwaiter().GetResult();
            TickManager.RemoveChannel(channel);
        }
    }

    // 线程池工作线程的首次初始化会分配线程局部队列；测量前先把最小工作线程数拉到运行中，避免算进测量窗口。
    private static void WarmThreadPool()
    {
        ThreadPool.GetMinThreads(out var workers, out _);
        if (workers < 1) return;
        using var release = new ManualResetEventSlim(false);
        var started = 0;
        for (var i = 0; i < workers; i++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                Interlocked.Increment(ref started);
                release.Wait();
            }, null);
        }

        var deadline = Environment.TickCount64 + 5_000;
        while (Volatile.Read(ref started) < workers && Environment.TickCount64 < deadline)
            Thread.Sleep(1);
        release.Set();
        Thread.Sleep(20);
    }

    private static void WaitForPost(ZeroAllocTickContext context)
    {
        var deadline = Environment.TickCount64 + 5_000;
        while (context.PendingCount == 0)
        {
            if (Environment.TickCount64 >= deadline)
                Assert.Fail("timed out waiting for the next posted owner iteration");
            Thread.SpinWait(50);
        }
    }

    private static void WaitForFlag(ref int flag, int timeoutMilliseconds, string failureMessage)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (Volatile.Read(ref flag) == 0)
        {
            if (Environment.TickCount64 >= deadline)
                Assert.Fail(failureMessage);
            Thread.Sleep(1);
        }
    }

    private static object GetChannel(string channel)
    {
        var channels = typeof(TickManager)
            .GetField("_channels", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;
        var tryGetValue = channels.GetType().GetMethod("TryGetValue")!;
        var arguments = new object?[] { channel, null };
        Assert.IsTrue((bool)tryGetValue.Invoke(channels, arguments)!, "the channel must exist in the registry");
        return arguments[1]!;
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

    private static bool WaitUntil(Func<bool> condition, int timeoutMilliseconds)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < timeoutMilliseconds)
        {
            if (condition()) return true;
            Thread.Sleep(5);
        }

        return condition();
    }
}
