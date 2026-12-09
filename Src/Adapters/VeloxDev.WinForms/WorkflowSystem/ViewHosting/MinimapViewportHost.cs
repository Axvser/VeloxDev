using System.Drawing;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.ViewHosting;


/// <summary>
/// Reports the WinForms surface camera state to the minimap pipeline and applies navigation targets.
/// </summary>
/// <remarks>
/// The surface pushes canvas-local (world) offsets because the camera already carries the world origin, so
/// <see cref="ContentOffsetX"/> / <see cref="ContentOffsetY"/> stay zero and the viewport is reported in world units.
/// The pan camera is signed and has no native ceiling, while the Core pipeline clamps its scroll to
/// <c>[0, ScrollableWidth]</c> and grows <see cref="CanvasLayout.NegativeOffset"/> / <see cref="CanvasLayout.PositiveOffset"/>
/// on overshoot. Both offsets are therefore lifted by the same constant, keeping the pipeline's arithmetic
/// non-negative and its clamp inert; <see cref="ApplyScroll"/> subtracts the shifted content offset again and hands
/// the surface the original signed world origin. The sentinel maximum keeps navigation from writing the tree's
/// layout offsets.
/// </remarks>
public sealed class MinimapViewportHost : IMinimapViewportHost
{
    // 抬 1e9 而不是 MaxValue：双精度要留出世界坐标的小数位，否则加回去的目标会淹没在量级里。
    private const double ScrollOffsetShift = 1_000_000_000d;

    private readonly WorkflowMinimapOverlay owner;

    internal MinimapViewportHost(WorkflowMinimapOverlay owner)
        => this.owner = owner ?? throw new ArgumentNullException(nameof(owner));

    /// <inheritdoc />
    public double ScrollOffsetX => owner.ScrollOffsetX + ScrollOffsetShift;

    /// <inheritdoc />
    public double ScrollOffsetY => owner.ScrollOffsetY + ScrollOffsetShift;

    /// <inheritdoc />
    public double ContentOffsetX => owner.ContentOffsetX + ScrollOffsetShift;

    /// <inheritdoc />
    public double ContentOffsetY => owner.ContentOffsetY + ScrollOffsetShift;

    /// <inheritdoc />
    public double ViewportWidth => owner.ViewportWidth;

    /// <inheritdoc />
    public double ViewportHeight => owner.ViewportHeight;

    /// <inheritdoc />
    public double ScrollableWidth => double.MaxValue;

    /// <inheritdoc />
    public double ScrollableHeight => double.MaxValue;

    /// <inheritdoc />
    public void ApplyScroll(double x, double y)
        => owner.ApplyMinimapScroll(x - ContentOffsetX, y - ContentOffsetY);
}
