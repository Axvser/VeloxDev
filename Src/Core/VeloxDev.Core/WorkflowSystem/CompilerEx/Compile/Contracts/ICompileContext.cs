using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The compile-time identity context interface. Implemented by <see cref="CompileContext"/>; the authoritative
/// copy is held by the compiled graph (<see cref="CompiledGraph.TryGetCompileInfo"/>), and
/// The <see cref="PipelineObservationKind.NodeCompiled"/> observation carries a snapshot as an optional notification.
/// </summary>
public interface ICompileContext : IAccessContext
{
    /// <summary>Compile-time fixed execution order.</summary>
    int Order { get; set; }

    /// <summary>
    /// Join-point input source nodes. When Count &gt; 1, the runtime aggregates each upstream output into a
    /// <see cref="NodeInput"/> join input; null on single-input nodes.
    /// </summary>
    IReadOnlyList<INodeComponent>? InputNodes { get; set; }
}
