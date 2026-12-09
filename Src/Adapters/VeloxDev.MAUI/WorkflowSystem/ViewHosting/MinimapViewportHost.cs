using System;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.ViewHosting;


/// <summary>
/// Reports the MAUI surface scroll state to the minimap pipeline and applies navigation scroll.
/// The overlay-backed form reads the offsets the surface behavior pushed and scrolls the resolved
/// <see cref="ScrollView"/>.
/// </summary>
public sealed class MinimapViewportHost : IMinimapViewportHost
{
    private readonly WorkflowMinimapOverlay owner;

    /// <summary>Creates the viewport host over <paramref name="owner"/>.</summary>
    /// <param name="owner">The overlay that supplies the pushed offsets and the surface scroll view.</param>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> is <see langword="null"/>.</exception>
    public MinimapViewportHost(WorkflowMinimapOverlay owner)
        => this.owner = owner ?? throw new ArgumentNullException(nameof(owner));

    /// <inheritdoc />
    public double ScrollOffsetX => Sanitize(owner.ScrollOffsetX);

    /// <inheritdoc />
    public double ScrollOffsetY => Sanitize(owner.ScrollOffsetY);

    /// <inheritdoc />
    public double ContentOffsetX => Sanitize(owner.ContentOffsetX);

    /// <inheritdoc />
    public double ContentOffsetY => Sanitize(owner.ContentOffsetY);

    /// <inheritdoc />
    public double ViewportWidth => owner.SafeViewportWidth;

    /// <inheritdoc />
    public double ViewportHeight => owner.SafeViewportHeight;

    /// <inheritdoc />
    public double ScrollableWidth => owner.ModelScrollWidth;

    /// <inheritdoc />
    public double ScrollableHeight => owner.ModelScrollHeight;

    /// <inheritdoc />
    public void ApplyScroll(double x, double y) => owner.ApplyScrollOffsets(x, y);

    private static double Sanitize(double value) => double.IsFinite(value) ? value : 0d;
}
