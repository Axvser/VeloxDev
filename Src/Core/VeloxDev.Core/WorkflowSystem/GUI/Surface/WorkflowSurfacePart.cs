using System;
using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;


/// <summary>The parts a workflow surface resolves and, where they carry notifications, keeps subscribed.</summary>
public enum WorkflowSurfacePart
{
    /// <summary>The scroll container that owns the viewport.</summary>
    ScrollViewer,

    /// <summary>The canvas the nodes and links are placed on.</summary>
    Canvas,

    /// <summary>The decorator that draws the grid, rulers and minimap backdrop.</summary>
    GridDecorator,

    /// <summary>The minimap overlay.</summary>
    MinimapOverlay,

    /// <summary>The element that receives the surface's pointer presses.</summary>
    PointerPressSource,
}
