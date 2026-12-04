using System.Diagnostics;

namespace VeloxDev.Industrial.Tests.Support;

/// <summary>
/// The machine this run is measuring on: a calibration factor for time budgets and the core count for
/// parallelism budgets.
/// </summary>
/// <remarks>
/// Time thresholds written for one machine fail on another. The suite therefore calibrates a fixed CPU
/// workload once and scales every nominal budget by how much slower this machine is than the reference.
/// Allocation budgets are deliberately not scaled — bytes are bytes.
/// </remarks>
internal static class MachineProfile
{
    // 1M 次整数乘加，参考机约 10ms；慢机按实测毫秒数线性放大预算。
    private const int CalibrationIterations = 1_000_000;
    private const double ReferenceCalibrationMilliseconds = 10d;

    private static readonly Lazy<Profile> s_profile = new(Measure, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The calibrated profile for this process.</summary>
    public static Profile Current => s_profile.Value;

    /// <summary>A serial workload's wall-clock budget, scaled to this machine.</summary>
    /// <param name="nominalMilliseconds">The budget on the reference machine.</param>
    public static TimeSpan Budget(double nominalMilliseconds)
        => TimeSpan.FromMilliseconds(nominalMilliseconds * Current.SpeedFactor);

    /// <summary>
    /// A parallel workload's wall-clock budget. A workload that needs more workers than the machine has cores
    /// runs in waves, so the budget grows with <c>workers / ProcessorCount</c>.
    /// </summary>
    /// <param name="nominalMilliseconds">The budget on the reference machine (8 logical cores).</param>
    /// <param name="workers">How many independent pieces of work run at once.</param>
    public static TimeSpan ParallelBudget(double nominalMilliseconds, int workers)
    {
        var waves = Math.Max(1d, workers / (double)Math.Max(1, Current.ProcessorCount));
        return TimeSpan.FromMilliseconds(nominalMilliseconds * Current.SpeedFactor * waves);
    }

    private static Profile Measure()
    {
        // 预热：JIT 与首次分支预测的代价不算进校准。
        for (var index = 0; index < 3; index++) Work();

        var best = double.MaxValue;
        for (var index = 0; index < 5; index++)
        {
            var clock = Stopwatch.StartNew();
            Work();
            clock.Stop();
            best = Math.Min(best, clock.Elapsed.TotalMilliseconds);
        }

        // 下限 0.5：极快的机器也不把预算压到噪声里；上限 20：再慢的机器也应给出可诊断的失败而不是秒级阈值。
        var factor = Math.Clamp(best / ReferenceCalibrationMilliseconds, 0.5d, 20d);
        return new Profile(factor, Environment.ProcessorCount, best);
    }

    private static long Work()
    {
        long value = 0;
        for (var index = 0; index < CalibrationIterations; index++)
        {
            value = unchecked(value * 31 + index);
        }

        return value;
    }

    /// <summary>One calibrated machine reading.</summary>
    /// <param name="SpeedFactor">A nominal budget is multiplied by this.</param>
    /// <param name="ProcessorCount">Logical processors visible to the process.</param>
    /// <param name="CalibrationMilliseconds">How long the fixed workload took here.</param>
    internal sealed record Profile(double SpeedFactor, int ProcessorCount, double CalibrationMilliseconds)
    {
        /// <summary>A one-line description for failure messages and test output.</summary>
        public string Describe()
            => $"cores={ProcessorCount}, calibration={CalibrationMilliseconds:F2} ms/{CalibrationIterations:N0}, speed-factor={SpeedFactor:F2}";
    }
}
