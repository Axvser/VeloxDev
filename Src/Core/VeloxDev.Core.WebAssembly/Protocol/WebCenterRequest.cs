using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebCenterRequest
    {
        public string? SessionId { get; set; }
        public double LocalX { get; set; }
        public double LocalY { get; set; }
        public double ViewportWidth { get; set; }
        public double ViewportHeight { get; set; }
        public double RulerReserve { get; set; }
        public long FrameId { get; set; }
        public int Epoch { get; set; }
    }
}
