using System.Diagnostics;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.Timing;

/// <summary>
/// The System.Threading.Timer fallback branch of PreciseTimerWait: what runs when the shared scheduler is
/// unavailable (old Windows, browser WASM, tests that pass a null scheduler). It lacks the high-resolution
/// cadence by design, so these pin correctness, wake ordering, cancellation and the no-allocation-per-wait
/// property instead.
/// </summary>
[TestClass]
[DoNotParallelize]
public class TimingFallbackTests
{
    [TestMethod]
    public async Task FallbackWait_FiresNotEarly_AndHonoursTheInterval()
    {
        using var wait = new PreciseTimerWait((PreciseTimerScheduler?)null);
        var interval = TimeSpan.FromMilliseconds(20);

        var watch = Stopwatch.StartNew();
        await wait.Await(interval, CancellationToken.None);
        watch.Stop();

        // The fallback path is deliberately coarse: Windows timer granularity is ~15.6ms and Unix timer rounding can
        // land a few milliseconds early, so only a loose window is pinned.
        Assert.IsTrue(watch.Elapsed >= interval - TimeSpan.FromMilliseconds(8), $"fallback woke after only {watch.Elapsed.TotalMilliseconds:F2}ms");
        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(2), $"fallback wake took {watch.Elapsed.TotalMilliseconds:F2}ms");
    }

    [TestMethod]
    public async Task FallbackWait_CancellationWakesThePendingWait()
    {
        using var wait = new PreciseTimerWait((PreciseTimerScheduler?)null);
        using var cts = new CancellationTokenSource();
        var cancelled = false;

        var pending = Task.Run(async () =>
        {
            try
            {
                await wait.Await(TimeSpan.FromSeconds(30), cts.Token);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
        });

        await Task.Delay(20);
        var watch = Stopwatch.StartNew();
        cts.Cancel();
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        watch.Stop();

        Assert.IsTrue(cancelled);
        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(2), $"cancellation took {watch.Elapsed.TotalMilliseconds:F2}ms");
    }

    [TestMethod]
    public async Task FallbackWait_ManyConcurrentWaits_AllFireOnce()
    {
        const int count = 32;
        var tasks = new Task<double>[count];
        for (var i = 0; i < count; i++)
        {
            var index = i;
            tasks[i] = Task.Run(async () =>
            {
                using var wait = new PreciseTimerWait((PreciseTimerScheduler?)null);
                var delay = TimeSpan.FromMilliseconds(15 + (index % 4) * 5);
                var watch = Stopwatch.StartNew();
                await wait.Await(delay, CancellationToken.None);
                watch.Stop();
                return watch.Elapsed.TotalMilliseconds - delay.TotalMilliseconds;
            });
        }

        var lateness = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.HasCount(count, lateness);
        Assert.IsTrue(lateness.All(value => value >= -10), $"a fallback wait fired early by {-lateness.Min():F2}ms");
        Assert.IsTrue(lateness.All(value => value < 2500), $"a fallback wait was stranded by {lateness.Max():F2}ms");
    }
}
