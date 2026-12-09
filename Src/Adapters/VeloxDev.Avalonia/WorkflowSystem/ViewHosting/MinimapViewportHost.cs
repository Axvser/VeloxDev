using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.ViewHosting;


/// <summary>
/// Reports the Avalonia surface scroll state to the minimap pipeline and applies navigation scroll.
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
    public double ScrollOffsetX => owner?.ScrollOffsetX ?? Resolved?.Offset.X ?? 0d;

    /// <inheritdoc />
    public double ScrollOffsetY => owner?.ScrollOffsetY ?? Resolved?.Offset.Y ?? 0d;

    /// <inheritdoc />
    public double ContentOffsetX => owner?.ContentOffsetX ?? 0d;

    /// <inheritdoc />
    public double ContentOffsetY => owner?.ContentOffsetY ?? 0d;

    /// <inheritdoc />
    public double ViewportWidth => owner?.ViewportWidth ?? Resolved?.Viewport.Width ?? 0d;

    /// <inheritdoc />
    public double ViewportHeight => owner?.ViewportHeight ?? Resolved?.Viewport.Height ?? 0d;

    // Avalonia 11 的 ScrollViewer 没有 ScrollableWidth/Height（那是 WPF 的属性），原生上限由 extent 与 viewport 相减得到。
    /// <inheritdoc />
    public double ScrollableWidth => Resolved is { } viewer
        ? WorkflowSurfaceMath.ScrollMax(viewer.Extent.Width, viewer.Viewport.Width)
        : 0d;

    /// <inheritdoc />
    public double ScrollableHeight => Resolved is { } viewer
        ? WorkflowSurfaceMath.ScrollMax(viewer.Extent.Height, viewer.Viewport.Height)
        : 0d;

    /// <inheritdoc />
    public void ApplyScroll(double x, double y)
    {
        if (owner is not null)
        {
            owner.ApplyScrollOffsets(x, y);
            return;
        }

        if (scrollViewer is not null)
        {
            scrollViewer.Offset = new global::Avalonia.Vector(x, y);
        }
    }
}
