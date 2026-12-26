using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSurfaceSyncResult
    {
        public double ContentWidth { get; set; }
        public double ContentHeight { get; set; }
        public double ActualWidth { get; set; }
        public double ActualHeight { get; set; }
        public double ActualOffsetX { get; set; }
        public double ActualOffsetY { get; set; }
        public double NegativeX { get; set; }
        public double NegativeY { get; set; }
        public double PositiveX { get; set; }
        public double PositiveY { get; set; }
        public double ScaleX { get; set; }
        public double ScaleY { get; set; }
    }
}
