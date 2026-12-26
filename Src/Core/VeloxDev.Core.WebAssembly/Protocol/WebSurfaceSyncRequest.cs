using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSurfaceSyncRequest
    {
        public string? SessionId { get; set; }
        public WebLayoutDto? Layout { get; set; }
        public WebNodeDto[]? Nodes { get; set; }
        public WebLinkDto[]? Links { get; set; }
        public double ViewportWidth { get; set; }
        public double ViewportHeight { get; set; }
        public double RulerReserve { get; set; } = -1d;
    }
}
