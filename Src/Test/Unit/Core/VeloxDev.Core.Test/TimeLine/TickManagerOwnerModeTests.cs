using System.Collections.Concurrent;
using System.Diagnostics;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerOwnerModeTests
{
    [TestMethod]
    public async Task OwnerHooksAndErrorsRunOnTheCapturedContextThread()
    {
        var channel = $"owner-context-{Guid.NewGuid():N}";
        var context = new ManualTickContext();
        var hookThreads = new ConcurrentDictionary<string, int>();
        var stages = new ConcurrentQueue<string>();
        var errors = new ConcurrentQueue<(string Stage, int ThreadId)>();
        EventHandler<TickBehaviorErrorEventArgs>? handler = null;
        handler = (_, e) =>
        {
            if (e.ChannelName == channel) errors.Enqueue((e.Stage, Environment.CurrentManagedThreadId));
        };
        var probe = new TickProbe(stages)
        {
            UpdateCallback = _ =>
            {
                hookThreads.TryAdd("Update", Environment.CurrentManagedThreadId);
                throw new InvalidOperationException("owner-update");
            },
            FixedUpdateCallback = _ => hookThreads.TryAdd("FixedUpdate", Environment.CurrentManagedThreadId),
            LateUpdateCallback = _ => hookThreads.TryAdd("LateUpdate", Environment.CurrentManagedThreadId)
        };

        TickManager.OnBehaviorError += handler;
        try
        {
            TickManager.SetTargetFPS(1000, channel);
            TickManager.SetFixedUpdateInterval(5, channel);
            RegisterWithContext(channel, probe, context, TickThreadMode.Owner);

            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => context.PendingCount > 0, 3_000), "the owner pump must post an iteration");
            await Task.Delay(20);
            var pumpThreadId = Environment.CurrentManagedThreadId;
            context.RunPending();

            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates > 0 && errors.Count > 0, 3_000), "the owner hooks and error must have run");
            Assert.IsNotEmpty(hookThreads);
            foreach (var pair in hookThreads)
                Assert.AreEqual(pumpThreadId, pair.Value, $"{pair.Key} must run on the owner context thread");
            Assert.IsTrue(errors.TryDequeue(out var error));
            Assert.AreEqual("Update", error.Stage);
            Assert.AreEqual(pumpThreadId, error.ThreadId, "error reporting for an owner behaviour runs on the owner context thread");
            CollectionAssert.AreEqual(new[] { "Awake", "Start" }, stages.Take(2).ToArray());
        }
        finally
        {
            TickManager.OnBehaviorError -= handler;
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task OwnerTimerPumpKeepsAtMostOneOutstandingIterationWhileContextIsBusy()
    {
        var channel = $"owner-backpressure-{Guid.NewGuid():N}";
        var context = new ManualTickContext();
        var probe = new TickProbe();

        try
        {
            TickManager.SetTargetFPS(1000, channel);
            RegisterWithContext(channel, probe, context, TickThreadMode.Owner);
            TickManager.Start(channel);

            Assert.IsTrue(await WaitUntilAsync(() => context.PendingCount > 0, 3_000), "the first iteration must be posted");
            await Task.Delay(80);
            Assert.AreEqual(1, context.PendingCount, "a busy context must not accumulate queued pump iterations");
            var postsWhileBusy = context.PostCount;
            Assert.IsLessThanOrEqualTo(2, postsWhileBusy, "the pump must not post another iteration before the first completes");

            context.RunPending();
            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates == 1, 3_000), "the first iteration must run on the context");

            Assert.IsTrue(
                await WaitUntilAsync(() => context.PostCount > postsWhileBusy && context.PendingCount > 0, 3_000),
                "the next wait must be armed only after the iteration completes");
            Assert.AreEqual(1, context.PendingCount, "still only one outstanding iteration");
            Assert.AreEqual(1, probe.Updates, "the second posted iteration must not have run before it is pumped");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task OwnerWithoutContextFallsBackToThePumpThreadWithoutError()
    {
        var channel = $"owner-fallback-{Guid.NewGuid():N}";
        var ownerThreadId = Environment.CurrentManagedThreadId;
        var hookThreadId = 0;
        var errors = 0;
        var stages = new ConcurrentQueue<string>();
        EventHandler<TickBehaviorErrorEventArgs> handler = (_, e) =>
        {
            if (e.ChannelName == channel) Interlocked.Increment(ref errors);
        };
        var probe = new TickProbe(stages)
        {
            UpdateCallback = _ => Volatile.Write(ref hookThreadId, Environment.CurrentManagedThreadId)
        };

        TickManager.OnBehaviorError += handler;
        try
        {
            TickManager.SetUseAsyncLoop(false, channel);
            TickManager.SetTargetFPS(500, channel);
            TickManager.RegisterBehaviour(probe, channel, TickThreadMode.Owner, null);
            TickManager.Start(channel);

            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates > 0, 3_000), "the fallback handler must tick");
            Assert.AreEqual(0, Volatile.Read(ref errors), "missing owner context is not an error");
            CollectionAssert.AreEqual(new[] { "Awake", "Start" }, stages.Take(2).ToArray());
            Assert.AreNotEqual(ownerThreadId, Volatile.Read(ref hookThreadId), "the no-context fallback runs on the pump thread");
        }
        finally
        {
            TickManager.OnBehaviorError -= handler;
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task BackgroundModeIgnoresOwnerContextAndRunsOffContext()
    {
        var channel = $"background-mode-{Guid.NewGuid():N}";
        var context = new ManualTickContext();
        var callerThreadId = Environment.CurrentManagedThreadId;
        var hookThreadId = 0;
        var probe = new TickProbe
        {
            UpdateCallback = _ => Volatile.Write(ref hookThreadId, Environment.CurrentManagedThreadId)
        };

        try
        {
            TickManager.SetUseAsyncLoop(false, channel);
            TickManager.SetTargetFPS(500, channel);
            RegisterWithContext(channel, probe, context, TickThreadMode.Background);
            TickManager.Start(channel);

            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates > 0, 3_000), "a background behaviour must tick on the pump");
            Assert.AreNotEqual(callerThreadId, Volatile.Read(ref hookThreadId), "Background mode must run off the captured context thread");
            Assert.AreEqual(0, context.PostCount, "Background mode must not post work to the captured context");

            // 手写注册入口保持旧的 Background 默认语义。
            var legacyChannel = $"background-legacy-{Guid.NewGuid():N}";
            var legacyThreadId = 0;
            var legacy = new TickProbe
            {
                UpdateCallback = _ => Volatile.Write(ref legacyThreadId, Environment.CurrentManagedThreadId)
            };
            var previous = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(context);
                TickManager.SetUseAsyncLoop(false, legacyChannel);
                TickManager.RegisterBehaviour(legacy, legacyChannel);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
            TickManager.Start(legacyChannel);
            try
            {
                Assert.IsTrue(await WaitUntilAsync(() => legacy.Updates > 0, 3_000));
                Assert.AreNotEqual(callerThreadId, Volatile.Read(ref legacyThreadId),
                    "the legacy RegisterBehaviour overload must keep running on the pump thread");
            }
            finally
            {
                await TickManager.TryStopAsync(legacyChannel);
                TickManager.RemoveChannel(legacyChannel);
            }
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task OwnerModeKeepsOrderingHandledAndLifecycleSemantics()
    {
        var channel = $"owner-order-{Guid.NewGuid():N}";
        var context = new ManualTickContext();
        var events = new ConcurrentQueue<string>();
        var lowStages = new ConcurrentQueue<string>();
        var highStages = new ConcurrentQueue<string>();
        var firstFrameHandled = 0;
        var lowThread = 0;
        var highThread = 0;
        var low = new TickProbe(lowStages)
        {
            Order = -5,
            UpdateCallback = e =>
            {
                Volatile.Write(ref lowThread, Environment.CurrentManagedThreadId);
                events.Enqueue("low");
                if (Interlocked.Exchange(ref firstFrameHandled, 1) == 0)
                    e.Handled = true;
            }
        };
        var high = new TickProbe(highStages)
        {
            Order = 5,
            UpdateCallback = _ =>
            {
                Volatile.Write(ref highThread, Environment.CurrentManagedThreadId);
                events.Enqueue("high");
            }
        };

        try
        {
            TickManager.SetTargetFPS(1000, channel);
            RegisterWithContext(channel, low, context, TickThreadMode.Owner);
            RegisterWithContext(channel, high, context, TickThreadMode.Owner);
            TickManager.Start(channel);

            Assert.IsTrue(await WaitUntilAsync(() => context.PendingCount > 0, 3_000));
            await Task.Delay(10);
            var firstPumpThread = Environment.CurrentManagedThreadId;
            context.RunPending();

            Assert.IsTrue(await WaitUntilAsync(() => low.Updates > 0, 3_000));
            Assert.AreEqual(0, high.Updates, "Handled in the first Update must stop later behaviours for that frame");
            Assert.AreEqual(firstPumpThread, Volatile.Read(ref lowThread));
            CollectionAssert.AreEqual(new[] { "Awake", "Start" }, lowStages.Take(2).ToArray());
            CollectionAssert.AreEqual(new[] { "Awake", "Start" }, highStages.Take(2).ToArray());

            Assert.IsTrue(await WaitUntilAsync(() => context.PendingCount > 0, 3_000));
            await Task.Delay(10);
            var secondPumpThread = Environment.CurrentManagedThreadId;
            context.RunPending();

            Assert.IsTrue(await WaitUntilAsync(() => high.Updates > 0 && low.Updates >= 2, 3_000));
            Assert.AreEqual(secondPumpThread, Volatile.Read(ref highThread));
            var recorded = events.ToArray();
            CollectionAssert.AreEqual(new[] { "low", "low", "high" }, recorded,
                "after Handled clears the next frame runs both behaviours in (Order, registration) order");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task ConflictingOwnerContextIsReportedAndMixedModesPreserveOrderAndThreads()
    {
        var channel = $"owner-mixed-{Guid.NewGuid():N}";
        var contextA = new ManualTickContext();
        var contextB = new ManualTickContext();
        var events = new ConcurrentQueue<string>();
        var threadByBehavior = new ConcurrentDictionary<string, int>();
        var errors = new ConcurrentQueue<TickBehaviorErrorEventArgs>();
        EventHandler<TickBehaviorErrorEventArgs> handler = (_, e) =>
        {
            if (e.ChannelName == channel) errors.Enqueue(e);
        };
        var owner = new TickProbe
        {
            Order = 0,
            UpdateCallback = _ =>
            {
                threadByBehavior["owner"] = Environment.CurrentManagedThreadId;
                events.Enqueue("owner");
            }
        };
        var conflicting = new TickProbe
        {
            Order = 1,
            UpdateCallback = _ =>
            {
                threadByBehavior["conflicting"] = Environment.CurrentManagedThreadId;
                events.Enqueue("conflicting");
            }
        };
        var background = new TickProbe
        {
            Order = 2,
            UpdateCallback = _ =>
            {
                threadByBehavior["background"] = Environment.CurrentManagedThreadId;
                events.Enqueue("background");
            }
        };

        TickManager.OnBehaviorError += handler;
        try
        {
            TickManager.SetTargetFPS(1000, channel);
            RegisterWithContext(channel, owner, contextA, TickThreadMode.Owner);
            RegisterWithContext(channel, conflicting, contextB, TickThreadMode.Owner);
            TickManager.RegisterBehaviour(background, channel);
            TickManager.Start(channel);

            Assert.IsTrue(await WaitUntilAsync(() => contextA.PendingCount > 0, 3_000), "the bound owner context must receive the iteration");
            Assert.AreEqual(0, contextB.PendingCount, "a conflicting owner context must not be used");
            await Task.Delay(15);
            var pumpThreadId = Environment.CurrentManagedThreadId;
            contextA.RunPending();

            Assert.IsTrue(
                await WaitUntilAsync(() => owner.Updates > 0 && conflicting.Updates > 0 && background.Updates > 0, 3_000),
                "all three behaviours must tick in the same frame");

            CollectionAssert.AreEqual(new[] { "owner", "conflicting", "background" }, events.ToArray(),
                "mixed modes must preserve (Order, registration) dispatch order");
            Assert.AreEqual(pumpThreadId, threadByBehavior["owner"], "the bound Owner behaviour runs on its context thread");
            Assert.AreNotEqual(pumpThreadId, threadByBehavior["conflicting"],
                "a conflicting Owner behaviour falls back off the bound context");
            Assert.AreNotEqual(pumpThreadId, threadByBehavior["background"],
                "a Background behaviour on an owner-bound channel still runs off the owner context");

            var conflictErrors = errors.Where(e => e.Stage == "ThreadMode").ToArray();
            Assert.AreEqual(1, conflictErrors.Length, "exactly one conflicting owner registration must be reported");
            Assert.IsInstanceOfType<InvalidOperationException>(conflictErrors[0].Exception);
        }
        finally
        {
            TickManager.OnBehaviorError -= handler;
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task OwnerTeardownHooksFallBackAfterTimeoutAndRunOnce()
    {
        var channel = $"owner-teardown-timeout-{Guid.NewGuid():N}";
        var context = new ManualTickContext();
        var stages = new ConcurrentQueue<string>();
        var probe = new TickProbe(stages);

        var registrar = new Thread(() => RegisterWithContext(channel, probe, context, TickThreadMode.Owner));
        registrar.Start();
        registrar.Join();

        var runnerStop = 0;
        var runner = new Thread(() =>
        {
            while (Volatile.Read(ref runnerStop) == 0)
            {
                if (context.RunPending() == 0) Thread.Sleep(1);
            }
        })
        {
            IsBackground = true,
            Name = "VeloxDev.Test.OwnerTeardownRunner"
        };
        runner.Start();

        try
        {
            TickManager.SetTargetFPS(1000, channel);
            TickManager.Start(channel);
            Assert.IsTrue(
                await WaitUntilAsync(() => stages.Count >= 2, 3_000),
                "registration settlement must run on the bound owner context");

            Assert.IsTrue(await TickManager.TryStopAsync(channel));
            Volatile.Write(ref runnerStop, 1);
            runner.Join(3_000);

            var stopwatch = Stopwatch.StartNew();
            Assert.IsTrue(TickManager.RemoveChannel(channel), "the stopped channel must be removable");
            stopwatch.Stop();

            CollectionAssert.AreEqual(
                new[] { "Awake", "Start", "Exit" },
                stages.ToArray(),
                "a context that does not dispatch must fall back to the calling thread for the teardown hook");
            Assert.IsGreaterThanOrEqualTo(150L, stopwatch.ElapsedMilliseconds,
                $"the owner Exit hook must wait out the 200 ms sync-dispatch timeout; elapsed {stopwatch.ElapsedMilliseconds} ms");

            context.RunPending();
            CollectionAssert.AreEqual(
                new[] { "Awake", "Start", "Exit" },
                stages.ToArray(),
                "late callbacks for timed-out hooks must not execute the hooks a second time");
        }
        finally
        {
            Volatile.Write(ref runnerStop, 1);
            runner.Join(3_000);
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
}
