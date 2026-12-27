using VeloxDev.TimeLine;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.TimeLine;

/// <summary>
/// TickManager's async loops take their waits from whatever backend is registered with the timing registry; the test
/// drives those waits by hand instead of waiting on a wall clock.
/// </summary>
[TestClass]
[DoNotParallelize]
public class TickManagerBackendTests
{

    [TestMethod]
    public async Task AsyncChannelLoops_WakeThroughTheRegisteredWaitBackend()
    {
        var scheduler = new ManualScheduler();
        TimerCore.RegisterTimerWaitScheduler(scheduler);
        var channel = $"backend-{Guid.NewGuid():N}";
        var counter = new Counter();
        try
        {
            TickManager.SetTargetFPS(60, channel);
            TickManager.SetUseAsyncLoop(true, channel);
            TickManager.RegisterBehaviour(counter, channel);
            TickManager.Start(channel);

            var wait = WaitForArmed(scheduler);
            Assert.IsNotNull(wait, "a channel loop must arm its wait on the registered backend");
            Assert.IsTrue(
                wait!.LastInterval > TimeSpan.Zero && wait.LastInterval <= TimeSpan.FromMilliseconds(60),
                $"the armed wait asked for {wait.LastInterval.TotalMilliseconds:F2}ms");

            var schedulesBefore = wait.ScheduleCount;
            var callsBefore = Volatile.Read(ref counter.Calls);

            // 手动后端不会自己推进墙钟；睡过已武装的间隔，让下一次唤醒确实到期。
            var armedInterval = wait.LastInterval;
            if (armedInterval > TimeSpan.Zero)
                Thread.Sleep((int)Math.Ceiling(armedInterval.TotalMilliseconds) + 5);

            Assert.IsTrue(wait.Fire());
            Assert.IsTrue(
                WaitUntil(() => Volatile.Read(ref counter.Calls) > callsBefore),
                "firing the backend wait must run a tick callback");

            Assert.IsTrue(
                WaitUntil(() => wait.ScheduleCount > schedulesBefore),
                $"the loop must re-arm the backend wait after the frame; calls={counter.Calls}; waits=" +
                string.Join(",", System.Linq.Enumerable.Select(scheduler.Snapshot(), w => $"{w.ScheduleCount}/{(w.IsArmed ? 1 : 0)}")));
        }
        finally
        {
            if (TickManager.IsRunning(channel)) await TickManager.StopAsync(channel);
            TimerCore.UnregisterTimerWaitScheduler();
        }
    }

    // FixedUpdate 先起、Update 后起：取最后一个已武装的等待，就是 Update 泵的那一个。
    private static ManualWait? WaitForArmed(ManualScheduler scheduler)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var waits = scheduler.Snapshot();
            for (var i = waits.Length - 1; i >= 0; i--)
            {
                if (waits[i].IsArmed && waits[i].ScheduleCount > 0) return waits[i];
            }
            Thread.Sleep(5);
        }
        return null;
    }

    private static bool WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(5);
        }
        return condition();
    }
}
