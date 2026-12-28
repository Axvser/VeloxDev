using System.Diagnostics;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.Pipeline.Benchmarks;

/// <summary>Builds the measured scenarios and normalizes their time, allocation and GC counts.</summary>
internal static class PipelineBenchmark
{
    private static readonly double NanosecondsPerTick = 1_000_000_000d / Stopwatch.Frequency;
    private static object? Sink;

    internal static IReadOnlyList<PipelineScenario> Scenarios { get; } = BuildScenarios();

    internal static ScenarioResult Measure(PipelineScenario scenario, int warmups, int iterations)
    {
        var operations = scenario.OperationsPerIteration;
        for (var warmup = 0; warmup < warmups; warmup++)
        {
            scenario.Reset();
            for (var index = 0; index < operations; index++)
            {
                scenario.Step(index);
            }
        }

        long allocated = 0;
        double elapsedTicks = 0;
        long totalOperations = 0;
        long gen0 = 0;
        long gen1 = 0;
        long gen2 = 0;
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            scenario.Reset();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            var gen0Before = GC.CollectionCount(0);
            var gen1Before = GC.CollectionCount(1);
            var gen2Before = GC.CollectionCount(2);
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            for (var index = 0; index < operations; index++)
            {
                scenario.Step(index);
            }

            var finished = Stopwatch.GetTimestamp();
            allocated += GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            elapsedTicks += finished - started;
            totalOperations += operations;
            gen0 += GC.CollectionCount(0) - gen0Before;
            gen1 += GC.CollectionCount(1) - gen1Before;
            gen2 += GC.CollectionCount(2) - gen2Before;
        }

