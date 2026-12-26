using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebOverflowExpectRequest
    {
        public string? SessionId { get; set; }
        public WebViewportDto? Expected { get; set; }
    }
}
