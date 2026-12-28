using VeloxDev.WebAssembly;

namespace VeloxDev.Core.Pipeline.Benchmarks;

/// <summary>Builds the browser backend scenarios around an in-process WebSurfaceSession.</summary>
internal sealed class WasmPipelineFixture
{
    private readonly WebSurfaceSyncRequest _request;
    private readonly WebSurfaceSession _session;
    private readonly WebNodeDto _movingNode;
    private readonly WebSlotDto[] _movingSlots;
    private readonly WebLayoutDto _layout;

    internal WasmPipelineFixture(int nodeCount)
    {
        var nodes = new WebNodeDto[nodeCount];
        var slots = new WebSlotDto[nodeCount * 2];
        var links = new WebLinkDto[Math.Max(0, nodeCount - 1)];
        for (var i = 0; i < nodeCount; i++)
        {
            var x = (i % 8) * 260d;
            var y = (i / 8) * 180d;
            var input = new WebSlotDto { Id = $"s{i}i", AnchorX = x, AnchorY = y + 50d, Layer = 0, MeasuredScale = 1d };
            var output = new WebSlotDto { Id = $"s{i}o", AnchorX = x + 180d, AnchorY = y + 50d, Layer = 0, MeasuredScale = 1d };
            slots[i * 2] = input;
            slots[(i * 2) + 1] = output;
            nodes[i] = new WebNodeDto
            {
                Id = $"n{i}",
                AnchorX = x,
                AnchorY = y,
                Layer = 0,
                Width = 180d,
                Height = 100d,
                DesignWidth = 180d,
                Slots = [input, output],
            };
            if (i + 1 < nodeCount)
            {
                var target = (i + 1) % nodeCount;
                links[i] = new WebLinkDto
                {
                    Id = $"l{i}",
                    SenderId = output.Id,
                    ReceiverId = $"s{target}i",
                    IsVisible = true,
                };
            }
        }

        _layout = new WebLayoutDto
        {
            OriginWidth = 2400d,
            OriginHeight = 1600d,
            NegativeX = 320d,
            NegativeY = 260d,
            ScaleX = 1d,
            ScaleY = 1d,
        };
        _request = new WebSurfaceSyncRequest
        {
            SessionId = $"bench-{nodeCount}",
            Layout = _layout,
            Nodes = nodes,
            Links = links,
            ViewportWidth = 1200d,
            ViewportHeight = 800d,
            RulerReserve = 28d,
        };
        _session = new WebSurfaceSession(_request.SessionId!);
        _movingNode = nodes[Math.Min(nodeCount - 1, 1)];
        _movingSlots = _movingNode.Slots!;
        _session.Apply(_request);
    }

    internal IReadOnlyList<PipelineScenario> CreateScenarios(string prefix, int nodeCount)
    {
        var list = new List<PipelineScenario>();

        list.Add(new PipelineScenario(
            $"{prefix}.SyncUnchanged",
            $"Apply {nodeCount} nodes / {Math.Max(0, nodeCount - 1)} links with unchanged geometry",
            20,
            static () => { },
            _ => _session.Apply(_request)));

        list.Add(new PipelineScenario(
            $"{prefix}.SyncDragNode",
            $"Apply {nodeCount} nodes / {Math.Max(0, nodeCount - 1)} links after moving one node",
            20,
            () =>
            {
                _movingNode.AnchorX = _layout.NegativeX > 0 ? 260d : 0d;
                _movingNode.AnchorY = 180d;
                ApplyOffset(0d);
                _session.Apply(_request);
            },
            index =>
            {
                ApplyOffset(((index % 2 == 0) ? 1d : -1d) * 2d);
                _session.Apply(_request);
            }));

        list.Add(new PipelineScenario(
            $"{prefix}.BuildFrame",
            $"Build a full node+link frame from {nodeCount} synced nodes / {Math.Max(0, nodeCount - 1)} links",
            20,
            static () => { },
            index =>
            {
                _session.BuildFrame(
                    index + 1, 1, 1200d, 800d, 28d, 0d, 0d, null, null,
                    includeNodes: true, includeLinks: true, drag: null);
            }));

        list.Add(new PipelineScenario(
            $"{prefix}.SyncAndFrame",
            $"Move one node, apply the sync payload, then build a full frame (the drag-frame path)",
            20,
            () =>
            {
                _movingNode.AnchorX = 260d;
                _movingNode.AnchorY = 180d;
                ApplyOffset(0d);
                _session.Apply(_request);
            },
            index =>
            {
                ApplyOffset(((index % 2 == 0) ? 1d : -1d) * 2d);
                _session.Apply(_request);
                _session.BuildFrame(
                    index + 1, 1, 1200d, 800d, 28d, 0d, 0d, null, null,
                    includeNodes: true, includeLinks: true, drag: null);
            }));

        return list;
    }

    private void ApplyOffset(double dx)
    {
        _movingNode.AnchorX += dx;
        _movingSlots[0].AnchorX += dx;
        _movingSlots[1].AnchorX += dx;
    }
}
