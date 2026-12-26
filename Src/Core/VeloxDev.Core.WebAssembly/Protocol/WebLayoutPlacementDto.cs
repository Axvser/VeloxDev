using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebLayoutPlacementDto
    {
        public string NodeId { get; set; } = string.Empty;
        public double X { get; set; }
        public double Y { get; set; }
        public int Layer { get; set; }
        public bool Moved { get; set; }
        public bool Pinned { get; set; }
    }
}
