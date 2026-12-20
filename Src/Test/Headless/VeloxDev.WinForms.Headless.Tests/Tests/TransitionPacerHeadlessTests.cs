using System.Diagnostics;
using System.Windows.Forms;
using VeloxDev.TransitionSystem;
using VeloxDev.TransitionSystem.Abstractions;

namespace VeloxDev.WinForms.Headless.Tests.Tests;

/// <summary>
/// Cadence of the WinForms adapter's default pacer without showing a window: the shared high-resolution scheduler
/// wakes, the continuation is posted to the control's thread with <see cref="Control.BeginInvoke(Delegate)"/>, and
/// <see cref="Application.DoEvents"/> pumps the posted message.
/// </summary>
[STATestClass]
public sealed class TransitionPacerHeadlessTests
{
    private sealed class Target : Control
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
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
    public void WinFormsPacer_At60Fps_HoldsCadenceAndBoundedJitter()
    {
        using var target = new Target();
        target.CreateControl();
        Assert.IsTrue(target.IsHandleCreated, "the headless target must own a window handle");

        var effect = new TransitionEffect
        {
            Duration = TimeSpan.FromMilliseconds(1000),
            FPS = 60,
        };
        var timestamps = new List<long>();
        var completed = false;
        var context = new ApplicationContext();

        effect.Update += (_, _) => timestamps.Add(Stopwatch.GetTimestamp());
        effect.Completed += (_, _) =>
        {
            completed = true;
            context.ExitThread();
        };
        var timeout = new System.Windows.Forms.Timer { Interval = 5000 };
        timeout.Tick += (_, _) => context.ExitThread();

        timeout.Start();
        try
        {
            Transition<Target>.Create()
                .Property(t => t.Value, 100d)
                .Effect(effect)
                .Execute(target);

            Application.Run(context);
        }
        finally
        {
            timeout.Stop();
            timeout.Dispose();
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
