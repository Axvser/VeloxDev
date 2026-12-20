using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.Timing;

// 计时精度测试失败时附在断言消息末尾：区分 OS/架构、调度器是否创建、PreciseSleep 走的是 libc 还是回退。
internal static class TimingDiagnostics
{
    internal static string Describe()
    {
        var builder = new StringBuilder();
        builder.Append("OS=").Append(RuntimeInformation.OSDescription)
            .Append(" osArch=").Append(RuntimeInformation.OSArchitecture)
            .Append(" procArch=").Append(RuntimeInformation.ProcessArchitecture)
            .Append(" fx=").Append(RuntimeInformation.FrameworkDescription)
            .Append(" windows=").Append(OperatingSystem.IsWindows())
            .Append(" macos=").Append(OperatingSystem.IsMacOS())
            .Append(" linux=").Append(OperatingSystem.IsLinux())
            .Append(" ios=").Append(OperatingSystem.IsIOS())
            .Append(" android=").Append(OperatingSystem.IsAndroid())
            .Append(" browser=").Append(OperatingSystem.IsBrowser())
            .Append(" stopwatchHz=").Append(Stopwatch.Frequency)
            .Append(" cpus=").Append(Environment.ProcessorCount)
            .Append(" timerCanCreate=").Append(PreciseWaitableTimer.CanCreate(OperatingSystem.IsWindows(), OperatingSystem.IsBrowser()))
            .Append(" scheduler=").Append(PreciseTimerScheduler.Instance is not null ? "available" : "null")
            .Append(" sleepNativeState=").Append(PreciseSleep.NativeState)
            .Append(" sleepNativeFailure=").Append(PreciseSleep.NativeFailure);
        return builder.ToString();
    }
}
