using System.Text.Json;
using VeloxDev.WebAssembly;

namespace VeloxDev.Core.WebAssembly.Test;

internal sealed class NodeAnchorProbe
{
    public VeloxDev.WorkflowSystem.Anchor Value { get; } = new(1d, 2d, 0);
}
