using System.Diagnostics;
using System.Linq.Expressions;
using VeloxDev.Core.Test.Timing;
using VeloxDev.TransitionSystem;
using VeloxDev.TransitionSystem.Abstractions;
using VeloxDev.Threading;

namespace VeloxDev.Core.Test.TransitionSystem;

/// <summary>
/// Frame cadence of the default (thread-pool-backed) pacer. On Windows the old timer caused 60 FPS to land near
/// 38 FPS; on Unix it jittered by ~6ms at 60Hz and collapsed 120 FPS to ~112 FPS. These pin the shared scheduler
/// plus the absolute deadline grid.
/// </summary>
[TestClass]
[DoNotParallelize]
public class TransitionPrecisionTests
{
    private sealed class Target
    {
        public double Value { get; set; }
    }

    private sealed class ImmediateInspector : ImmediateHost
    {
    }

    private sealed class TestInterpolator : InterpolatorCore
    {
    }

    private sealed class TestInterpreter : TransitionInterpreterCore<TransitionEffectCore>
    {
    }

    private sealed class TestTransition : TransitionCore<
        Target, StateCore, TransitionEffectCore, TestInterpolator, ImmediateInspector, TestInterpreter, NonPriority>
    {
        public static TestTransition Create() => TransitionCore.Create<TestTransition>();

        public TestTransition Property<TValue>(Expression<Func<Target, TValue>> lambda, TValue value)
        {
            state.SetValue(lambda, value);
            return this;
        }

        public TestTransition Effect(TransitionEffectCore effect)
            => CoreEffect<TestTransition, TransitionEffectCore>(effect);
    }

    private static async Task<(Target Target, long[] Timestamps, double ElapsedMs)> RunAsync(int fps, int durationMs)
    {
        // Warm up JIT/types first so one-off startup costs do not land in the measured intervals.
        {
            var warmTarget = new Target();
            var warmEffect = new TransitionEffectCore { Duration = TimeSpan.FromMilliseconds(40), FPS = 60 };
            var warmDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            warmEffect.Completed += (_, _) => warmDone.TrySetResult(true);
            TestTransition.Create().Property(t => t.Value, 100d).Effect(warmEffect).Execute(warmTarget);
            await Task.WhenAny(warmDone.Task, Task.Delay(2000));
            TransitionCore.Exit(warmTarget, IncludeMutual: true, IncludeNoMutual: true);
        }

        var target = new Target();
        var effect = new TransitionEffectCore { Duration = TimeSpan.FromMilliseconds(durationMs), FPS = fps };
        var timestamps = new List<long>(fps * durationMs / 1000 + 8);
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        effect.Update += (_, _) => timestamps.Add(Stopwatch.GetTimestamp());
        effect.Completed += (_, _) => completed.TrySetResult(true);

        var watch = Stopwatch.StartNew();
        TestTransition.Create().Property(t => t.Value, 100d).Effect(effect).Execute(target);
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        watch.Stop();

        var result = (target, timestamps.ToArray(), watch.Elapsed.TotalMilliseconds);
        TransitionCore.Exit(target, IncludeMutual: true, IncludeNoMutual: true);
        return result;
    }

    private static double ActualFps(long[] timestamps)
    {
        var spanMs = (timestamps[^1] - timestamps[0]) * 1000.0 / Stopwatch.Frequency;
        return (timestamps.Length - 1) * 1000.0 / spanMs;
    }

    [TestMethod]
    public async Task DefaultPacer_At60Fps_HoldsCadenceAndBoundedJitter()
    {
        const int fps = 60;
        var (target, timestamps, elapsedMs) = await RunAsync(fps, 2_000);

        Assert.AreEqual(100d, target.Value, 0.001d, "the animation must land on its target");

        var targetInterval = 1000.0 / fps;
        var coarse = TimingEnvironment.IsCoarse;
        var slack = TimingEnvironment.WakeSlackMs;
        var minFrames = coarse ? (int)(2000.0 / (targetInterval + slack * 5)) : 90;
        var minFps = coarse ? 1000.0 / (targetInterval + slack * 5) : fps * 0.95;
        var actualFps = ActualFps(timestamps);
        var stats = TimingStats.FromTimestamps(timestamps, skipIntervals: 2);
        var p95Tolerance = OperatingSystem.IsWindows() ? 3.0 : 2.0;
        var p50Upper = targetInterval + (coarse ? slack * 5 : 2.0);
        var p95Upper = targetInterval + (coarse ? slack * 10 : p95Tolerance);
        var diag = TimingDiagnostics.Describe();
        Console.WriteLine($"{diag} | sleepFloorMs={TimingEnvironment.SleepFloorMs:F2}");
        Assert.IsGreaterThanOrEqualTo(minFrames, timestamps.Length, $"the animation must draw frames for the full window | {diag}");

        Assert.IsTrue(
            actualFps >= minFps && actualFps <= fps * 1.05,
            $"actual cadence should be near {fps} FPS, was {actualFps:F2} FPS (min {minFps:F2}) | {diag}");
        Assert.IsTrue(stats.P50 <= p50Upper, $"median interval was {stats.P50:F2}ms (upper {p50Upper:F2}ms) | {diag}");
        Assert.IsTrue(
            stats.P95 <= p95Upper,
            $"p95 interval should stay under {p95Upper:F2}ms, was {stats.P95:F2}ms | {diag}");
        Assert.IsTrue(elapsedMs <= 2000 + 150, $"2s animation took {elapsedMs:F1}ms | {diag}");
    }

    [TestMethod]
    public async Task DefaultPacer_At120Fps_DoesNotCollapseToTimerGranularity()
    {
        const int fps = 120;
        var (target, timestamps, _) = await RunAsync(fps, 2_000);

        Assert.AreEqual(100d, target.Value, 0.001d, "the animation must land on its target");

        var targetInterval = 1000.0 / fps;
        var coarse = TimingEnvironment.IsCoarse;
        var slack = TimingEnvironment.WakeSlackMs;
        var minFrames = coarse ? (int)(2000.0 / (targetInterval + slack * 5)) : 180;
        var minFps = coarse ? 1000.0 / (targetInterval + slack * 5) : fps * 0.95;
        var actualFps = ActualFps(timestamps);
        var stats = TimingStats.FromTimestamps(timestamps, skipIntervals: 2);
        var p95Tolerance = OperatingSystem.IsWindows() ? 3.5 : 2.5;
        var p95Upper = targetInterval + (coarse ? slack * 10 : p95Tolerance);
        var diag = TimingDiagnostics.Describe();
        Console.WriteLine($"{diag} | sleepFloorMs={TimingEnvironment.SleepFloorMs:F2}");
        Assert.IsGreaterThanOrEqualTo(minFrames, timestamps.Length, $"the animation must draw frames for the full window | {diag}");

        Assert.IsTrue(
            actualFps >= minFps,
            $"120 FPS must not collapse to the system timer floor, was {actualFps:F2} FPS (min {minFps:F2}) | {diag}");
        Assert.IsTrue(
            stats.P95 <= p95Upper,
            $"p95 interval should stay under {p95Upper:F2}ms, was {stats.P95:F2}ms | {diag}");
    }
}
