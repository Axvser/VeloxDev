using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebForkPlanResult
    {
        public List<string> NodeIds { get; set; } = new();
        public List<string> LinkIds { get; set; } = new();
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }
    }
}
