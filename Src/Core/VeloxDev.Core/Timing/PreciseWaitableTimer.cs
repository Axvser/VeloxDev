using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace VeloxDev.Timing;

// Windows 10 1803+ 的高分辨率可等待定时器：不抬高系统全局时钟粒度，唤醒精度也不受默认 ~15.6ms tick 约束。
// 其它平台与旧系统上 TryCreate 返回 null，调用方回退到 Thread.Sleep / System.Threading.Timer；旧 Windows 上警告一次。
internal sealed class PreciseWaitableTimer : WaitHandle
{
    private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
    private const uint TIMER_ALL_ACCESS = 0x001F0003;

    private static int _warnedUnavailable;

    private PreciseWaitableTimer(IntPtr handle)
    {
        SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: true);
    }

    internal static PreciseWaitableTimer? TryCreate()
    {
#if NET5_0_OR_GREATER
        if (!CanCreate(OperatingSystem.IsWindows(), OperatingSystem.IsBrowser())) return null;
#else
        if (!CanCreate(Environment.OSVersion.Platform == PlatformID.Win32NT, isBrowser: false)) return null;
#endif

        var handle = CreateWaitableTimerExW(
            IntPtr.Zero,
            IntPtr.Zero,
            CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
            TIMER_ALL_ACCESS);
        if (handle == IntPtr.Zero)
        {
            WarnUnavailable(Marshal.GetLastWin32Error());
            return null;
        }

        return new PreciseWaitableTimer(handle);
    }

    // 旧 Windows 不支持高分辨率可等待定时器时只提醒一次；绝不调用 timeBeginPeriod 抬高全局时钟粒度。
    private static void WarnUnavailable(int error)
    {
        if (Interlocked.Exchange(ref _warnedUnavailable, 1) != 0) return;

        var message = UnavailableWarning(error);
        Debug.WriteLine(message);
        Console.Error.WriteLine(message);
    }

    internal static string UnavailableWarning(int error) =>
        "[VeloxDev.Timing] Warning: high-resolution wake-up requires Windows 10 version 1803 (build 17134) or later. " +
        "Frame loop precision provided by VeloxDev on this machine is insufficient " +
        $"(CreateWaitableTimerExW failed, Win32 error {error}). " +
        "If you need better precision, use timeBeginPeriod(1) from winmm.dll to change the system timer resolution yourself. " +
        "VeloxDev will never perform this action at any time for safety reasons.";

    // 只有 Windows 且不是浏览器 WASM 才尝试建内核可等待定时器；移动端与 Unix 一律返回 null。
    internal static bool CanCreate(bool isWindows, bool isBrowser) => isWindows && !isBrowser;

    // 从调用时刻起等待 duration；成功返回 true，调用方随后 WaitOne。
    internal bool Arm(TimeSpan duration)
    {
        if (SafeWaitHandle.IsClosed) return false;

        var ticks = duration.Ticks;
        if (ticks <= 0) ticks = 1;
        var due = -ticks;
        return SetWaitableTimer(
            SafeWaitHandle.DangerousGetHandle(),
            ref due,
            0,
            IntPtr.Zero,
            IntPtr.Zero,
            false);
    }

    // 取消尚未到期的定时；已释放时静默返回，线程池回调可能与 Dispose 竞争。
    internal void Cancel()
    {
        if (SafeWaitHandle.IsClosed) return;
        CancelWaitableTimer(SafeWaitHandle.DangerousGetHandle());
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerExW(
        IntPtr lpTimerAttributes,
        IntPtr lpTimerName,
        uint dwFlags,
        uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(
        IntPtr hTimer,
        ref long lpDueTime,
        int lPeriod,
        IntPtr pfnCompletionRoutine,
        IntPtr lpArgToCompletionRoutine,
        [MarshalAs(UnmanagedType.Bool)] bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelWaitableTimer(IntPtr hTimer);
}
