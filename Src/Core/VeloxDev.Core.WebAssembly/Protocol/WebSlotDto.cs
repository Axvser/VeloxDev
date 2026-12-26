using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSlotDto
    {
        public string Id { get; set; } = string.Empty;
        public double AnchorX { get; set; } = double.NaN;
        public double AnchorY { get; set; } = double.NaN;
        public int Layer { get; set; }
        public double MeasuredScale { get; set; }
        public int Channel { get; set; } = (int)SlotChannel.MultipleBoth;
    }
}
