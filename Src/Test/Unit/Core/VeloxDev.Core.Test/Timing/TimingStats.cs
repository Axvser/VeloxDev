using System.Diagnostics;

namespace VeloxDev.Core.Test.Timing;

// 墙钟采样统计：区间取中位数与 p95，均值用原始值；测试用统一口径比较精度，不各自重算分位数。
internal readonly struct TimingStats
{
    public readonly int Count;
    public readonly double Mean;
    public readonly double Sd;
    public readonly double Min;
    public readonly double P50;
    public readonly double P95;
    public readonly double P99;
    public readonly double Max;

    private TimingStats(int count, double mean, double sd, double min, double p50, double p95, double p99, double max)
    {
        Count = count;
        Mean = mean;
        Sd = sd;
        Min = min;
        P50 = p50;
        P95 = p95;
        P99 = p99;
        Max = max;
    }

    public static TimingStats FromTimestamps(IReadOnlyList<long> timestamps, int skipIntervals = 0)
    {
        var intervals = new List<double>(Math.Max(0, timestamps.Count - 1));
        for (var i = 1; i < timestamps.Count; i++)
        {
            intervals.Add((timestamps[i] - timestamps[i - 1]) * 1000.0 / Stopwatch.Frequency);
        }

        if (skipIntervals > 0 && intervals.Count > skipIntervals)
        {
            intervals = intervals.GetRange(skipIntervals, intervals.Count - skipIntervals);
        }

        return FromValues(intervals);
    }

    public static TimingStats FromValues(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return default;

        var sorted = values.OrderBy(v => v).ToArray();
        var mean = sorted.Average();
        var variance = sorted.Length > 1
            ? sorted.Sum(v => (v - mean) * (v - mean)) / (sorted.Length - 1)
            : 0d;

        return new TimingStats(
            sorted.Length,
            mean,
            Math.Sqrt(variance),
            sorted[0],
            Percentile(sorted, 0.50),
            Percentile(sorted, 0.95),
            Percentile(sorted, 0.99),
            sorted[^1]);
    }

    private static double Percentile(double[] sorted, double percentile)
    {
        var index = percentile * (sorted.Length - 1);
        var lower = (int)Math.Floor(index);
        var upper = (int)Math.Ceiling(index);
        if (lower == upper) return sorted[lower];
        var weight = index - lower;
        return sorted[lower] * (1d - weight) + sorted[upper] * weight;
    }
}
