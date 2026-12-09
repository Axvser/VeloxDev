namespace VeloxDev.WorkflowSystem;


/// <summary>Where one node ended up, compared with where the snapshot found it.</summary>
public readonly struct WorkflowLayoutPlacement
{
    /// <summary>Creates a placement.</summary>
    /// <param name="index">The node index in the problem.</param>
    /// <param name="originalX">The snapshot's world-space left edge.</param>
    /// <param name="originalY">The snapshot's world-space top edge.</param>
    /// <param name="x">The solved world-space left edge.</param>
    /// <param name="y">The solved world-space top edge.</param>
    /// <param name="width">The world-space width.</param>
    /// <param name="height">The world-space height.</param>
    /// <param name="isPinned">Whether the node is pinned.</param>
    public WorkflowLayoutPlacement(
        int index, double originalX, double originalY, double x, double y,
        double width, double height, bool isPinned)
    {
        Index = index;
        OriginalX = originalX;
        OriginalY = originalY;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        IsPinned = isPinned;
    }

    /// <summary>The node index in the problem.</summary>
    public int Index { get; }

    /// <summary>The snapshot's world-space left edge.</summary>
    public double OriginalX { get; }

    /// <summary>The snapshot's world-space top edge.</summary>
    public double OriginalY { get; }

    /// <summary>The solved world-space left edge.</summary>
    public double X { get; }

    /// <summary>The solved world-space top edge.</summary>
    public double Y { get; }

    /// <summary>The world-space width.</summary>
    public double Width { get; }

    /// <summary>The world-space height.</summary>
    public double Height { get; }

    /// <summary>Whether the node is pinned.</summary>
    public bool IsPinned { get; }

    /// <summary>The horizontal displacement the solution asks for.</summary>
    public double DeltaX => X - OriginalX;

    /// <summary>The vertical displacement the solution asks for.</summary>
    public double DeltaY => Y - OriginalY;

    /// <summary>Whether the solution moves the node.</summary>
    public bool Moved => X != OriginalX || Y != OriginalY;
}
