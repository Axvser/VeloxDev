using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebZoomRequest
    {
        public string? SessionId { get; set; }
        public int WheelDelta { get; set; }
        public double ScrollX { get; set; }
        public double ScrollY { get; set; }
        public double ViewportWidth { get; set; }
        public double ViewportHeight { get; set; }
        public double ReachWidth { get; set; }
        public double ReachHeight { get; set; }
        public double RulerReserve { get; set; }
        public long FrameId { get; set; }
        public int Epoch { get; set; }
    }
}
