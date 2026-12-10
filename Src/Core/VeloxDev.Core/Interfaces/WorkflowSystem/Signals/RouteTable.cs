using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>A router's branch table: route key to downstream nodes.</summary>
public sealed class RouteTable : Dictionary<object, IReadOnlyList<INodeComponent>>
{
    /// <summary>Creates an empty table.</summary>
    public RouteTable()
    {
    }

    /// <summary>Copies an existing table.</summary>
    /// <param name="source">The table to copy.</param>
    public RouteTable(IDictionary<object, IReadOnlyList<INodeComponent>> source)
        : base(source)
    {
    }
}