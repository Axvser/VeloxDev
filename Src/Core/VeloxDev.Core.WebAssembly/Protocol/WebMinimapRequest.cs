using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebMinimapRequest
    {
        public string? SessionId { get; set; }
        public double Width { get; set; } = 200d;
        public double Height { get; set; } = 140d;
        public double Padding { get; set; } = 2d;
        public double MinSize { get; set; } = 20d;
        public double MinimumThumbSize { get; set; } = 2d;
        public double AvailableRight { get; set; }
        public double AvailableTop { get; set; }
        public double AvailableBottom { get; set; }
        public double Margin { get; set; } = 12d;
        public double? ScrollX { get; set; }
        public double? ScrollY { get; set; }
        public double? ViewportWidth { get; set; }
        public double? ViewportHeight { get; set; }
        public double? X { get; set; }
        public double? Y { get; set; }
    }
}
