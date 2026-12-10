namespace VeloxDev.WorkflowSystem;

/// <summary>Marks a workflow component as a candidate compilation entry.</summary>
/// <remarks>
/// <para>
/// The source generator detects this interface on the component or anywhere on its base chain and emits a
/// <see cref="CompileEntryPointRegistry.Register"/> call into <see cref="IWorkflowComponent.InitializeWorkflow"/>.
/// Registration only records the instance; the compiler reads the registry's per-tree open table instead of
/// scanning the tree by reflection.
/// </para>
/// <para>
/// The entry state is explicit and defaults to closed. Call
/// <see cref="CompileEntryPointExtensions.OpenEntryPoint"/> when the component becomes a valid entry and
/// <see cref="CompileEntryPointExtensions.CloseEntryPoint"/> when it stops being one. A
/// <see cref="INodeComponent.Parent"/> change moves the state to the new tree without changing it.
/// </para>
/// </remarks>
public interface ICompileEntryPoint
{
}
