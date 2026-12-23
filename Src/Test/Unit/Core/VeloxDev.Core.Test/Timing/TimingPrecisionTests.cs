using System.Diagnostics;
using System.Runtime.InteropServices;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.Timing;

/// <summary>
/// Wall-clock precision of the shared wait path and the Unix sub-millisecond sleep. These pin the scheduler that
/// replaced per-animation OS timers: an unfixed Windows timer wakes ~15.6ms late, an unfixed Unix timer queue
/// jitters by ~6ms at 60Hz, and Thread.Sleep truncates Unix Timespans to whole milliseconds.
/// </summary>
[TestClass]
[DoNotParallelize]
public class TimingPrecisionTests
{
    private static readonly TimeSpan HighRate = TimeSpan.FromMilliseconds(1000.0 / 120);

    [TestMethod]
    public async Task PreciseWait_At120Hz_HoldsCadenceAndBoundedJitter()
    {
        using var waiter = new PreciseTimerWait();
        var timestamps = new List<long>(90);

        for (var i = 0; i < 90; i++)
        {
            await waiter.Await(HighRate, CancellationToken.None);
            timestamps.Add(Stopwatch.GetTimestamp());
        }

        var target = HighRate.TotalMilliseconds;
        var stats = TimingStats.FromTimestamps(timestamps, skipIntervals: 2);
        var coarse = TimingEnvironment.IsCoarse;
        var slack = TimingEnvironment.WakeSlackMs;
        var meanUpper = target + (coarse ? slack * 6 : 0.8);
        var p50Upper = target + (coarse ? slack * 5 : 2.0);
        var p95Tolerance = OperatingSystem.IsWindows() ? 3.5 : 2.5;
        var p95Upper = target + (coarse ? 250d : p95Tolerance);
        var diag = TimingDiagnostics.Describe();
        Console.WriteLine($"{diag} | sleepFloorMs={TimingEnvironment.SleepFloorMs:F2}");
        Assert.AreEqual(87, stats.Count);
        Assert.IsTrue(
            stats.Mean >= target - 0.5 && stats.Mean <= meanUpper,
            $"mean interval should track {target:F2}ms, was {stats.Mean:F2}ms (upper {meanUpper:F2}ms) | {diag}");
        Assert.IsTrue(stats.P50 <= p50Upper, $"median interval was {stats.P50:F2}ms (upper {p50Upper:F2}ms) | {diag}");
        Assert.IsTrue(
            stats.P95 <= p95Upper,
            $"p95 interval should stay under {p95Upper:F2}ms, was {stats.P95:F2}ms | {diag}");
        Assert.IsTrue(stats.Min >= target - 1.5, $"a wait woke early at {stats.Min:F2}ms | {diag}");
    }

    [TestMethod]
    public void PreciseSleep_SubMillisecondWait_IsNotTruncated()
    {
        // Windows 的短睡眠走 PreciseWaitableTimer，不经过 PreciseSleep 的 Unix 路径。
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;

        var samples = new List<double>(20);
        for (var i = 0; i < 20; i++)
        {
            var watch = Stopwatch.StartNew();
            PreciseSleep.Sleep(TimeSpan.FromMilliseconds(1.6));
            watch.Stop();
            samples.Add(watch.Elapsed.TotalMilliseconds);
        }

        var threadSamples = new List<double>(20);
        for (var i = 0; i < 20; i++)
        {
            var watch = Stopwatch.StartNew();
            Thread.Sleep(1);
            watch.Stop();
            threadSamples.Add(watch.Elapsed.TotalMilliseconds);
        }

        var stats = TimingStats.FromValues(samples);
        var threadMean = TimingStats.FromValues(threadSamples).Mean;
        var upper = TimingEnvironment.IsCoarse ? Math.Max(2.5, threadMean + 10.0) : 2.5;
        var diag = TimingDiagnostics.Describe();
        Console.WriteLine($"{diag} | ThreadSleep1MeanMs={threadMean:F2}");
        // Thread.Sleep(1.6ms) 在 Unix 上被截成 1ms（实测约 1.08ms）；nanosleep 应落在 1.6ms 附近。
        // 粗粒度宿主（虚拟化的 macOS runner）连原始睡眠都会晚 6-8ms，此时以上限跟随 Thread.Sleep 地板。
        Assert.IsTrue(
            stats.Mean >= 1.4,
            $"1.6ms sleep must not truncate to whole milliseconds, mean was {stats.Mean:F2}ms; Thread.Sleep(1) mean was {threadMean:F2}ms | {diag}");
        Assert.IsTrue(
            stats.Mean <= upper,
            $"1.6ms sleep overshot, mean was {stats.Mean:F2}ms (upper {upper:F2}ms); Thread.Sleep(1) mean was {threadMean:F2}ms | {diag}");
    }

    [TestMethod]
    public void PlatformGuards_ExcludeBrowserAndNonWindows()
    {
        Assert.IsTrue(PreciseWaitableTimer.CanCreate(isWindows: true, isBrowser: false));
        Assert.IsFalse(PreciseWaitableTimer.CanCreate(isWindows: true, isBrowser: true));
        Assert.IsFalse(PreciseWaitableTimer.CanCreate(isWindows: false, isBrowser: false));
        Assert.IsFalse(PreciseTimerScheduler.ShouldCreate(isBrowser: true));
        Assert.IsTrue(PreciseTimerScheduler.ShouldCreate(isBrowser: false));
        Assert.IsTrue(PreciseSleep.CanUseNativeSleep(isWindows: false, isBrowser: false));
        Assert.IsFalse(PreciseSleep.CanUseNativeSleep(isWindows: true, isBrowser: false));
        Assert.IsFalse(PreciseSleep.CanUseNativeSleep(isWindows: false, isBrowser: true));
    }

    [TestMethod]
    public void UnsupportedWindowsWarning_StatesPrecisionAndNeverRaisesTimerResolution()
    {
        var message = PreciseWaitableTimer.UnavailableWarning(87);
        StringAssert.Contains(message, "Windows 10 version 1803");
        StringAssert.Contains(message, "frame loop precision", StringComparison.OrdinalIgnoreCase);
        StringAssert.Contains(message, "insufficient", StringComparison.OrdinalIgnoreCase);
        StringAssert.Contains(message, "timeBeginPeriod(1)");
        StringAssert.Contains(message, "never perform this action", StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task PreciseTimerWait_ManyConcurrentWaits_AllFireOnce()
    {
        const int count = 64;
        var tasks = new Task<double>[count];
        for (var i = 0; i < count; i++)
        {
            var index = i;
            tasks[i] = Task.Run(async () =>
            {
                using var wait = new PreciseTimerWait();
                var delay = TimeSpan.FromMilliseconds(15 + (index % 5) * 5);
                var watch = Stopwatch.StartNew();
                await wait.Await(delay, CancellationToken.None);
                watch.Stop();
                return watch.Elapsed.TotalMilliseconds - delay.TotalMilliseconds;
            });
        }

        var lateness = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

        var strandedBound = TimingEnvironment.IsCoarse ? Math.Max(250, 100 + TimingEnvironment.WakeSlackMs * 100) : 250;
        Assert.HasCount(count, lateness);
        Assert.IsTrue(lateness.All(value => value >= -1.5), $"a shared-scheduler wait fired early by {-lateness.Min():F2}ms");
        Assert.IsTrue(lateness.All(value => value < strandedBound), $"a shared-scheduler wait was stranded by {lateness.Max():F2}ms (bound {strandedBound:F0}ms)");
    }
}
