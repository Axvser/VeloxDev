namespace VeloxDev.WorkflowSystem.Input;

/// <summary>
/// Optional capability of a tree's Helper: feed the connection pointer a canvas-local position without building an
/// <see cref="Anchor"/> for it.
/// </summary>
/// <remarks>
/// <para>
/// Every surface move passes the pointer position to <c>SetPointerCommand</c>. When no virtual link is being drawn
/// that command does nothing, yet the adapter still had to allocate an <see cref="Anchor"/> to carry the numbers.
/// This capability takes the coordinates directly; the helper builds a placement only when the model actually needs
/// one to store on the receiver port.
/// </para>
/// <para>
/// A helper that does not implement it keeps using <c>SetPointerCommand.Execute(Anchor)</c>.
/// </para>
/// </remarks>
public interface ITreePointerTarget
{
    /// <summary>Places the connection pointer at the canvas-local <paramref name="horizontal"/>/<paramref name="vertical"/>.</summary>
    /// <param name="horizontal">Canvas-local x.</param>
    /// <param name="vertical">Canvas-local y.</param>
    void SetPointerPosition(double horizontal, double vertical);
}
