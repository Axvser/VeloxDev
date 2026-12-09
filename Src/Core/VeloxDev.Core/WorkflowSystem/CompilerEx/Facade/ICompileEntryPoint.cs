using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Declares a workflow component as a candidate compilation entry.
/// </summary>
/// <remarks>
/// <para>
/// The source generator detects this interface on the component or anywhere on its base chain and emits a
/// <see cref="CompileEntryPointRegistry.Register"/> call into <see cref="IWorkflowComponent.InitializeWorkflow"/>,
/// so the compiler reads live instances from the registry instead of scanning the tree by reflection.
/// </para>
/// <para>
/// <see cref="IsEntryPoint"/> is evaluated per compilation: returning <see langword="false"/> keeps the component
/// registered while excluding it from this compile.
/// </para>
/// </remarks>
public interface ICompileEntryPoint
{
    /// <summary>Whether this component is an entry point for the current compilation.</summary>
    Task<bool> IsEntryPoint();
}
