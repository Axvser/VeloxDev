using Bunit;
using VeloxDev.AdapterTestKit;
using VeloxDev.Headless.Shared;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.Razor.Headless.Tests.Tests;

/// <summary>
/// Rendering the grid decorator over a 400-node viewport stays inside an allocation and calibrated
/// wall-clock budget. This is the C# half of the Razor surface; JS layout is outside .NET.
/// </summary>
[TestClass]
public sealed class AdapterLoadBudgetTests
{
    public Microsoft.VisualStudio.TestTools.UnitTesting.TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void RenderingAGridOverA400NodeViewport_StaysWithinBudgets()
    {
        var graph = TestGraph.CreateLoad(400, 399);
        var viewport = new SurfaceViewport(graph.Tree, 0d, 0d, 800d, 600d, 0d, 0d);
        using var context = new BunitContext();

        void Render() => context.Render<WorkflowGridDecorator>(p => p
            .Add(x => x.Viewport, viewport)
            .Add(x => x.RulerThickness, 28d)
            .Add(x => x.Spacing, 40d));

        var allocated = PerformanceBudget.MeasureAllocated(Render, 5);
        var elapsed = PerformanceBudget.MeasureMilliseconds(Render, 5);
        TestContext.WriteLine($"allocated={allocated:N0} B; perRender={allocated / 5:N0} B; 5 renders={elapsed:F0} ms");

        Assert.IsTrue(allocated / 5 < 8_000_000, $"5 renders allocated {allocated:N0} B");
        Assert.IsTrue(
            elapsed < PerformanceBudget.Time(5_000).TotalMilliseconds,
            $"5 renders took {elapsed:F0} ms; machine factor {PerformanceBudget.Time(1).TotalMilliseconds:F2}");
    }
}
