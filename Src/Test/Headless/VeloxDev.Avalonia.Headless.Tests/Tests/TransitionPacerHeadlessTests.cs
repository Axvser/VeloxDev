using System.Diagnostics;
using Avalonia.Headless;
using Avalonia.Threading;
using VeloxDev.Avalonia.Headless.Tests.Infrastructure;
using VeloxDev.TransitionSystem;
using VeloxDev.TransitionSystem.Abstractions;

namespace VeloxDev.Avalonia.Headless.Tests.Tests;

/// <summary>
/// Cadence of the Avalonia adapter's default pacer without a window: the shared high-resolution scheduler wakes,
/// the continuation is posted to the UI dispatcher and pumped with <see cref="Dispatcher.RunJobs"/>.
/// </summary>
[TestClass]
public sealed class TransitionPacerHeadlessTests
{
    private static HeadlessUnitTestSession _session = null!;

    [ClassInitialize]
    public static void ClassInitialize(TestContext _)
        => _session = HeadlessUnitTestSession.StartNew(typeof(TestApp));

    [ClassCleanup]
    public static void ClassCleanup() => _session.Dispose();

    private sealed class Target
    {
        public double Value { get; set; }
    }

    private static double Mean(List<double> values)
        => values.Count == 0 ? 0d : values.Sum() / values.Count;

    private static double Percentile(List<double> values, double percentile)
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
    public void AvaloniaPacer_At60Fps_HoldsCadenceAndBoundedJitter()
        => _session.Dispatch(() =>
        {
            var target = new Target();
            var effect = new TransitionEffect
            {
                Duration = TimeSpan.FromMilliseconds(1000),
                FPS = 60,
            };
            var timestamps = new List<long>();
            var completed = false;

            effect.Update += (_, _) => timestamps.Add(Stopwatch.GetTimestamp());
            effect.Completed += (_, _) => completed = true;

            try
            {
                Transition<Target>.Create()
                    .Property(t => t.Value, 100d)
                    .Effect(effect)
                    .Execute(target);

                var deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 5d);
                while (!completed && Stopwatch.GetTimestamp() < deadline)
                {
                    Dispatcher.UIThread.RunJobs();
                    // Windows 默认 15.6ms 定时器粒度会把 Sleep(1) 拉长，泵间隔过粗时 p95 越过 20ms；Sleep(0) 只让出时间片。
                    Thread.Sleep(0);
                }
            }
            finally
            {
                TransitionCore.Exit(target, IncludeMutual: true, IncludeNoMutual: true);
            }

            Assert.IsTrue(completed, "the 1s animation must complete");
            Assert.AreEqual(100d, target.Value, 0.001d);
            Assert.IsGreaterThanOrEqualTo(45, timestamps.Count, "the animation must draw frames for the full second");

            var intervals = new List<double>();
            for (var i = 3; i < timestamps.Count; i++)
            {
                intervals.Add((timestamps[i] - timestamps[i - 1]) * 1000.0 / Stopwatch.Frequency);
            }

            var mean = Mean(intervals);
            var p95 = Percentile(intervals, 0.95);
            Assert.IsTrue(mean >= 15.5 && mean <= 17.5, $"mean frame interval should be near 16.67ms, was {mean:F2}ms");
            Assert.IsTrue(p95 <= 20d, $"p95 frame interval should stay under 20ms, was {p95:F2}ms");
        }, CancellationToken.None).GetAwaiter().GetResult();
}
