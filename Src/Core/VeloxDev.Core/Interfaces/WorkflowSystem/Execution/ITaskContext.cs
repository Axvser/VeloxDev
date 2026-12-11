
namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The runtime base context: the minimal state every node receives while a compiled run drives it.
/// Compile-time identities use <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.ICompileContext"/> instead;
/// the two only share <see cref="IAccessContext"/>.
/// </summary>
public interface ITaskContext : IAccessContext
{
    /// <summary>
    /// The node's complete input for this drive. It carries the chain value as a single arrival, a join's active
    /// arrivals, or an entry seed; a node reads it instead of a bare payload.
    /// </summary>
    /// <remarks>
    /// Read-only on this contract: the engine prepares each delivery and writes it through
    /// <see cref="IInputSettable"/>. A custom <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.IRuntimeContext"/>
    /// must implement <see cref="IInputSettable"/> when it wants the engine to drive it.
    /// </remarks>
    NodeInput Input { get; }

    /// <summary>The current pass over the graph; a retry does not change it.</summary>
    int Attempt { get; set; }

    /// <summary>The compile-time fixed order of the node being driven, or -1 when there is none.</summary>
    int CurrentOrder { get; set; }

    /// <summary>Run status string (Idle/Running/Completed/Stopped).</summary>
    string Status { get; set; }
}
