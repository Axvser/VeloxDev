using System;
using System.Diagnostics;

namespace VeloxDev.Headless.Shared;

/// <summary>
/// A machine-calibrated wall-clock budget and a process-level allocation measurement for the adapter
/// load tests. Nominal times are for a reference machine; <see cref="Time"/> scales them to this one.
/// </summary>
internal static class PerformanceBudget
{
    private const int CalibrationIterations = 1_000_000;
    private const double ReferenceMilliseconds = 10d;

    private static readonly Lazy<double> Factor = new(Measure, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public static TimeSpan Time(double nominalMilliseconds)
        => TimeSpan.FromMilliseconds(nominalMilliseconds * Factor.Value);

    public static long MeasureAllocated(Action action, int iterations, int warmup = 3)
    {
        for (var index = 0; index < warmup; index++) action();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var before = GC.GetTotalAllocatedBytes(precise: true);
        for (var index = 0; index < iterations; index++) action();
        return GC.GetTotalAllocatedBytes(precise: true) - before;
    }

    public static double MeasureMilliseconds(Action action, int iterations, int warmup = 3)
    {
        for (var index = 0; index < warmup; index++) action();

        var clock = Stopwatch.StartNew();
        for (var index = 0; index < iterations; index++) action();
        clock.Stop();
        return clock.Elapsed.TotalMilliseconds;
    }

    private static double Measure()
    {
        for (var index = 0; index < 3; index++) Work();

        var best = double.MaxValue;
        for (var index = 0; index < 5; index++)
        {
            var clock = Stopwatch.StartNew();
            Work();
            clock.Stop();
            best = Math.Min(best, clock.Elapsed.TotalMilliseconds);
        }

        return Math.Clamp(best / ReferenceMilliseconds, 0.5d, 20d);
    }

    private static void Work()
    {
        long value = 0;
        for (var index = 0; index < CalibrationIterations; index++) value = unchecked(value * 31 + index);
        _ = value;
    }
}
