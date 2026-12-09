using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Declares a workflow component as a candidate compilation entry.
/// </summary>
/// <remarks>
/// <para>
/// The source generator detects this interface on the component or anywhere on its base chain and emits a
/// <see cref="CompileEntryPointRegistry.Register"/> call into <see cref="IWorkflowComponent.InitializeWorkflow"/>.
/// Registration only records the instance; the compiler reads the registry's per-tree valid table instead of
/// scanning the tree by reflection.
/// </para>
/// <para>
/// <see cref="IsEntryPoint"/> is evaluated when the entry is first pending for a tree and again only after a change:
/// a <see cref="INodeComponent.Parent"/> change or an explicit
/// <see cref="CompileEntryPointRegistry.NotifyChangedAsync"/> call. Returning <see langword="false"/> keeps the
/// component registered but removes it from the tree's valid table.
/// </para>
/// </remarks>
public interface ICompileEntryPoint
{
    /// <summary>Whether this component is an entry point for the current compilation.</summary>
    /// <remarks>
    /// Call <see cref="CompileEntryPointRegistry.NotifyChangedAsync"/> from the component when the result can change
    /// without a parent change; the registry caches the result and does not poll it on every compile.
    /// </remarks>
    Task<bool> IsEntryPoint();
}
