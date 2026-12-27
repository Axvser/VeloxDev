using System.Collections.Concurrent;
using System.Diagnostics;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerSinglePumpTests
{
    [TestMethod]
    public async Task UpdateAndFixedUpdateShareThePumpThread()
    {
        var channel = $"pump-thread-{Guid.NewGuid():N}";
        var threads = new ConcurrentDictionary<int, byte>();
        var updates = 0;
        var fixedUpdates = 0;

        TickManager.SetUseAsyncLoop(false, channel);
        var probe = new TickProbe
        {
            UpdateCallback = _ =>
            {
                threads.TryAdd(Environment.CurrentManagedThreadId, 0);
                Interlocked.Increment(ref updates);
            },
            FixedUpdateCallback = _ =>
            {
                threads.TryAdd(Environment.CurrentManagedThreadId, 0);
                Interlocked.Increment(ref fixedUpdates);
            }
        };
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(
                await WaitUntilAsync(() => Volatile.Read(ref updates) > 2 && Volatile.Read(ref fixedUpdates) > 2, 3_000),
                "both stages must run");
            Assert.AreEqual(1, threads.Count, "Update and FixedUpdate must run on the same pump thread");
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    [TestMethod]
    public async Task AsyncPumpDrivesBothStagesSerially()
    {
        var channel = $"pump-async-{Guid.NewGuid():N}";
        var active = 0;
        var maxActive = 0;
        var updates = 0;
        var fixedUpdates = 0;

        TickManager.SetUseAsyncLoop(true, channel);
        var probe = new TickProbe
        {
            UpdateCallback = _ =>
            {
                Enter();
                Interlocked.Increment(ref updates);
                Leave();
            },
            FixedUpdateCallback = _ =>
            {
                Enter();
                Interlocked.Increment(ref fixedUpdates);
                Leave();
            }
        };
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(
                await WaitUntilAsync(() => Volatile.Read(ref updates) > 2 && Volatile.Read(ref fixedUpdates) > 2, 3_000),
                "both stages must run on the async pump");
            Assert.AreEqual(1, Volatile.Read(ref maxActive), "Update and FixedUpdate hooks must never overlap");
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }

        void Enter()
        {
            var now = Interlocked.Increment(ref active);
            int observed;
            while ((observed = Volatile.Read(ref maxActive)) < now)
                Interlocked.CompareExchange(ref maxActive, now, observed);
        }

        void Leave() => Interlocked.Decrement(ref active);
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
