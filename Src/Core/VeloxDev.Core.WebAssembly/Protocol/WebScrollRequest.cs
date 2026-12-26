using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebScrollRequest
    {
        public string? SessionId { get; set; }
        public double DeltaX { get; set; }
        public double DeltaY { get; set; }
        public double ScrollX { get; set; }
        public double ScrollY { get; set; }
        public double ViewportWidth { get; set; }
        public double ViewportHeight { get; set; }
        public double RulerReserve { get; set; }
        public long FrameId { get; set; }
        public int Epoch { get; set; }
    }
}
