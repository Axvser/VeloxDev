using System.Diagnostics;
using System.Globalization;

namespace VeloxDev.Cli;

/// <summary>Overrides applied to every child worker process.</summary>
internal static class WorkerEnvironment
{
    /// <summary>
    /// Applies <c>--worker-max-memory-mb</c> as <c>DOTNET_GCHeapHardLimit</c>, which the runtime reads as a
    /// hexadecimal byte count. The limit applies to the worker's GC heap, not to native allocations.
    /// </summary>
    public static void Apply(ProcessStartInfo startInfo, int? maxMemoryMb)
    {
        // 第二道保险：即使命令行漏了 --no-config，worker 也不会发现自己的配置。
        startInfo.Environment[CliConfigLoader.WorkerEnvironmentVariable] = "1";
        // 信任开关同样不跨进程传播：父进程的信任不能替 worker 打开任何东西。
        startInfo.Environment[CliConfigLoader.TrustProjectConfigEnvironmentVariable] = "0";

        if (maxMemoryMb is not { } megabytes) return;
        startInfo.Environment["DOTNET_GCHeapHardLimit"] =
            ((long)megabytes * 1024 * 1024).ToString("X", CultureInfo.InvariantCulture);
    }
}
