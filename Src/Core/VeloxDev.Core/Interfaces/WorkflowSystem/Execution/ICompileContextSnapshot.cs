using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>A component that exposes the last compile identity snapshot it received.</summary>
/// <remarks>
/// The compiler does not read this property. It exists for hosts, tools and demos that want to display the
/// identity without subscribing to the <see cref="PipelineObservationKind.NodeCompiled"/> observation.
/// </remarks>
public interface ICompileContextSnapshot
{
    /// <summary>The last compile identity snapshot, or <see langword="null"/> when the node was not compiled.</summary>
    ICompileContext? CompileContext { get; }
}
