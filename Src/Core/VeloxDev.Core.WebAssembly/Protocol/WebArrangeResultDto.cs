using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebArrangeResultDto
    {
        public bool DryRun { get; set; }
        public int MovedCount { get; set; }
        public List<WebLayoutPlacementDto> Placements { get; set; } = new();
        public bool CostMeasured { get; set; }
        public int Crossings { get; set; }
        public bool CrossingsApproximate { get; set; }
        public int Overlaps { get; set; }
        public double OverlapArea { get; set; }
        public double Displacement { get; set; }
        public List<string> Diagnostics { get; set; } = new();
    }
}
