using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebLinkDto
    {
        public string Id { get; set; } = string.Empty;
        public string? SenderId { get; set; }
        public string? ReceiverId { get; set; }
        public bool IsVisible { get; set; } = true;
    }
}
