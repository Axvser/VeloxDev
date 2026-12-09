namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Optional capability of a node's Helper: move the node by a view-space delta given as two numbers.
/// </summary>
/// <remarks>
/// <para>
/// The per-drag delta used to arrive as a fresh <see cref="Offset"/> through <c>MoveCommand.Execute</c>. A command
/// accepts its parameter by reference and a queued execution reads it later, so reusing one <see cref="Offset"/>
/// across moves cannot be proven safe. This capability takes the delta as two values copied at the call instead:
/// the second move cannot observe a later mutation of the caller's numbers.
/// </para>
/// <para>
/// A helper that does not implement it keeps using <c>MoveCommand.Execute(Offset)</c>.
/// </para>
/// </remarks>
public interface INodeDeltaMove
{
    /// <summary>Moves the node by <paramref name="horizontal"/>/<paramref name="vertical"/>, then marks the tree dirty.</summary>
    /// <param name="horizontal">The view-space x delta.</param>
    /// <param name="vertical">The view-space y delta.</param>
    void MoveBy(double horizontal, double vertical);
}
