using System.Diagnostics;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

[TestClass]
[DoNotParallelize]
public class TickManagerStatisticsTests
{
    [TestMethod]
    public async Task StatisticsReportFramesIntervalsAndFps()
    {
        var channel = $"stats-session-{Guid.NewGuid():N}";
        TickManager.SetTargetFPS(60, channel);
        var probe = new TickProbe();
        TickManager.RegisterBehaviour(probe, channel);

        TickChannelStatistics? snapshot = null;
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(
                await WaitUntilAsync(
                    () => TickManager.TotalFrames(channel) >= 25 && TickManager.CurrentFPS(channel) > 0,
                    4_000),
                "the channel must produce frames and update its FPS reading");
            snapshot = TickManager.GetStatistics(channel);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
        }

        Assert.IsNotNull(snapshot);
        Assert.AreEqual(60, snapshot.TargetFPS);
        Assert.IsGreaterThanOrEqualTo(25L, snapshot.TotalFrames);
        Assert.IsTrue(snapshot.CurrentFPS > 0 && snapshot.CurrentFPS <= 1000, $"unexpected FPS: {snapshot.CurrentFPS}");
        Assert.AreEqual(0d, snapshot.FrameBudgetMilliseconds);
        Assert.AreEqual(0L, snapshot.LongFrameCount);
        Assert.AreEqual(0L, snapshot.FixedSkippedSteps);
        Assert.IsGreaterThanOrEqualTo(0L, snapshot.FixedPendingSteps);

