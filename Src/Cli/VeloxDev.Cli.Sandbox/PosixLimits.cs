using System.Runtime.InteropServices;

namespace VeloxDev.Cli.Sandbox;

/// <summary>Applies rlimits inside a Unix worker before it loads task code.</summary>
public static class PosixLimits
{
    /// <summary>Applies the configured limits; failures are ignored because the parent still kills the tree.</summary>
    public static void Apply(ResourceLimits limits)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;

        var (asLimit, noFile) = OperatingSystem.IsMacOS()
            ? (5, 8)
            : (9, 7);

        if (OperatingSystem.IsLinux())
        {
            // 父进程死亡时由内核发送 SIGKILL；router 崩溃不会留下孤儿 worker。
            try { _ = prctl(PrSetPdeathsig, 9); } catch { /* not fatal */ }
        }

        if (limits.MemoryMb is { } memoryMb and > 0)
            TrySet(asLimit, (ulong)memoryMb * 1024 * 1024);

        if (limits.MaxOpenFiles is { } files and > 0)
            TrySet(noFile, (ulong)files);

        // RLIMIT_NPROC 是「每用户」而不是「每进程树」的；它会误伤同用户的其他进程。
        // 进程数上限由 Job Object / cgroup pids.max / Docker --pids-limit 负责。
    }

    private static void TrySet(int resource, ulong value)
    {
        try
        {
            var limit = new RLimit { Current = value, Max = value };
            _ = setrlimit(resource, ref limit);
        }
        catch
        {
            // 某些容器/内核不允许收紧 RLIMIT_AS；cgroup 与超时仍是主防线。
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RLimit
    {
        public ulong Current;
        public ulong Max;
    }

    private const int PrSetPdeathsig = 1;

    [DllImport("libc", SetLastError = true)]
    private static extern int setrlimit(int resource, ref RLimit limit);

    [DllImport("libc", SetLastError = true)]
    private static extern int prctl(int option, int arg2);
}
