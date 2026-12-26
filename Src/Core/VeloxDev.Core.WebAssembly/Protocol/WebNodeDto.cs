using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebNodeDto
    {
        public string Id { get; set; } = string.Empty;
        public double AnchorX { get; set; }
        public double AnchorY { get; set; }
        public int Layer { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double DesignWidth { get; set; }
        public WebSlotDto[]? Slots { get; set; }
    }
}
