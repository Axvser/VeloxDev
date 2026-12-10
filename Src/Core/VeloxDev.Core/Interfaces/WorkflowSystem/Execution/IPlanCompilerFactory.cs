namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Creates the <see cref="IPlanCompiler"/> used for one compilation scope.
/// </summary>
/// <remarks>
/// The factory keeps the compile scope free of concrete construction. A host may register its own implementation;
/// the default factory is supplied by the runtime package.
/// </remarks>
public interface IPlanCompilerFactory
{
    /// <summary>Creates a compiler instance for a single compilation.</summary>
    /// <returns>A compiler.</returns>
    IPlanCompiler Create();
}
