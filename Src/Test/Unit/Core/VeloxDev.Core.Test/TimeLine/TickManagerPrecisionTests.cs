using System.Diagnostics;
using VeloxDev.Core.Test.Timing;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

/// <summary>
/// Cadence precision of the channel loops. The assertions distinguish the high-resolution wait and the absolute
/// deadline grid from the old behaviour (Windows Sleep quantised 60 FPS to ~32 FPS; Unix timer queues jittered by
/// 4-7ms; FixedUpdate woke across two OS ticks).
/// </summary>
[TestClass]
[DoNotParallelize]
public class TickManagerPrecisionTests
{
    private readonly List<string> _channels = [];

    [TestCleanup]
    public async Task Cleanup()
    {
        foreach (var channel in _channels)
        {
            if (TickManager.IsRunning(channel)) await TickManager.StopAsync(channel);
        }
        _channels.Clear();
    }

    private string NewChannel(string suffix)
    {
        var channel = $"precision-{suffix}-{Guid.NewGuid():N}";
        _channels.Add(channel);
        return channel;
    }

    private sealed class Recorder(bool fixedUpdate) : ITickable
    {
        private readonly object _gate = new();
        private readonly List<long> _timestamps = [];

        public void InitializeTickable() { }
        public void CloseTickable() { }
        public void InvokeAwake() { }
        public void InvokeStart() { }

        public void InvokeUpdate(FrameEventArgs e)
        {
            if (!fixedUpdate) Record();
        }

        public void InvokeLateUpdate(FrameEventArgs e) { }

        public void InvokeFixedUpdate(FrameEventArgs e)
        {
            if (fixedUpdate) Record();
        }

        public void InvokeFixedBatch(FixedBatchEventArgs e)
        {
            if (fixedUpdate) Record();
        }

        private void Record()
        {
            var timestamp = Stopwatch.GetTimestamp();
            lock (_gate) _timestamps.Add(timestamp);
        }

        public long[] Snapshot()
        {
            lock (_gate) return [.. _timestamps];
        }
    }

