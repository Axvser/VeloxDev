namespace VeloxDev.WorkflowSystem.Input;

/// <summary>Raised when the wheel turns over the surface.</summary>
/// <remarks>
/// <para>
/// The wheel is its own event rather than a <see cref="MouseButton"/> value, mirroring Avalonia's
/// <c>PointerWheelChanged</c>. Ctrl + wheel is the adapter's zoom gesture; a plain wheel is the surface scroll,
/// which the adapter applies itself rather than leaving to the platform's scroll container.
/// </para>
/// <para>
/// Core has no reaction of its own — the adapter reads the verdict once the route returns. Left alone it applies
/// the default vertical scroll, which is what keeps an untouched surface behaving as it always did. A subscriber
/// that sets <see cref="WorkflowEventHandle.PreventDefault"/> has taken this wheel over, and scrolls through
/// <see cref="WorkflowInput.Scroller"/>.
/// </para>
/// </remarks>
/// <seealso cref="PointerEventArgs"/>
public sealed class PointerWheelEventArgs : PointerEventArgs, IPooledPointerEventArgs
{
    /// <summary>Creates the argument.</summary>
    /// <param name="position">Where the pointer is, layer included.</param>
    /// <param name="modifiers">The modifier keys held.</param>
    /// <param name="source">The view the input came from.</param>
    /// <param name="target">The component under the pointer, or <see langword="null"/> for empty canvas.</param>
    /// <param name="deltaX">Horizontal wheel movement, positive towards the right.</param>
    /// <param name="deltaY">Vertical wheel movement, positive away from the user.</param>
    /// <param name="handle">The handle for this action.</param>
    public PointerWheelEventArgs(
        Anchor position, InputModifiers modifiers, object? source, IWorkflowComponent? target,
        double deltaX, double deltaY, WorkflowEventHandle handle)
        : base(position, modifiers, source, target, handle)
    {
        DeltaX = deltaX;
        DeltaY = deltaY;
    }

    /// <summary>Creates the reusable shape used by <see cref="PointerEventPool"/>.</summary>
    internal PointerWheelEventArgs() : base()
    {
    }

    internal void Reset(
        double horizontal, double vertical, int layer,
        InputModifiers modifiers, object? source, IWorkflowComponent? target,
        double deltaX, double deltaY)
    {
        ResetBase(horizontal, vertical, layer, modifiers, source, target);
        DeltaX = deltaX;
        DeltaY = deltaY;
    }

    /// <summary>
    /// Horizontal wheel movement, positive towards the right; <c>0</c> on a mouse that has no tilt wheel.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Same scale as <see cref="DeltaY"/> — a notch is one unit if the platform counts notches, or whatever the
    /// platform reports if it counts something else. Only the sign is contractual.
    /// </para>
    /// <para>
    /// The sign is the platform's own: tilting the wheel to the right (or swiping a touchpad right) is positive,
    /// the same way <c>WM_MOUSEHWHEEL</c> and a browser's <c>deltaX</c> mean it. A surface that scrolls on this
    /// therefore moves towards the content on its right — see <see cref="IWorkflowSurfaceScroller.ScrollBy"/>.
    /// </para>
    /// </remarks>
    public double DeltaX { get; internal set; }

    /// <summary>Vertical wheel movement, positive away from the user (scrolling up).</summary>
    /// <remarks>
    /// The sign is normalised to that, and it is the one thing about a wheel that is <b>not</b> portable: browsers
    /// report a downward scroll as a positive <c>deltaY</c> while the desktop frameworks report a notch away from
    /// the user as positive. An adapter therefore passes the platform value through only when the platform already
    /// agrees, and negates it otherwise.
    /// </remarks>
    public double DeltaY { get; internal set; }
}
