using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The built-in <see cref="IPlanExecutorFactory"/>: creates a <see cref="GeneralGraphExecutor"/> bound to the driver.
/// </summary>
/// <remarks>
/// The runtime facade resolves this factory when the run scope registers no <see cref="IPlanExecutor"/>. A host may
/// replace either the executor or the factory; the executor always receives the run's <see cref="INodeDriver"/>.
/// </remarks>
public sealed class DefaultPlanExecutorFactory : IPlanExecutorFactory
{
    /// <summary>The shared instance; the type is stateless.</summary>
    public static DefaultPlanExecutorFactory Instance { get; } = new();

    /// <inheritdoc />
    public IPlanExecutor Create(INodeDriver driver) => new GeneralGraphExecutor(driver);
}
