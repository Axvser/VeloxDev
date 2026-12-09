using Microsoft.UI.Xaml.Input;
using System;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.ViewHosting;


/// <summary>
/// Reports the WinUI surface scroll state to the minimap pipeline and applies navigation scroll through the
/// surface's single write entry, so an in-flight <c>ChangeView</c> keeps its committed offset.
/// </summary>
public sealed class MinimapViewportHost : IMinimapViewportHost
{
    private readonly WorkflowMinimapOverlay owner;

    /// <summary>Creates the host for <paramref name="owner"/>.</summary>
    /// <param name="owner">The overlay whose dependency properties carry the pushed scroll state.</param>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> is <see langword="null"/>.</exception>
    public MinimapViewportHost(WorkflowMinimapOverlay owner)
        => this.owner = owner ?? throw new ArgumentNullException(nameof(owner));

    /// <inheritdoc />
    public double ScrollOffsetX => owner.ScrollOffsetX;

    /// <inheritdoc />
    public double ScrollOffsetY => owner.ScrollOffsetY;

    /// <inheritdoc />
    public double ContentOffsetX => owner.ContentOffsetX;

    /// <inheritdoc />
    public double ContentOffsetY => owner.ContentOffsetY;

    /// <inheritdoc />
    public double ViewportWidth => owner.ViewportWidth;

    /// <inheritdoc />
    public double ViewportHeight => owner.ViewportHeight;

    /// <inheritdoc />
    public double ScrollableWidth => owner.MinimapScrollViewer?.ScrollableWidth ?? 0d;

    /// <inheritdoc />
    public double ScrollableHeight => owner.MinimapScrollViewer?.ScrollableHeight ?? 0d;

    /// <inheritdoc />
    public void ApplyScroll(double x, double y) => owner.ApplyScrollOffsets(x, y);
}