    private static async Task<long[]> RunUpdateAsync(int targetFps, bool asyncLoop, int durationMs)
    {
        var channel = $"precision-update-{targetFps}-{asyncLoop}-{Guid.NewGuid():N}";
        TickManager.SetTargetFPS(targetFps, channel);
        if (asyncLoop) TickManager.SetUseAsyncLoop(true, channel);
        var recorder = new Recorder(fixedUpdate: false);
        TickManager.RegisterBehaviour(recorder, channel);
        TickManager.Start(channel);
        try
        {
            await Task.Delay(durationMs);
            return recorder.Snapshot();
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    private static async Task<long[]> RunFixedAsync(int stepMs, int durationMs)
    {
        var channel = $"precision-fixed-{stepMs}-{Guid.NewGuid():N}";
        TickManager.SetFixedUpdateInterval(stepMs, channel);
        var recorder = new Recorder(fixedUpdate: true);
        TickManager.RegisterBehaviour(recorder, channel);
        TickManager.Start(channel);
        try
        {
            await Task.Delay(durationMs);
            return recorder.Snapshot();
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    private static double ActualFps(long[] timestamps)
    {
        var spanMs = (timestamps[^1] - timestamps[0]) * 1000.0 / Stopwatch.Frequency;
        return (timestamps.Length - 1) * 1000.0 / spanMs;
    }

    private static void AssertUpdateCadence(long[] timestamps, int targetFps)
    {
        var diag = TimingDiagnostics.Describe();
        Console.WriteLine($"{diag} | sleepFloorMs={TimingEnvironment.SleepFloorMs:F2}");
        var target = 1000.0 / targetFps;
        var coarse = TimingEnvironment.IsCoarse;
        var slack = TimingEnvironment.WakeSlackMs;
        var minFrames = coarse ? (int)(2000.0 / (target + slack * 5)) : 90;
        var minFps = coarse ? 1000.0 / (target + slack * 5) : targetFps * 0.95;
        var fps = ActualFps(timestamps);
        var stats = TimingStats.FromTimestamps(timestamps, skipIntervals: 3);
        var p95Tolerance = OperatingSystem.IsWindows() ? 3.0 : 2.0;
        var p50Upper = target + (coarse ? 250d : 2.0);
        var p95Upper = target + (coarse ? 250d : p95Tolerance);
        Assert.IsGreaterThanOrEqualTo(minFrames, timestamps.Length, $"the channel must pump frames for the full window | {diag}");

        Assert.IsTrue(
            fps >= minFps && fps <= targetFps * 1.05,
            $"actual cadence should be near {targetFps} FPS, was {fps:F2} FPS (min {minFps:F2}) | {diag}");
        Assert.IsTrue(stats.P50 <= p50Upper, $"median interval should stay under {p50Upper:F2}ms, was {stats.P50:F2}ms | {diag}");
        Assert.IsTrue(
            stats.P95 <= p95Upper,
            $"p95 interval should stay under {p95Upper:F2}ms, was {stats.P95:F2}ms | {diag}");
    }

    [TestMethod]
    public async Task UpdateAt60Fps_HoldsCadenceAndBoundedJitter()
    {
        var timestamps = await RunUpdateAsync(60, asyncLoop: false, 2_000);

        AssertUpdateCadence(timestamps, 60);
    }

    [TestMethod]
    public async Task UpdateAt60FpsAsync_HoldsCadenceAndBoundedJitter()
    {
        var timestamps = await RunUpdateAsync(60, asyncLoop: true, 2_000);

        AssertUpdateCadence(timestamps, 60);
    }

    [TestMethod]
    public async Task UpdateAt30Fps_DoesNotQuantiseToTheSystemTimer()
    {
        var timestamps = await RunUpdateAsync(30, asyncLoop: false, 2_000);
        var diag = TimingDiagnostics.Describe();
        var target = 1000.0 / 30;
        var coarse = TimingEnvironment.IsCoarse;
        var slack = TimingEnvironment.WakeSlackMs;
        var minFrames = coarse ? (int)(2000.0 / (target + slack * 5)) : 45;
        var minFps = coarse ? 1000.0 / (target + slack * 5) : 30 * 0.95;
        Assert.IsGreaterThanOrEqualTo(minFrames, timestamps.Length, $"the channel must pump frames for the full window | {diag}");

        var fps = ActualFps(timestamps);
        var stats = TimingStats.FromTimestamps(timestamps, skipIntervals: 3);
        var p95Tolerance = OperatingSystem.IsWindows() ? 4.0 : 3.0;
        var p50Upper = target + (coarse ? 250d : 2.5);
        var p95Upper = target + (coarse ? 250d : p95Tolerance);

        Assert.IsTrue(fps >= minFps && fps <= 30 * 1.05, $"actual cadence should be near 30 FPS, was {fps:F2} FPS (min {minFps:F2}) | {diag}");
        Assert.IsTrue(stats.P50 <= p50Upper, $"median interval should stay under {p50Upper:F2}ms, was {stats.P50:F2}ms | {diag}");
        Assert.IsTrue(
            stats.P95 <= p95Upper,
            $"p95 interval should stay under {p95Upper:F2}ms, was {stats.P95:F2}ms | {diag}");
    }

    [TestMethod]
    public async Task FixedUpdateAt16ms_HasNoMultiTickWakeSpikes()
    {
        const double stepMs = 16;
        var timestamps = await RunFixedAsync((int)stepMs, 2_000);
        var diag = TimingDiagnostics.Describe();
        var coarse = TimingEnvironment.IsCoarse;
        var slack = TimingEnvironment.WakeSlackMs;
        var minFrames = coarse ? (int)(2000.0 / (stepMs + slack * 5)) : 90;
        Assert.IsGreaterThanOrEqualTo(minFrames, timestamps.Length, $"the fixed loop must push steps for the full window | {diag}");

        var rate = ActualFps(timestamps);
        var stats = TimingStats.FromTimestamps(timestamps, skipIntervals: 3);
        var p99Tolerance = OperatingSystem.IsWindows() ? 6.0 : 3.0;
        var p99Upper = stepMs + (coarse ? 250d : p99Tolerance);

        Assert.IsTrue(rate >= 58 && rate <= 67, $"fixed updates should run near {1000 / stepMs:F1}Hz, was {rate:F2}Hz | {diag}");
        Assert.IsTrue(
            stats.P99 <= p99Upper,
            $"p99 step interval should stay under {p99Upper:F1}ms, was {stats.P99:F2}ms | {diag}");
    }
}
