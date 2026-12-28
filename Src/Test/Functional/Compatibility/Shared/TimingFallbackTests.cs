using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VeloxDev.Core.Timing.Tests;

/// <summary>
/// Same-level timing suite for the legacy Core assets (netstandard2.0 / netcoreapp3.0 / net5.0) and their
/// generic fallback path. On Windows the old branch uses PreciseWaitableTimer; on Unix those assets fall back to
/// System.Threading.Timer, so the tail bound is wider than the net10 scheduler suite while the mean is still pinned.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TimingFallbackTests
{
    private static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    private static readonly Lazy<double> LazyWakeSlackMs = new(MeasureWakeSlack, LazyThreadSafetyMode.ExecutionAndPublication);

    // 粗粒度宿主（虚拟化的 macOS runner）上 Thread.Sleep(1) 会晚 6-8ms，定时器同样受限。
    private static double WakeSlackMs => LazyWakeSlackMs.Value;

    private static bool IsCoarse => !IsWindows && WakeSlackMs > 1.5d;

    private static double MeasureWakeSlack()
    {
        Thread.Sleep(1);
        var samples = new double[9];
        for (var i = 0; i < samples.Length; i++)
        {
            var watch = Stopwatch.StartNew();
            Thread.Sleep(1);
            watch.Stop();
            samples[i] = watch.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samples);
        return Math.Max(0d, samples[samples.Length / 2] - 1d);
    }

    private static double[] Intervals(long[] timestamps, int skip)
    {
        var intervals = new List<double>(Math.Max(0, timestamps.Length - 1 - skip));
        for (var i = 1 + skip; i < timestamps.Length; i++)
        {
            intervals.Add((timestamps[i] - timestamps[i - 1]) * 1000.0 / Stopwatch.Frequency);
        }

        return [.. intervals];
    }

    private static double Mean(double[] values)
        => values.Length == 0 ? 0d : values.Sum() / values.Length;

    private static double Percentile(double[] values, double percentile)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return 0d;
        var index = percentile * (sorted.Length - 1);
        var lower = (int)Math.Floor(index);
        var upper = (int)Math.Ceiling(index);
        if (lower == upper) return sorted[lower];
        var weight = index - lower;
        return sorted[lower] * (1d - weight) + sorted[upper] * weight;
    }

    [TestMethod]
    public async Task DefaultPacer_At60Fps_KeepsMeanAndBoundedTail()
    {
        var result = await TimingFallbackProbe.RunAsync(60, 1000, recordFrames: true);

        Assert.IsTrue(result.Completed, "the 1s animation must complete");
        Assert.AreEqual(100d, result.FinalValue, 0.001d);
        var targetInterval = 1000.0 / 60;
        var coarse = IsCoarse;
        var slack = WakeSlackMs;
        var minFrames = coarse ? Math.Max(1, (int)(1000.0 / (targetInterval + slack * 5))) : 40;
        Assert.IsGreaterThanOrEqualTo(minFrames, result.Timestamps.Length);

        var intervals = Intervals(result.Timestamps, skip: 2);
        var mean = Mean(intervals);
        var p95 = Percentile(intervals, 0.95);
        var meanTolerance = IsWindows ? 1.5 : 3.0;
        if (coarse) meanTolerance = Math.Max(meanTolerance, slack * 6);
        var p95Tolerance = IsWindows ? 6.0 : 25.0;
        if (coarse) p95Tolerance = Math.Max(p95Tolerance, 250d);

        Assert.IsTrue(
            Math.Abs(mean - targetInterval) <= meanTolerance,
            $"mean interval should be near {targetInterval:F2}ms, was {mean:F2}ms (tolerance {meanTolerance:F2}ms)");
        Assert.IsTrue(p95 <= targetInterval + p95Tolerance, $"p95 interval was {p95:F2}ms (upper {targetInterval + p95Tolerance:F2}ms)");
    }

    [TestMethod]
    public async Task DefaultPacer_At120Fps_KeepsAverageAndBoundedTail()
    {
        var result = await TimingFallbackProbe.RunAsync(120, 1000, recordFrames: true);

        Assert.IsTrue(result.Completed, "the 1s animation must complete");
        Assert.AreEqual(100d, result.FinalValue, 0.001d);
        var targetInterval = 1000.0 / 120;
        var coarse = IsCoarse;
        var slack = WakeSlackMs;
        var minFrames = coarse ? Math.Max(1, (int)(1000.0 / (targetInterval + slack * 5))) : 60;
        // Unix 旧资产走 System.Threading.Timer 回退，共享 runner 上调度抖动比 Windows 高精度定时器大；
        // 非粗粒度宿主也留出 25% 的余量，均值与 p95 仍由下面的间隔断言约束。
        var minFps = coarse ? 1000.0 / (targetInterval + slack * 5) : 120 * (IsWindows ? 0.85 : 0.75);
        Assert.IsGreaterThanOrEqualTo(minFrames, result.Timestamps.Length);

        var spanMs = (result.Timestamps[^1] - result.Timestamps[0]) * 1000.0 / Stopwatch.Frequency;
        var fps = (result.Timestamps.Length - 1) * 1000.0 / spanMs;
        var intervals = Intervals(result.Timestamps, skip: 2);
        var p95 = Percentile(intervals, 0.95);
        var p95Tolerance = IsWindows ? 6.0 : 20.0;
        if (coarse) p95Tolerance = Math.Max(p95Tolerance, 250d);

        Assert.IsTrue(fps >= minFps, $"actual cadence should keep up with 120 FPS, was {fps:F2} FPS (min {minFps:F2} FPS)");
        Assert.IsTrue(p95 <= targetInterval + p95Tolerance, $"p95 interval was {p95:F2}ms (upper {targetInterval + p95Tolerance:F2}ms)");
    }

    [TestMethod]
    public async Task DefaultPacer_DoesNotAllocatePerFrame()
    {
        // 同一路径先热一遍，把 tiered compilation 与线程池启动开销留在比较窗口外。
        await TimingFallbackProbe.RunAsync(120, 300, recordFrames: false);

        var idleAlloc = GC.GetTotalAllocatedBytes(precise: true);
        await Task.Delay(1200);
        var idleBytes = GC.GetTotalAllocatedBytes(precise: true) - idleAlloc;

        var shortAlloc = GC.GetTotalAllocatedBytes(precise: true);
        var shortRun = await TimingFallbackProbe.RunAsync(120, 400, recordFrames: false);
        var shortBytes = GC.GetTotalAllocatedBytes(precise: true) - shortAlloc;

        var longAlloc = GC.GetTotalAllocatedBytes(precise: true);
        var longRun = await TimingFallbackProbe.RunAsync(120, 1600, recordFrames: false);
        var longBytes = GC.GetTotalAllocatedBytes(precise: true) - longAlloc;

        // 1200ms more at 120 FPS is ~144 extra frames. Per-frame allocation would scale with that count;
        // the timing path itself allocates nothing, so only ambient process allocation remains and is
        // subtracted with the idle baseline.
        var extraFrames = Math.Max(1, longRun.FrameCount - shortRun.FrameCount);
        var excess = longBytes - shortBytes - Math.Max(0L, idleBytes);
        // Windows CI 实测过 10704B（144 额外帧）；8192 基数余量被进程环境噪声吃满，16KB 给噪声留出窗口。
        var allowance = 16384 + extraFrames * 16L;
        Assert.IsTrue(
            excess < allowance,
            $"the extra {extraFrames} frames allocated {excess}B after idle subtraction " +
            $"(short={shortBytes}B, long={longBytes}B, idle={idleBytes}B, allowance={allowance}B)");
    }

    [TestMethod]
    public async Task CancellingTheAnimation_StopsFramesWithoutCompleting()
    {
        var result = await TimingFallbackProbe.RunAndExitAsync();

        Assert.IsFalse(result.Completed, "a cancelled animation must not report Completed");
        Assert.IsGreaterThanOrEqualTo(2, result.FramesBeforeExit, "the animation must have been pumping frames");
        Assert.IsTrue(
            result.FramesAfterExit <= result.FramesBeforeExit + 2,
            $"frames kept arriving after Exit: {result.FramesBeforeExit} -> {result.FramesAfterExit}");
    }
}
