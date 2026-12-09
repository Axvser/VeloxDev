namespace VeloxDev.WorkflowSystem;


/// <summary>A restore host that does nothing; used before an adapter supplies its real host.</summary>
public sealed class NullSurfaceViewportRestoreHost : ISurfaceViewportRestoreHost
{
    /// <summary>The shared instance.</summary>
    public static readonly NullSurfaceViewportRestoreHost Instance = new();

    /// <inheritdoc />
    public bool IsRestoreEnabled => false;

    /// <inheritdoc />
    public double HorizontalMaximum => 0;

    /// <inheritdoc />
    public double VerticalMaximum => 0;

    /// <inheritdoc />
    public void ApplyOffset(double horizontalOffset, double verticalOffset) { }

    /// <inheritdoc />
    public void DeferRestore(Action restore) { }
}
