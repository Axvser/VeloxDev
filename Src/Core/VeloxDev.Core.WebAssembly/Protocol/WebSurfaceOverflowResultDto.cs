using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebSurfaceOverflowResultDto
    {
        public bool Changed { get; set; }
        public bool Expanded { get; set; }
        public double ScrollX { get; set; }
        public double ScrollY { get; set; }
        public double ExpandedX { get; set; }
        public double ExpandedY { get; set; }
        public double ContentWidth { get; set; }
        public double ContentHeight { get; set; }
        public WebLayoutDto? Layout { get; set; }
        public WorkflowSurfaceFrame? Frame { get; set; }
    }
}
