using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebMinimapNodeDto
    {
        public string Id { get; set; } = string.Empty;
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double MappedX { get; set; }
        public double MappedY { get; set; }
        public double MappedWidth { get; set; }
        public double MappedHeight { get; set; }
    }
}
