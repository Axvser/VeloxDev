using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A live view of a general plan's execution state, for observation and diagnostics.
/// </summary>
/// <remarks>
/// The runtime context implements this view. Adding it as a separate contract keeps the shared context interfaces
/// free of plan-specific members, so external implementations keep compiling.
/// </remarks>
public interface IPlanRuntimeState
{
    /// <summary>The plan being driven.</summary>
    IExecutionPlan Plan { get; }

    /// <summary>The tokens currently waiting in the run.</summary>
    ITokenBag Tokens { get; }

    /// <summary>The completed iteration count per <see cref="LoopRegion.Id"/>.</summary>
    IReadOnlyDictionary<int, int> LoopIterations { get; }

    /// <summary>Reads the current activation state of <paramref name="node"/>.</summary>
    /// <param name="node">A node of the plan.</param>
    /// <returns>The node's activation state.</returns>
    NodeActivationState GetNodeState(INodeComponent node);
}
