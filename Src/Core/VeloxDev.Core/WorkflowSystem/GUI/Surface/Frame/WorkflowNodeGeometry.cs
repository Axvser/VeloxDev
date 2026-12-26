using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>Collapsed geometry of one node in a <see cref="WorkflowSurfaceFrame"/>.</summary>
public sealed class WorkflowNodeGeometry
{
    /// <summary>Stable node id (<c>data-veloxdev-node-id</c>).</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>Collapsed left (canvas-local, already divided by the collapse scale).</summary>
    public double Left { get; init; }

    /// <summary>Collapsed top (canvas-local, already divided by the collapse scale).</summary>
    public double Top { get; init; }

    /// <summary>Collapsed width.</summary>
    public double Width { get; init; }

    /// <summary>Collapsed height.</summary>
    public double Height { get; init; }

    /// <summary>Design width the card was authored at, or zero when the adapter did not supply one.</summary>
    public double DesignWidth { get; init; }

    /// <summary>Card scale (<c>Width / DesignWidth</c>), or zero when no design width is known.</summary>
    public double CardScale { get; init; }
}
