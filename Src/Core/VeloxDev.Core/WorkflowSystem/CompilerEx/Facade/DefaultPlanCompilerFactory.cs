namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The built-in <see cref="VeloxDev.WorkflowSystem.IPlanCompilerFactory"/>: creates a <see cref="CompilerViewModel"/>.
/// </summary>
/// <remarks>
/// This is the default a DI scope supplies when the host registers none. A host that wants its own compiler
/// registers a different factory in the compile scope; the workflow facade resolves the factory, never a concrete
/// compiler.
/// </remarks>
public sealed class DefaultPlanCompilerFactory : VeloxDev.WorkflowSystem.IPlanCompilerFactory
{
    /// <summary>The shared instance; the type is stateless.</summary>
    public static DefaultPlanCompilerFactory Instance { get; } = new();

    /// <inheritdoc />
    public VeloxDev.WorkflowSystem.IPlanCompiler Create() => new CompilerViewModel();
}
