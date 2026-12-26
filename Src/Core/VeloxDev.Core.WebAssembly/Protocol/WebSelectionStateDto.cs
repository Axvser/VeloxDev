using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSelectionStateDto
    {
        public long Revision { get; set; }
        public string[] NodeIds { get; set; } = Array.Empty<string>();
        public double BoundsX { get; set; }
        public double BoundsY { get; set; }
        public double BoundsWidth { get; set; }
        public double BoundsHeight { get; set; }
    }
}
