using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSlotAnchorDto
    {
        public string Id { get; set; } = string.Empty;
        public double AnchorX { get; set; }
        public double AnchorY { get; set; }
        public int Layer { get; set; }
        public double MeasuredScale { get; set; }
    }
}
