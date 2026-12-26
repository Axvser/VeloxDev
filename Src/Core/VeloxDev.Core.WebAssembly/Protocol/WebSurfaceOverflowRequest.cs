using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSurfaceOverflowRequest
    {
        public string? SessionId { get; set; }
        public WebViewportDto? Expected { get; set; }
        public int Actions { get; set; }
        public object? Context { get; set; }
        public double? ScrollX { get; set; }
        public double? ScrollY { get; set; }
        public double ViewportWidth { get; set; }
        public double ViewportHeight { get; set; }
        public double RulerReserve { get; set; } = -1d;
        public long FrameId { get; set; }
        public int Epoch { get; set; }
    }
}
