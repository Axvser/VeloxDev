namespace VeloxDev.WorkflowSystem;

/// <summary>
/// An <see cref="IExecutionPlan"/> that also carries the immutable engine topology built from it.
/// </summary>
/// <remarks>
/// The engine graph is derived from the plan, not archived with it. A compiled <c>GraphPlan</c> builds it after
/// construction and rebuilds it after deserialization; an executor that receives a plan without this capability
/// builds one on first use.
/// </remarks>
public interface IEngineGraphPlan
{
    /// <summary>The immutable engine topology for this plan; never <see langword="null"/> when implemented.</summary>
    EngineGraph EngineGraph { get; }
}
