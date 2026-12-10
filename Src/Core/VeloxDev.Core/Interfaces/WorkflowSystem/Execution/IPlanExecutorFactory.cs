namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Creates the <see cref="IPlanExecutor"/> used for one run scope.
/// </summary>
/// <remarks>
/// The factory keeps the run scope free of concrete construction. A host may register its own implementation;
/// the default factory is supplied by the runtime package.
/// </remarks>
public interface IPlanExecutorFactory
{
    /// <summary>Creates an executor bound to <paramref name="driver"/>.</summary>
    /// <param name="driver">The node driver the executor should use.</param>
    /// <returns>An executor.</returns>
    IPlanExecutor Create(INodeDriver driver);
}
