using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebGroupBoundsResult
    {
        public int Count { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
    }
}
