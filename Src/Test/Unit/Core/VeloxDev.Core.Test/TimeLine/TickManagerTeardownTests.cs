using System.Collections.Concurrent;
using System.Diagnostics;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerTeardownTests
{
    [TestMethod]
    public async Task TryStopAsyncReportsAbsentStoppedAndConfirmedStop()
    {
        var absent = $"teardown-absent-{Guid.NewGuid():N}";
        Assert.IsFalse(TickManager.ChannelNames.Contains(absent));
        Assert.IsTrue(await TickManager.TryStopAsync(absent), "stopping an absent channel must report true");
        Assert.IsFalse(TickManager.ChannelNames.Contains(absent), "stopping an absent channel must not create it");

        var channel = $"teardown-stop-{Guid.NewGuid():N}";
        var probe = new TickProbe();
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates > 0, 3_000));
            Assert.IsTrue(await TickManager.TryStopAsync(channel), "a normal stop must confirm pump exit");
            Assert.IsFalse(TickManager.IsRunning(channel));
            Assert.IsTrue(TickManager.ChannelNames.Contains(channel), "a stopped channel stays registered");
            Assert.IsTrue(await TickManager.TryStopAsync(channel), "stopping an already stopped channel must report true");
            Assert.IsFalse(TickManager.IsRunning(channel));
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task TryStopAsyncReturnsFalseWhenThePumpOutlivesTheShutdownBudget()
    {
        var channel = $"teardown-timeout-{Guid.NewGuid():N}";
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var enteredOnce = 0;
        var left = 0;

        var probe = new TickProbe
        {
            UpdateCallback = _ =>
            {
                if (Interlocked.Exchange(ref enteredOnce, 1) != 0) return;
                entered.Set();
                release.Wait(5_000);
                Volatile.Write(ref left, 1);
            }
        };

        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(entered.Wait(3_000), "the blocking hook must start");
            var confirmed = await TickManager.TryStopAsync(channel);
            Assert.IsFalse(confirmed, "a pump still inside a hook after the shutdown budget must report false");
            Assert.IsFalse(TickManager.IsRunning(channel));
        }
        finally
        {
            release.Set();
            await WaitUntilAsync(() => Volatile.Read(ref left) == 1, 3_000);
            await Task.Delay(80);
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task RemoveChannelIsRefusedWhileRunningAndTearsDownAfterStop()
    {
        var channel = $"teardown-remove-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var probe = new TickProbe(stages);
        var errors = new ConcurrentQueue<TickBehaviorErrorEventArgs>();
        EventHandler<TickBehaviorErrorEventArgs> handler = (_, e) =>
        {
            if (e.ChannelName == channel) errors.Enqueue(e);
        };

        TickManager.SetTargetFPS(30, channel);
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        TickManager.OnBehaviorError += handler;
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates > 0, 3_000));
            Assert.IsFalse(TickManager.RemoveChannel(channel), "a running channel must not be removable");
            Assert.IsTrue(TickManager.IsRunning(channel));

            Assert.IsTrue(await TickManager.TryStopAsync(channel));
            Assert.IsTrue(TickManager.RemoveChannel(channel), "a stopped channel must be removable");
            CollectionAssert.AreEqual(
                new[] { "Awake", "Start", "Exit" },
                stages.ToArray(),
                "removal must run Exit synchronously on the calling thread");
            Assert.AreEqual(1, stages.Count(stage => stage == "Exit"),
                "teardown must run Exit exactly once per registered behavior");
            Assert.AreEqual(0, errors.Count);

            Assert.IsFalse(TickManager.ChannelNames.Contains(channel));
            Assert.IsFalse(TickManager.RemoveChannel(channel), "removing an absent channel must report false");
            Assert.IsNull(TickManager.GetStatistics(channel));
            Assert.IsNull(TickManager.Bus(channel));
            Assert.IsFalse(TickManager.IsRunning(channel));
        }
        finally
        {
            TickManager.OnBehaviorError -= handler;
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }

        var freshStages = new ConcurrentQueue<string>();
        var freshProbe = new TickProbe(freshStages);
        TickManager.RegisterBehaviour(freshProbe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => freshProbe.Updates > 0, 3_000));
            Assert.AreEqual(60, TickManager.TargetFPS(channel), "a recreated channel starts from default configuration");
            CollectionAssert.AreEqual(new[] { "Awake", "Start" }, freshStages.ToArray());
            Assert.AreEqual(1, TickManager.ActiveBehaviorCount(channel));
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public async Task RemoveChannelIsolatesTeardownHookErrors()
    {
        var channel = $"teardown-errors-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var errors = new ConcurrentQueue<TickBehaviorErrorEventArgs>();
        EventHandler<TickBehaviorErrorEventArgs> handler = (_, e) =>
        {
            if (e.ChannelName == channel) errors.Enqueue(e);
        };
        var probe = new TickProbe(stages)
        {
            ThrowOnExit = true
        };

        TickManager.OnBehaviorError += handler;
        try
        {
            TickManager.RegisterBehaviour(probe, channel);
            TickManager.Start(channel);
            Assert.IsTrue(await WaitUntilAsync(() => probe.Updates > 0, 3_000));
            Assert.IsTrue(await TickManager.TryStopAsync(channel));

            Assert.IsTrue(TickManager.RemoveChannel(channel));
            CollectionAssert.AreEqual(
                new[] { "Awake", "Start", "Exit" },
                stages.ToArray(),
                "a throwing Exit must still let teardown remove the behavior");
            var reported = errors.Select(e => e.Stage).ToArray();
            CollectionAssert.AreEqual(new[] { "Exit" }, reported);
            Assert.IsTrue(errors.All(e => e.Exception is InvalidOperationException));
        }
        finally
        {
            TickManager.OnBehaviorError -= handler;
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public void RemoveChannelDiscardsUnsettledOperationsWithoutHooks()
    {
        var channel = $"teardown-unsettled-{Guid.NewGuid():N}";
        var stages = new ConcurrentQueue<string>();
        var probe = new TickProbe(stages);
        TickManager.RegisterBehaviour(probe, channel);

        Assert.IsTrue(TickManager.RemoveChannel(channel));
        Assert.AreEqual(0, stages.Count, "an unsettled registration never ran hooks and must not run teardown hooks");
        Assert.IsFalse(TickManager.ChannelNames.Contains(channel));
        Assert.IsNull(TickManager.GetStatistics(channel));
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
