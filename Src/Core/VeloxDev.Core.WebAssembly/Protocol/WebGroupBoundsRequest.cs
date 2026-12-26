using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebGroupBoundsRequest
    {
        public string? SessionId { get; set; }
        public string[]? NodeIds { get; set; }
        public double Margin { get; set; }
    }
}
