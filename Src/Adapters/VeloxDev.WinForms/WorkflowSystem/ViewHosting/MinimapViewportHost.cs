using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.ViewHosting;


/// <summary>
/// Reports the WinForms surface scroll state to the minimap pipeline and applies navigation scroll.
/// </summary>
/// <remarks>
/// The surface pushes the same scroll offsets and canvas content offset the grid decorator and tree viewport
/// receive, so the pipeline's mapping runs in canvas-local space. Navigation targets go back through
/// <see cref="WorkflowMinimapOverlay.ApplyMinimapScroll"/> and reach the surface's scroll container.
/// </remarks>
public sealed class MinimapViewportHost : IMinimapViewportHost
{
    private readonly WorkflowMinimapOverlay owner;

    internal MinimapViewportHost(WorkflowMinimapOverlay owner)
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
    public double ScrollableWidth
        => Math.Max(0d, (owner.WorkflowTree?.Layout?.ActualSize.Width ?? 0d) - owner.ViewportWidth);

    /// <inheritdoc />
    public double ScrollableHeight
        => Math.Max(0d, (owner.WorkflowTree?.Layout?.ActualSize.Height ?? 0d) - owner.ViewportHeight);

    /// <inheritdoc />
    public void ApplyScroll(double x, double y) => owner.ApplyMinimapScroll(x, y);
}
