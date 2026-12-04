using VeloxDev.AdapterTestKit;
using VeloxDev.Headless.Shared;
using VeloxDev.Jalium.Headless.Tests.Infrastructure;

namespace VeloxDev.Jalium.Headless.Tests.Tests;

/// <summary>
/// A production-shaped scroll over a 400-node surface stays inside an allocation budget and a
/// machine-calibrated wall-clock budget.
/// </summary>
[STATestClass]
public sealed class AdapterLoadBudgetTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void ScrollingA400NodeSurface_StaysWithinAllocationAndTimeBudgets()
    {
        var graph = TestGraph.CreateLoad(400, 399);
        using var surface = new JaliumHeadlessSurface(graph);
        var step = 0;
        void Scroll() => surface.ScrollTo(step++ % 20 * 120d, step % 20 * 80d);

        var allocated = PerformanceBudget.MeasureAllocated(Scroll, 20);
        var elapsed = PerformanceBudget.MeasureMilliseconds(Scroll, 20);
        TestContext.WriteLine($"allocated={allocated:N0} B; perScroll={allocated / 20:N0} B; 20 scrolls={elapsed:F0} ms");

        Assert.IsTrue(allocated / 20 < 2_000_000, $"20 scrolls allocated {allocated:N0} B");
        Assert.IsTrue(
            elapsed < PerformanceBudget.Time(5_000).TotalMilliseconds,
            $"20 scrolls took {elapsed:F0} ms; machine factor {PerformanceBudget.Time(1).TotalMilliseconds:F2}");
    }
}
