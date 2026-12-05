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
        if (maxMemoryMb is not { } megabytes) return;
        startInfo.Environment["DOTNET_GCHeapHardLimit"] =
            ((long)megabytes * 1024 * 1024).ToString("X", CultureInfo.InvariantCulture);
    }
}
