using System.Diagnostics;

namespace VeloxDev.Core.Test.Timing;

// 测量宿主机的最小睡眠粒度：普通 Windows/Linux 上 Thread.Sleep(1) 约 1-2ms，虚拟化的 macOS runner
// 会到 6-8ms。精度测试在粗粒度宿主上改用由这个地板推导的宽容界，避免把环境限制误判成定时实现退步。
internal static class TimingEnvironment
{
    private static readonly Lazy<double> LazySleepFloorMs = new(
        MeasureSleepFloor,
        LazyThreadSafetyMode.ExecutionAndPublication);

    // Thread.Sleep(1) 的墙钟中位数，单位毫秒。
    internal static double SleepFloorMs => LazySleepFloorMs.Value;

    // 1ms 睡眠超出请求的部分。
    internal static double WakeSlackMs => Math.Max(0d, SleepFloorMs - 1d);

    // 粗粒度 Unix 宿主：Windows 的等待路径走高分辨率定时器，不靠 Sleep，保持严格界。
    // 虚拟化调度停顿不随地板缩放，精度测试的均值与分位上界按周期 + 250ms 留余量。
    internal static bool IsCoarse => !OperatingSystem.IsWindows() && WakeSlackMs > 1.5d;

    private static double MeasureSleepFloor()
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
        return samples[samples.Length / 2];
    }
}
