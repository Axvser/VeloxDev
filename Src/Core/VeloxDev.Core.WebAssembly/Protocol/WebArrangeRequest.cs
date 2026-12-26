using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebArrangeRequest
    {
        public string? SessionId { get; set; }
        public string? NodeId { get; set; }
        public string? Traversal { get; set; }
        public bool PinStartNode { get; set; } = true;
        public int MaxDepth { get; set; }
        public double ColumnGap { get; set; } = 64d;
        public double RowGap { get; set; } = 32d;
        public double PositionTolerance { get; set; } = 8d;
        public int MaxSweeps { get; set; } = 8;
        public double TileSize { get; set; } = 256d;
        public int ParallelThreshold { get; set; } = 64;
        public bool MeasureCost { get; set; }
        public bool DryRun { get; set; }
        public string[]? PinnedIds { get; set; }
    }
}
