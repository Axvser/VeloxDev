using System.Collections.Concurrent;
using System.Diagnostics;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerRegistrationTests
{
    [TestMethod]
    public async Task DuplicateRegistrationIsIdempotentAndDispatchesOncePerFrame()
    {
        var channel = $"reg-idempotent-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var frameHits = new ConcurrentDictionary<TimeSpan, int>();
        var probe = new TickProbe(stages)
        {
            UpdateCallback = e => frameHits.AddOrUpdate(e.TotalTime, 1, (_, count) => count + 1)
        };

        TickManager.RegisterBehaviour(probe, channel);
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates >= 5, 3_000), "the behavior must start ticking");

            TickManager.RegisterBehaviour(probe, channel);
            var distinctBefore = frameHits.Count;
            Assert.IsTrue(
                await WaitUntilAsync(() => frameHits.Count >= distinctBefore + 5, 3_000),
                "the behavior must keep ticking after an in-flight duplicate registration");

            CollectionAssert.AreEqual(new[] { "Awake", "Start" }, stages.ToArray());
            Assert.AreEqual(1, TickManager.ActiveBehaviorCount(channel));
            AssertSingleDispatchPerFrame(frameHits);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
        }
    }

    [TestMethod]
    public async Task WeakDuplicateRegistrationIsIdempotent()
    {
        var channel = $"reg-weak-duplicate-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var frameHits = new ConcurrentDictionary<TimeSpan, int>();
        var probe = new TickProbe(stages)
        {
            UpdateCallback = e => frameHits.AddOrUpdate(e.TotalTime, 1, (_, count) => count + 1)
        };

        TickManager.RegisterBehaviourWeak(probe, channel);
        TickManager.RegisterBehaviourWeak(probe, channel);
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates >= 10, 3_000), "the weak behavior must tick");

            CollectionAssert.AreEqual(new[] { "Awake", "Start" }, stages.ToArray());
            Assert.AreEqual(1, TickManager.ActiveBehaviorCount(channel));
            AssertSingleDispatchPerFrame(frameHits);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
        }
    }

    [TestMethod]
    public async Task ReRegisterAfterRemovalSettlementRunsHooksAgain()
    {
        var channel = $"reg-re-register-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var frameHits = new ConcurrentDictionary<TimeSpan, int>();
        var probe = new TickProbe(stages)
        {
            UpdateCallback = e => frameHits.AddOrUpdate(e.TotalTime, 1, (_, count) => count + 1)
        };

        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates >= 5, 3_000));

            TickManager.UnregisterBehaviour(probe, channel);
            Assert.IsTrue(
                await WaitUntilAsync(
                    () => TickManager.ActiveBehaviorCount(channel) == 0 && stages.Contains("Exit"),
                    3_000),
                "removal settlement must finish before re-registering");
            var updatesAfterRemoval = probe.Updates;
            await Task.Delay(60);
            Assert.AreEqual(updatesAfterRemoval, probe.Updates, "an unregistered behavior must not keep ticking");

            TickManager.RegisterBehaviour(probe, channel);
            Assert.IsTrue(
                await WaitUntilAsync(() => stages.Count >= 5 && probe.Updates > updatesAfterRemoval + 2, 3_000),
                "re-registering after removal must run the start hooks again and resume ticks");

            CollectionAssert.AreEqual(
                new[] { "Awake", "Start", "Exit", "Awake", "Start" },
                stages.Take(5).ToArray());
            Assert.AreEqual(1, TickManager.ActiveBehaviorCount(channel));
            AssertSingleDispatchPerFrame(frameHits);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
        }
    }

    [TestMethod]
    public async Task ReRegisteringWhileRemovalIsPendingEndsRegistered()
    {
        var channel = $"reg-pending-readd-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var frameHits = new ConcurrentDictionary<TimeSpan, int>();
        var scheduled = 0;
        var probe = new TickProbe(stages);
        probe.UpdateCallback = e =>
        {
            frameHits.AddOrUpdate(e.TotalTime, 1, (_, count) => count + 1);
            if (Interlocked.Exchange(ref scheduled, 1) == 0)
            {
                TickManager.UnregisterBehaviour(probe, channel);
                TickManager.RegisterBehaviour(probe, channel);
            }
        };

        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(
                await WaitUntilAsync(
                    () => stages.Count >= 5 && stages.Count(stage => stage == "Start") == 2 &&
                          TickManager.ActiveBehaviorCount(channel) == 1 && probe.Updates > 5,
                    3_000),
                "unregister followed by register must settle removal and then a fresh registration");

            CollectionAssert.AreEqual(
                new[] { "Awake", "Start", "Exit", "Awake", "Start" },
                stages.Take(5).ToArray());
            Assert.AreEqual(1, TickManager.ActiveBehaviorCount(channel));
            AssertSingleDispatchPerFrame(frameHits);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
        }
    }

    [TestMethod]
    public async Task ConcurrentDuplicateRegistrationRunsHooksOnceAndDispatchesOnce()
    {
        var channel = $"reg-concurrent-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var frameHits = new ConcurrentDictionary<TimeSpan, int>();
        var probe = new TickProbe(stages)
        {
            UpdateCallback = e => frameHits.AddOrUpdate(e.TotalTime, 1, (_, count) => count + 1)
        };

        using var gate = new ManualResetEventSlim(false);
        var registrations = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() =>
            {
                gate.Wait();
                for (var i = 0; i < 50; i++) TickManager.RegisterBehaviour(probe, channel);
            }))
            .ToArray();

        TickManager.Start(channel);
        try
        {
            gate.Set();
            await Task.WhenAll(registrations);
            var distinctBefore = frameHits.Count;
            Assert.IsTrue(
                await WaitUntilAsync(() => probe.Updates >= 10 && frameHits.Count >= distinctBefore + 10, 3_000),
                "the behavior must tick after concurrent duplicate registrations");
            await Task.Delay(80);

            CollectionAssert.AreEqual(new[] { "Awake", "Start" }, stages.ToArray());
            Assert.AreEqual(1, TickManager.ActiveBehaviorCount(channel));
            AssertSingleDispatchPerFrame(frameHits);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
        }
    }

    private static void AssertSingleDispatchPerFrame(ConcurrentDictionary<TimeSpan, int> frameHits)
    {
        var observed = frameHits.ToArray();
        Assert.IsTrue(observed.Length > 0, "at least one frame must have been recorded");
        Assert.IsTrue(
            observed.All(pair => pair.Value == 1),
            "a behavior must be dispatched at most once per frame; duplicated frames: " +
            string.Join(", ", observed.Where(pair => pair.Value != 1).Select(pair => $"{pair.Key.TotalMilliseconds:F3}ms x{pair.Value}")));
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
