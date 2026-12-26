using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebHitTestRequest
    {
        public string? SessionId { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double? Radius { get; set; }
    }
}
