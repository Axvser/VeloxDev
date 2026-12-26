using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebFrameRequest
    {
        public string? SessionId { get; set; }
        public long FrameId { get; set; }
        public int Epoch { get; set; }
        public double ViewportWidth { get; set; }
        public double ViewportHeight { get; set; }
        public double RulerReserve { get; set; }
        public double? ScrollX { get; set; }
        public double? ScrollY { get; set; }
        public double? ContentWidth { get; set; }
        public double? ContentHeight { get; set; }
        public bool IncludeNodes { get; set; } = true;
        public bool IncludeLinks { get; set; } = true;
        public WorkflowNodeDragFrame? Drag { get; set; }
    }
}
