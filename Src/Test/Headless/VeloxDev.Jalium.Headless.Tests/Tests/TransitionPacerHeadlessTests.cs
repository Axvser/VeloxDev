using System.Diagnostics;
using Jalium.UI.Threading;
using VeloxDev.TransitionSystem;
using VeloxDev.TransitionSystem.Abstractions;

namespace VeloxDev.Jalium.Headless.Tests.Tests;

/// <summary>
/// Cadence of the Jalium adapter's default pacer without showing a window: the shared high-resolution scheduler
/// wakes, the continuation is posted at Render priority, and <see cref="Dispatcher.PushFrame"/> pumps it.
/// </summary>
[TestClass]
public sealed class TransitionPacerHeadlessTests
{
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
    public void JaliumPacer_At60Fps_HoldsCadenceAndBoundedJitter()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var target = new Target();
        var effect = new TransitionEffect
        {
            Duration = TimeSpan.FromMilliseconds(1000),
            FPS = 60,
        };
        var timestamps = new List<long>();
        var frame = new DispatcherFrame();
        var completed = false;

        effect.Update += (_, _) => timestamps.Add(Stopwatch.GetTimestamp());
        effect.Completed += (_, _) =>
        {
            completed = true;
            frame.Continue = false;
        };

        var timeout = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Send, (_, _) => frame.Continue = false, dispatcher);
        timeout.Start();
        try
        {
            Transition<Target>.Create()
                .Property(t => t.Value, 100d)
                .Effect(effect)
                .Execute(target);

            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timeout.Stop();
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
    }
}
