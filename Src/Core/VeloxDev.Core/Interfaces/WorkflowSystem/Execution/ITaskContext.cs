namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The runtime base context: the minimal state every node receives while a compiled run drives it.
/// Compile-time identities use <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.ICompileContext"/> instead;
/// the two only share <see cref="IAccessContext"/>.
/// </summary>
public interface ITaskContext : IAccessContext
{
    /// <summary>Writable chained payload; the engine writes each node's return value back for the next node.</summary>
    new object? Data { get; set; }

    /// <summary>The current pass over the graph; a retry does not change it.</summary>
    int Attempt { get; set; }

    /// <summary>The compile-time fixed order of the node being driven, or -1 when there is none.</summary>
    int CurrentOrder { get; set; }

    /// <summary>Run status string (Idle/Running/Completed/Stopped).</summary>
    string Status { get; set; }
}