        return new ScenarioResult(
            scenario.Name,
            scenario.Description,
            operations,
            iterations,
            (elapsedTicks * NanosecondsPerTick) / totalOperations,
            (double)allocated / totalOperations,
            1000d * gen0 / totalOperations,
            1000d * gen1 / totalOperations,
            1000d * gen2 / totalOperations,
            elapsedTicks * 1000d / Stopwatch.Frequency);
    }

    private static PipelineScenario[] BuildScenarios()
    {
        var list = new List<PipelineScenario>();

        var virtualizationTree = PipelineFixtures.CreateVirtualizationTree();
        var viewport = new Viewport(600d, 400d, 1200d, 800d);

        list.Add(new PipelineScenario(
            "Virtualize.Steady",
            "Virtualize a fixed 1200x800 viewport over a 2400-node / 4680-link grid",
            120,
            () =>
            {
                virtualizationTree.ClearVirtualizePrefetch(viewport);
                virtualizationTree.Virtualize(viewport);
            },
            _ => virtualizationTree.Virtualize(viewport)));

        list.Add(new PipelineScenario(
            "Virtualize.Pan",
            "Pan the viewport across the same grid without a prefetch target",
            120,
            () =>
            {
                virtualizationTree.ClearVirtualizePrefetch(viewport);
                virtualizationTree.Virtualize(viewport);
            },
            index =>
            {
                var offset = (index * 16d) % 3200d;
                virtualizationTree.Virtualize(new Viewport(600d + offset, 400d + (offset * 0.4d), 1200d, 800d));
            }));

        list.Add(new PipelineScenario(
            "Virtualize.PanPrefetch",
            "Pan with a directional prefetch target and run the merged visible query",
            120,
            () =>
            {
                virtualizationTree.ClearVirtualizePrefetch(viewport);
                virtualizationTree.Virtualize(viewport);
            },
            index =>
            {
                var offset = (index * 16d) % 3200d;
                var current = new Viewport(600d + offset, 400d + (offset * 0.4d), 1200d, 800d);
                virtualizationTree.SetVirtualizePrefetchTarget(new Viewport(current.Horizontal + 600d, current.Vertical + 240d, 1200d, 800d));
                virtualizationTree.Virtualize(current);
            }));

        list.Add(new PipelineScenario(
            "Virtualize.MinimapRequest",
            "Request a minimap landing viewport (synchronous prefetch pass) while the base viewport stays fixed",
            80,
            () =>
            {
                virtualizationTree.ClearVirtualizePrefetch(viewport);
                virtualizationTree.Virtualize(viewport);
            },
            index =>
            {
                var target = new Viewport(1200d + (index * 80d), 800d + (index * 40d), 1200d, 800d);
                virtualizationTree.RequestVirtualizePrefetch(viewport, target);
            }));
        var geometryTree = PipelineFixtures.CreateGeometryTree(out var geometryLinks, out var geometryNodes);
        list.Add(new PipelineScenario(
            "Frame.BuildNodes",
            "Build node geometry for 65 nodes",
            10,
            static () => { },
            _ =>
            {
                var built = WorkflowSurfaceFrameBuilder.BuildNodes(
                    geometryNodes,
                    static node => ((NodeDefaultViewModel)node).RuntimeId,
                    static _ => 260d);
                Sink = built;
            }));

        list.Add(new PipelineScenario(
            "Frame.BuildLinks",
            "Build geometry plus cubic/polyline SVG paths for 64 links",
            200,
            static () => { },
            _ =>
            {
                var built = WorkflowSurfaceFrameBuilder.BuildLinks(
                    geometryLinks,
                    static link => ((LinkDefaultViewModel)link).RuntimeId);
                Sink = built;
            }));

        var singleLink = geometryLinks[0];
        var singleNode = geometryNodes[0];
        list.Add(new PipelineScenario(
            "Frame.BuildLink",
            "Build one link geometry with both SVG path strings",
            40,
            static () => { },
            _ =>
            {
                var built = WorkflowSurfaceFrameBuilder.BuildLink(singleLink, "link-0");
                Sink = built;
            }));

        list.Add(new PipelineScenario(
            "Formatter.CubicPath",
            "Format one 4-point cubic SVG path",
            200,
            static () => { },
            _ =>
            {
                Sink = WorkflowLinkPathFormatter.CubicPath(0d, 0d, 100d, 20d, 200d, 80d, 300d, 100d);
            }));

        list.Add(new PipelineScenario(
            "Formatter.PolylinePath",
            "Sample and format one 128-point polyline SVG path",
            8,
            static () => { },
            _ =>
            {
                Sink = WorkflowLinkPathFormatter.PolylinePath(
                    0d, 0d, 100d, 20d, 200d, 80d, 300d, 100d, LinkCurve.DefaultSampleCount);
            }));

        list.Add(new PipelineScenario(
            "Curve.BuildCubic",
            "Sample a cubic link curve into the LinkCurve object",
            20,
            static () => { },
            _ =>
            {
                Sink = LinkCurve.BuildCubic(0d, 0d, 300d, 100d, 40d);
            }));

        var hitTree = PipelineFixtures.CreateHitTestTree(120, out _);
        list.Add(new PipelineScenario(
            "LinkHitTest.Visible",
            "Hit-test 120 published visible links at alternating hit and miss points",
            300,
            static () => { },
            index =>
            {
                var row = (index % 120);
                var hit = (index & 1) == 0;
                var x = hit ? 190d : 90d;
                var y = (row * 30d) + (hit ? 11d : 25d);
                Sink = hitTree.HitTestVisibleLinks(x, y, LinkHitTestEx.DefaultHitRadius);
            }));
        var wasmFixture = new WasmPipelineFixture(32);
        list.AddRange(wasmFixture.CreateScenarios("Wasm32", 32));

        var scrollHost = new BenchmarkScrollHost();
        scrollHost.Reset();
        var scroller = new SurfaceScrollerCore(scrollHost);
        list.Add(new PipelineScenario(
            "Surface.ScrollerWheel",
            "Convert one wheel notch into a clamped scroll offset on a fake host",
            200,
            () => scrollHost.Reset(),
            _ => scroller.ScrollBy(0d, -SurfaceScrollerCore.DefaultWheelDelta)));

        return list.ToArray();
    }
}