        Assert.IsGreaterThan(0d, snapshot.AverageFrameMilliseconds);
        Assert.IsGreaterThan(0d, snapshot.P50FrameMilliseconds);
        Assert.IsGreaterThanOrEqualTo(snapshot.P50FrameMilliseconds, snapshot.P95FrameMilliseconds);
        Assert.IsGreaterThanOrEqualTo(snapshot.P95FrameMilliseconds, snapshot.P99FrameMilliseconds);
        Assert.IsGreaterThanOrEqualTo(snapshot.P99FrameMilliseconds, snapshot.MaxFrameMilliseconds);
        Assert.IsGreaterThanOrEqualTo(snapshot.AverageFrameMilliseconds, snapshot.MaxFrameMilliseconds);
        Assert.IsLessThanOrEqualTo(5_000d, snapshot.MaxFrameMilliseconds, "frame intervals must stay within sane bounds");
    }

    [TestMethod]
    public async Task FrameBudgetCountsLongFramesAndDisablingStopsCounting()
    {
        var channel = $"stats-budget-{Guid.NewGuid():N}";
        TickManager.SetFrameBudget(TimeSpan.FromHours(1), channel);
        var probe = new TickProbe();
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => TickManager.TotalFrames(channel) >= 8, 4_000));
            var relaxed = TickManager.GetStatistics(channel);
            Assert.IsNotNull(relaxed);
            Assert.AreEqual(0L, relaxed.LongFrameCount, "frames well inside a one-hour budget must not be counted as long");
            Assert.IsTrue(
                Math.Abs(relaxed.FrameBudgetMilliseconds - TimeSpan.FromHours(1).TotalMilliseconds) < 1d,
                $"budget should round-trip: {relaxed.FrameBudgetMilliseconds}ms");

            TickManager.SetFrameBudget(TimeSpan.FromMilliseconds(1), channel);
            Assert.IsTrue(
                await WaitUntilAsync(
                    () => (TickManager.GetStatistics(channel)?.LongFrameCount ?? 0) >= 3,
                    4_000),
                "frames whose interval exceeds a 1 ms budget must increment LongFrameCount");
            var over = TickManager.GetStatistics(channel);
            Assert.IsNotNull(over);
            Assert.IsTrue(Math.Abs(over.FrameBudgetMilliseconds - 1d) < 0.1d, $"budget should apply: {over.FrameBudgetMilliseconds}ms");

            TickManager.SetFrameBudget(TimeSpan.Zero, channel);
            Assert.IsTrue(
                await WaitUntilAsync(
                    () => TickManager.GetStatistics(channel)?.FrameBudgetMilliseconds == 0d,
                    3_000),
                "a zero budget must be applied to the pump");
            var disabledAt = TickManager.GetStatistics(channel);
            Assert.IsNotNull(disabledAt);
            var longFramesWhenDisabled = disabledAt.LongFrameCount;
            var framesWhenDisabled = disabledAt.TotalFrames;
            Assert.IsTrue(
                await WaitUntilAsync(() => TickManager.TotalFrames(channel) >= framesWhenDisabled + 4, 3_000),
                "frames must keep being produced after disabling the budget");
            var disabled = TickManager.GetStatistics(channel);
            Assert.IsNotNull(disabled);
            Assert.AreEqual(0d, disabled.FrameBudgetMilliseconds);
            Assert.AreEqual(longFramesWhenDisabled, disabled.LongFrameCount, "a disabled budget must stop counting long frames");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
        }
    }

    [TestMethod]
    public async Task FixedPendingAndSkippedStepsAreVisibleInStatistics()
    {
        const int stepMs = 10;
        const int maxStepsPerCall = 1;

        var channel = $"stats-fixed-{Guid.NewGuid():N}";
        var probe = new TickProbe();
        var driver = new FakeFrameDriver();
        TickManager.SetFixedUpdateInterval(stepMs, channel);
        TickManager.SetFixedUpdateMaxSteps(maxStepsPerCall, channel);
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.SetFrameDriver(driver, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(await WaitUntilAsync(() => driver.IsAttached, 3_000), "the host driver must attach on Start");

            // 宿主帧驱动不替我们睡：真实时间过去后手动触发一次，欠账超过单次上限而未被丢弃。
            Thread.Sleep(105);
            Assert.IsTrue(driver.Fire());
            var withDebt = TickManager.GetStatistics(channel);
            Assert.IsNotNull(withDebt);
            Assert.IsGreaterThanOrEqualTo(5L, withDebt.FixedPendingSteps, "owed steps must be published as pending");
            Assert.AreEqual(0L, withDebt.FixedSkippedSteps, "nothing has been skipped yet");

            TickManager.SkipFixedSteps(1_000, channel);
            Assert.IsTrue(driver.Fire());
            var afterSkip = TickManager.GetStatistics(channel);
            Assert.IsNotNull(afterSkip);
            Assert.AreEqual(0L, afterSkip.FixedPendingSteps, "the skip request must clear the remaining debt");
            Assert.IsGreaterThanOrEqualTo(4L, afterSkip.FixedSkippedSteps, "skipped steps must be published");
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
            TickManager.RemoveChannel(channel);
        }
    }

    [TestMethod]
    public void GetStatisticsDoesNotCreateAbsentChannel()
    {
        var absent = $"stats-absent-{Guid.NewGuid():N}";
        Assert.IsFalse(TickManager.ChannelNames.Contains(absent));
        Assert.IsNull(TickManager.GetStatistics(absent));
        Assert.IsFalse(TickManager.ChannelNames.Contains(absent), "querying statistics must not create the channel");
    }

    [TestMethod]
    public async Task StatisticsResetOnStopAndRestartKeepsConfiguration()
    {
        var channel = $"stats-reset-{Guid.NewGuid():N}";
        TickManager.SetTargetFPS(30, channel);
        TickManager.SetFrameBudget(TimeSpan.FromHours(1), channel);
        var probe = new TickProbe();
        TickManager.RegisterBehaviour(probe, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(
                await WaitUntilAsync(
                    () => TickManager.TargetFPS(channel) == 30 &&
                          (TickManager.GetStatistics(channel)?.FrameBudgetMilliseconds ?? 0) > 3_000_000d &&
                          TickManager.TotalFrames(channel) >= 10,
                    4_000),
                "configuration and frames must be applied before stopping");

            Assert.IsTrue(await TickManager.TryStopAsync(channel));
            var stopped = TickManager.GetStatistics(channel);
            Assert.IsNotNull(stopped);
            Assert.AreEqual(0L, stopped.TotalFrames);
            Assert.AreEqual(0, stopped.CurrentFPS);
            Assert.AreEqual(0d, stopped.AverageFrameMilliseconds);
            Assert.AreEqual(0d, stopped.P50FrameMilliseconds);
            Assert.AreEqual(0d, stopped.P95FrameMilliseconds);
            Assert.AreEqual(0d, stopped.P99FrameMilliseconds);
            Assert.AreEqual(0d, stopped.MaxFrameMilliseconds);
            Assert.AreEqual(0L, stopped.LongFrameCount);
            Assert.AreEqual(0L, stopped.FixedPendingSteps);
            Assert.AreEqual(0L, stopped.FixedSkippedSteps);
            Assert.AreEqual(30, stopped.TargetFPS, "target FPS survives a stop");
            Assert.IsTrue(
                Math.Abs(stopped.FrameBudgetMilliseconds - TimeSpan.FromHours(1).TotalMilliseconds) < 1d,
                "frame budget survives a stop");

            await TickManager.RestartAsync(channel);
            Assert.IsTrue(
                await WaitUntilAsync(() => TickManager.TotalFrames(channel) >= 8, 4_000),
                "restarting must produce frames again");
            var restarted = TickManager.GetStatistics(channel);
            Assert.IsNotNull(restarted);
            Assert.IsGreaterThanOrEqualTo(8L, restarted.TotalFrames);
            Assert.AreEqual(30, restarted.TargetFPS);
            Assert.IsGreaterThan(0d, restarted.AverageFrameMilliseconds);
            Assert.IsGreaterThanOrEqualTo(restarted.P50FrameMilliseconds, restarted.P95FrameMilliseconds);
            Assert.IsGreaterThanOrEqualTo(restarted.P95FrameMilliseconds, restarted.P99FrameMilliseconds);
            Assert.IsGreaterThanOrEqualTo(restarted.P99FrameMilliseconds, restarted.MaxFrameMilliseconds);
        }
        finally
        {
            await TickManager.TryStopAsync(channel);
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
