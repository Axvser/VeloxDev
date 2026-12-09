using System;
using System.Windows.Controls;
using System.Windows.Media;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.ViewHosting;


/// <summary>
/// Reports the WPF surface scroll state to the minimap pipeline and applies navigation scroll.
/// The overlay constructor uses the overlay-backed form so the surface behavior's pushed values win;
/// the standalone form drives a <see cref="ScrollViewer"/> directly.
/// </summary>
public sealed class MinimapViewportHost : IMinimapViewportHost
{
    private readonly WorkflowMinimapOverlay? owner;
    private readonly ScrollViewer? scrollViewer;

    internal MinimapViewportHost(WorkflowMinimapOverlay owner)
        => this.owner = owner ?? throw new ArgumentNullException(nameof(owner));

    /// <summary>Creates a host that reads from and scrolls <paramref name="scrollViewer"/> directly.</summary>
    /// <param name="scrollViewer">The surface scroll viewer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="scrollViewer"/> is <see langword="null"/>.</exception>
    public MinimapViewportHost(ScrollViewer scrollViewer)
        => this.scrollViewer = scrollViewer ?? throw new ArgumentNullException(nameof(scrollViewer));

    private ScrollViewer? Resolved => owner?.MinimapScrollViewer ?? scrollViewer;

    /// <inheritdoc />
    public double ScrollOffsetX => owner?.ScrollOffsetX ?? Resolved?.HorizontalOffset ?? 0d;

    /// <inheritdoc />
    public double ScrollOffsetY => owner?.ScrollOffsetY ?? Resolved?.VerticalOffset ?? 0d;

    /// <inheritdoc />
    public double ContentOffsetX => owner?.ContentOffsetX ?? 0d;

    /// <inheritdoc />
    public double ContentOffsetY => owner?.ContentOffsetY ?? 0d;

    /// <inheritdoc />
    public double ViewportWidth => owner?.ViewportWidth ?? Resolved?.ViewportWidth ?? 0d;

    /// <inheritdoc />
    public double ViewportHeight => owner?.ViewportHeight ?? Resolved?.ViewportHeight ?? 0d;

    /// <inheritdoc />
    public double ScrollableWidth => Resolved?.ScrollableWidth ?? 0d;

    /// <inheritdoc />
    public double ScrollableHeight => Resolved?.ScrollableHeight ?? 0d;

    /// <inheritdoc />
    public void ApplyScroll(double x, double y)
    {
        if (owner is not null)
        {
            owner.ApplyScrollOffsets(x, y);
            return;
        }

        if (scrollViewer is null)
        {
            return;
        }

        scrollViewer.ScrollToHorizontalOffset(x);
        scrollViewer.ScrollToVerticalOffset(y);
    }
}
