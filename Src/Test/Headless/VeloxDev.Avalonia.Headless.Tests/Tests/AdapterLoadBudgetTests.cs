using Avalonia.Headless;
using VeloxDev.AdapterTestKit;
using VeloxDev.Avalonia.Headless.Tests.Infrastructure;
using VeloxDev.Headless.Shared;

namespace VeloxDev.Avalonia.Headless.Tests.Tests;

/// <summary>
/// A production-shaped scroll over a 400-node surface stays inside an allocation budget and a
/// machine-calibrated wall-clock budget.
/// </summary>
[TestClass]
public sealed class AdapterLoadBudgetTests
{
    public TestContext TestContext { get; set; } = null!;

    private static HeadlessUnitTestSession _session = null!;

    [ClassInitialize]
    public static void ClassInitialize(TestContext _)
        => _session = HeadlessUnitTestSession.StartNew(typeof(TestApp));

    [ClassCleanup]
    public static void ClassCleanup() => _session.Dispose();

    [TestMethod]
    public void ScrollingA400NodeSurface_StaysWithinAllocationAndTimeBudgets()
        => _session.Dispatch(() =>
        {
            var graph = TestGraph.CreateLoad(400, 399);
            using var surface = new AvaloniaHeadlessSurface(graph);
            var step = 0;
            void Scroll() => surface.ScrollTo(step++ % 20 * 120d, step % 20 * 80d);

            var allocated = PerformanceBudget.MeasureAllocated(Scroll, 20);
            var elapsed = PerformanceBudget.MeasureMilliseconds(Scroll, 20);
            var measurement = $"allocated={allocated:N0} B; perScroll={allocated / 20:N0} B; 20 scrolls={elapsed:F0} ms";
            TestContext.WriteLine(measurement);
            Console.WriteLine(measurement);

            Assert.IsTrue(allocated / 20 < 2_000_000, $"20 scrolls allocated {allocated:N0} B");
            Assert.IsTrue(
                elapsed < PerformanceBudget.Time(5_000).TotalMilliseconds,
                $"20 scrolls took {elapsed:F0} ms; machine factor {PerformanceBudget.Time(1).TotalMilliseconds:F2}");
        }, CancellationToken.None).GetAwaiter().GetResult();
}
