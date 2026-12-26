using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebForkPlanRequest
    {
        public string? SessionId { get; set; }
        public string[]? NodeIds { get; set; }
        public WebViewportDto? Source { get; set; }
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }
        public double Margin { get; set; }
    }
}
