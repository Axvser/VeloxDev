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

/// <summary>A metrics source that reports the default surface snapshot.</summary>
public sealed class NullSurfaceMetricsSource : ISurfaceMetricsSource
{
    /// <summary>The shared instance.</summary>
    public static readonly NullSurfaceMetricsSource Instance = new();

    /// <inheritdoc />
    public SurfaceMetrics ReadMetrics() => default;
}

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

/// <summary>A metrics source backed by an adapter's existing read function.</summary>
public sealed class DelegateSurfaceMetricsSource(Func<SurfaceMetrics> read) : ISurfaceMetricsSource
{
    private readonly Func<SurfaceMetrics> read = read ?? throw new ArgumentNullException(nameof(read));

    /// <inheritdoc />
    public SurfaceMetrics ReadMetrics() => read();
}

/// <summary>
/// Forwards viewport restore to a host that an adapter creates lazily. Until the target exists the
/// proxy keeps the surface inert; once it exists every call goes to the adapter's host.
/// </summary>
public sealed class SurfaceViewportRestoreHostProxy : ISurfaceViewportRestoreHost
{
    /// <summary>The adapter host currently owning restore, or <see langword="null"/> before attach.</summary>
    public ISurfaceViewportRestoreHost? Target { get; set; }

    /// <inheritdoc />
    public bool IsRestoreEnabled => Target?.IsRestoreEnabled ?? false;

    /// <inheritdoc />
    public double HorizontalMaximum => Target?.HorizontalMaximum ?? 0;

    /// <inheritdoc />
    public double VerticalMaximum => Target?.VerticalMaximum ?? 0;

    /// <inheritdoc />
    public void ApplyOffset(double horizontalOffset, double verticalOffset)
        => Target?.ApplyOffset(horizontalOffset, verticalOffset);

    /// <inheritdoc />
    public void DeferRestore(Action restore)
    {
        if (Target is { } target) target.DeferRestore(restore);
    }
}

/// <summary>A minimap assembled from its three roles.</summary>
/// <typeparam name="TSurface">The platform drawing surface.</typeparam>
public sealed class WorkflowMinimapComposition<TSurface> : IWorkflowMinimap<TSurface>
{
    /// <summary>Creates a minimap from its renderer, input host and viewport host.</summary>
    public WorkflowMinimapComposition(
        IMinimapRenderer<TSurface> renderer,
        IMinimapInputHost input,
        IMinimapViewportHost viewport)
    {
        Renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        Input = input ?? throw new ArgumentNullException(nameof(input));
        Viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
    }

    /// <inheritdoc />
    public IMinimapRenderer<TSurface> Renderer { get; }

    /// <inheritdoc />
    public IMinimapInputHost Input { get; }

    /// <inheritdoc />
    public IMinimapViewportHost Viewport { get; }
}
