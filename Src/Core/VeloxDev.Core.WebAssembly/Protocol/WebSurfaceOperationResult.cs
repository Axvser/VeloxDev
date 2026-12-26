using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSurfaceOperationResult
    {
        public bool Changed { get; set; }
        public double ScrollX { get; set; }
        public double ScrollY { get; set; }
        public double ScaleX { get; set; } = 1d;
        public double ScaleY { get; set; } = 1d;
        public double ContentWidth { get; set; }
        public double ContentHeight { get; set; }
        public WebLayoutDto? Layout { get; set; }
        public List<WebSlotAnchorDto>? SlotAnchors { get; set; }
        public WorkflowSurfaceFrame? Frame { get; set; }
    }
}
