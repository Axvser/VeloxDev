namespace VeloxDev.WorkflowSystem;


/// <summary>
/// A surface assembled from the four role implementations an adapter already owns. It is the one
/// object an adapter exposes to Core; the role interfaces stay public for third-party adapters.
/// </summary>
public sealed class WorkflowSurfaceComposition : IWorkflowSurface
{
    private readonly IWorkflowSurfaceScroller scroller;
    private readonly IWorkflowSurfaceNavigator navigator;
    private readonly ISurfaceMetricsSource metrics;
    private readonly ISurfaceViewportRestoreHost viewportRestore;

    /// <summary>Creates a surface from its four roles.</summary>
    public WorkflowSurfaceComposition(
        IWorkflowSurfaceScroller scroller,
        IWorkflowSurfaceNavigator navigator,
        ISurfaceMetricsSource? metrics = null,
        ISurfaceViewportRestoreHost? viewportRestore = null)
    {
        this.scroller = scroller ?? throw new ArgumentNullException(nameof(scroller));
        this.navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        this.metrics = metrics ?? NullSurfaceMetricsSource.Instance;
        this.viewportRestore = viewportRestore ?? NullSurfaceViewportRestoreHost.Instance;
    }

    /// <inheritdoc />
    public void ScrollBy(double wheelDeltaX, double wheelDeltaY) => scroller.ScrollBy(wheelDeltaX, wheelDeltaY);

    /// <inheritdoc />
    public void CenterOn(double localX, double localY) => navigator.CenterOn(localX, localY);

    /// <inheritdoc />
    public SurfaceMetrics ReadMetrics() => metrics.ReadMetrics();

    /// <inheritdoc />
    public bool IsRestoreEnabled => viewportRestore.IsRestoreEnabled;

    /// <inheritdoc />
    public double HorizontalMaximum => viewportRestore.HorizontalMaximum;

    /// <inheritdoc />
    public double VerticalMaximum => viewportRestore.VerticalMaximum;

    /// <inheritdoc />
    public void ApplyOffset(double horizontalOffset, double verticalOffset)
        => viewportRestore.ApplyOffset(horizontalOffset, verticalOffset);

    /// <inheritdoc />
    public void DeferRestore(Action restore) => viewportRestore.DeferRestore(restore);
}
