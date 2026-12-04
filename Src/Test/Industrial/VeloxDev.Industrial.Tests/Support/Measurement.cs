using System.Diagnostics;

namespace VeloxDev.Industrial.Tests.Support;

/// <summary>
/// One measured workload: wall time, allocated bytes and Gen2 collections.
/// </summary>
/// <param name="Elapsed">Wall-clock time.</param>
/// <param name="AllocatedBytes">Bytes allocated by the process during the window.</param>
/// <param name="Gen2Collections">Gen2 collections that happened during the window.</param>
internal readonly record struct Measurement(TimeSpan Elapsed, long AllocatedBytes, int Gen2Collections)
{
    /// <summary>Allocated bytes per unit of work.</summary>
    public double BytesPer(long units) => units <= 0 ? 0d : AllocatedBytes / (double)units;

    /// <summary>A one-line description for test output and failure messages.</summary>
    public string Describe(long units = 1)
        => $"elapsed={Elapsed.TotalMilliseconds:F1} ms, allocated={AllocatedBytes / 1024d / 1024d:F2} MB " +
           $"({BytesPer(units):F0} B/unit), gen2={Gen2Collections}";
}

/// <summary>Measurement helpers for the serial industrial suite.</summary>
internal static class Measure
{
    /// <summary>
    /// Runs one asynchronous workload after a full collection and reports time, allocation and Gen2.
    /// </summary>
    /// <param name="body">The workload. It runs alone: the assembly is not parallelized.</param>
    public static async Task<Measurement> RunAsync(Func<Task> body)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var gen2Before = GC.CollectionCount(2);
        var clock = Stopwatch.StartNew();

        await body().ConfigureAwait(false);

        clock.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        return new Measurement(clock.Elapsed, allocated, GC.CollectionCount(2) - gen2Before);
    }

    /// <summary>
    /// Runs a synchronous workload after a full collection and reports time, allocation and Gen2.
    /// </summary>
    /// <param name="body">The workload. It runs alone: the assembly is not parallelized.</param>
    public static Measurement Run(Action body)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var gen2Before = GC.CollectionCount(2);
        var clock = Stopwatch.StartNew();

        body();

        clock.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        return new Measurement(clock.Elapsed, allocated, GC.CollectionCount(2) - gen2Before);
    }
}
