namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Optional capability of a node's Helper: it raises <c>Moving</c>/<c>Moved</c> from one argument instance, and says
/// whether anyone is listening.
/// </summary>
/// <remarks>
/// <para>
/// A move used to build two <see cref="NodeMoveEventArgs"/> — one per phase — plus a handle even when nothing
/// subscribed. A helper that implements this interface lets <c>StandardMove(component, dx, dy)</c>
/// build one argument, raise both phases with it, and skip the whole event shape when
/// <see cref="HasMoveSubscribers"/> is <see langword="false"/>.
/// </para>
/// <para>
/// The single instance is per move, not pooled: a subscriber that keeps <see cref="NodeMoveEventArgs.From"/> to undo
/// later keeps the values of that move, exactly as before. Only the duplication between the two phases is removed.
/// </para>
/// <para>
/// Separate from <see cref="INodeEvents"/> so an existing helper is not forced to implement it; a helper that only
/// implements <see cref="INodeEvents"/> keeps the old two-argument path.
/// </para>
/// </remarks>
public interface INodeMoveEvents
{
    /// <summary>Whether <c>Moving</c> or <c>Moved</c> has at least one subscriber.</summary>
    bool HasMoveSubscribers { get; }

    /// <summary>Raises <c>Moving</c> with <paramref name="args"/>.</summary>
    void RaiseMoving(NodeMoveEventArgs args);

    /// <summary>Raises <c>Moved</c> with the same <paramref name="args"/> the moving phase used.</summary>
    void RaiseMoved(NodeMoveEventArgs args);
}
