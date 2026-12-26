using System.Text.Json;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebEscapeResultDto
    {
        public int Action { get; set; }
        public WebSelectionStateDto Selection { get; set; } = new();
    }
}
