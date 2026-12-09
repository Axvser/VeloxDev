namespace VeloxDev.WorkflowSystem;


/// <summary>One node of a layout problem: its world rectangle, layer and pin state.</summary>
/// <remarks>
/// The rectangle is in world coordinates, not the collapsed space the node getter exposes. A stage must treat
/// this as an immutable value; positions being solved live in <see cref="WorkflowLayoutState"/>.
/// </remarks>
public readonly struct WorkflowLayoutNode
{
    /// <summary>Creates a snapshot node.</summary>
    /// <param name="index">The node's position in the problem's node list.</param>
    /// <param name="x">The world-space left edge.</param>
    /// <param name="y">The world-space top edge.</param>
    /// <param name="width">The world-space width.</param>
    /// <param name="height">The world-space height.</param>
    /// <param name="layer">The node's layer, preserved when the result is applied.</param>
    /// <param name="isPinned">Whether the node is pinned and must never move.</param>
    public WorkflowLayoutNode(int index, double x, double y, double width, double height, int layer, bool isPinned)
    {
        Index = index;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        Layer = layer;
        IsPinned = isPinned;
    }

    /// <summary>The node's position in the problem's node list.</summary>
    public int Index { get; }

    /// <summary>The world-space left edge.</summary>
    public double X { get; }

    /// <summary>The world-space top edge.</summary>
    public double Y { get; }

    /// <summary>The world-space width.</summary>
    public double Width { get; }

    /// <summary>The world-space height.</summary>
    public double Height { get; }

    /// <summary>The node's layer.</summary>
    public int Layer { get; }

    /// <summary>Whether the node is pinned and must never move.</summary>
    public bool IsPinned { get; }

    /// <summary>The world-space right edge, <see cref="X"/> plus <see cref="Width"/>.</summary>
    public double Right => X + Width;

    /// <summary>The world-space bottom edge, <see cref="Y"/> plus <see cref="Height"/>.</summary>
    public double Bottom => Y + Height;

    /// <summary>The world-space centre along the horizontal axis.</summary>
    public double CentreX => X + (Width * 0.5d);

    /// <summary>The world-space centre along the vertical axis.</summary>
    public double CentreY => Y + (Height * 0.5d);
}
