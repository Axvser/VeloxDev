using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSelectionRequest
    {
        public string? SessionId { get; set; }
        public string[]? NodeIds { get; set; }
    }
}
