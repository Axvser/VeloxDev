#if NET5_0_OR_GREATER
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VeloxDev.Timing;

// Unix 上 Thread.Sleep(TimeSpan) 的粒度是整毫秒；这里直接调 libc nanosleep 拿到纳秒级相对睡眠。
// P/Invoke 不可用时退回高分辨率可等待定时器，再不可用才退到整毫秒 Thread.Sleep；不使用自旋。
internal static class PreciseSleep
{
    private const int EINTR = 4;

    private static readonly bool IsWindows = OperatingSystem.IsWindows();
    private static int _nativeState; // 0 未探测，1 可用，-1 不可用
    private static string? _nativeFailure;

    internal static int NativeState => Volatile.Read(ref _nativeState);

    internal static string NativeFailure => Volatile.Read(ref _nativeFailure) ?? "none";

    // 浏览器与 Windows 不走 libc nanosleep；移动端 AOT 或静态链接下 DllImport 可能失败，由调用方回退。
    internal static bool CanUseNativeSleep(bool isWindows, bool isBrowser) => !isWindows && !isBrowser;

    internal static void Sleep(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return;

        if (CanUseNativeSleep(IsWindows, OperatingSystem.IsBrowser()) && PreciseNativeSleep(duration)) return;
        SleepFallback(duration);
    }

    private static bool PreciseNativeSleep(TimeSpan duration)
    {
        var state = Volatile.Read(ref _nativeState);
        if (state < 0) return false;

        try
        {
            var remaining = duration;
            while (remaining > TimeSpan.Zero)
            {
                var request = ToTimespec(remaining);
                var remainder = default(Timespec);
                var result = Nanosleep(ref request, ref remainder);
                if (result == 0)
                {
                    Volatile.Write(ref _nativeState, 1);
                    return true;
                }

                var error = Marshal.GetLastWin32Error();
                if (error != EINTR)
                {
                    Volatile.Write(ref _nativeFailure, $"nanosleep errno={error}");
                    Volatile.Write(ref _nativeState, -1);
                    return false;
                }

                remaining = FromTimespec(remainder);
            }

            Volatile.Write(ref _nativeState, 1);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Volatile.Write(ref _nativeFailure, $"{exception.GetType().Name}: {exception.Message}");
            Volatile.Write(ref _nativeState, -1);
            return false;
        }
    }

    [ThreadStatic]
    private static PreciseWaitableTimer? t_fallbackTimer;

    private static void SleepFallback(TimeSpan duration)
    {
        var timer = t_fallbackTimer;
        if (timer is null)
        {
            timer = PreciseWaitableTimer.TryCreate();
            if (timer is not null)
                t_fallbackTimer = timer;
        }

        if (timer is not null && timer.Arm(duration))
        {
            timer.WaitOne();
            return;
        }

        var milliseconds = (int)Math.Ceiling(duration.TotalMilliseconds);
        if (milliseconds < 1) milliseconds = 1;
        Thread.Sleep(milliseconds);
    }

    private static Timespec ToTimespec(TimeSpan duration)
    {
        var ticks = duration.Ticks;
        var seconds = ticks / TimeSpan.TicksPerSecond;
        var nanoseconds = (ticks % TimeSpan.TicksPerSecond) * 100L;
        return new Timespec { Seconds = (nint)seconds, Nanoseconds = (nint)nanoseconds };
    }

    private static TimeSpan FromTimespec(Timespec value)
    {
        var seconds = (long)value.Seconds;
        var nanoseconds = (long)value.Nanoseconds;
        return TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond + nanoseconds / 100L);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec
    {
        public nint Seconds;
        public nint Nanoseconds;
    }

    [DllImport("libc", EntryPoint = "nanosleep", SetLastError = true)]
    private static extern int Nanosleep(ref Timespec request, ref Timespec remaining);
}
#endif
