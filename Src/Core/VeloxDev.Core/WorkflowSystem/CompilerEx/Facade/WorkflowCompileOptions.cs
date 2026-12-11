using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Compilation tuning values for the one plan pipeline.
/// </summary>
/// <remarks>
/// Leaving <see cref="RequestedMode"/> <see langword="null"/> analyzes the graph and emits the detected mode's
/// plan; setting <see cref="GraphMode.Pnfj"/> asks for a plan in PNFJ mode.
/// </remarks>
public sealed record WorkflowCompileOptions
{
    /// <summary>The requested mode; <see langword="null"/> analyzes the graph and chooses the smallest mode.</summary>
    public GraphMode? RequestedMode { get; init; }

    /// <summary>When <see langword="false"/>, a cycle with no finite bound is a compile error.</summary>
    public bool AllowUnboundedCycles { get; init; }

    /// <summary>The iteration cap applied to a loop region that does not declare its own.</summary>
    public int MaxLoopIterations { get; init; } = 8;

    /// <summary>
    /// Bounds the number of nodes the series-parallel reduction analyzes; <c>0</c> means unlimited. A larger topology
    /// is reported as not series-parallel with <see cref="PlanDiagnosticCodes.SeriesParallelLimitExceeded"/> instead of
    /// being reduced.
    /// </summary>
    public int MaxAnalyzedNodes { get; init; }

    /// <summary>Resolves a join policy for a node, given its incoming sources.</summary>
    public Func<INodeComponent, IReadOnlyList<INodeComponent>, JoinPolicyKind>? JoinPolicyResolver { get; init; }

    /// <summary>Resolves the loop policy for a loop header.</summary>
    public Func<INodeComponent, LoopPolicyOptions>? LoopPolicyResolver { get; init; }

    /// <summary>Overrides the compile-time route key query; a value set on <see cref="CompilePlanRequest"/> for one call wins.</summary>
    public Func<INodeComponent, Task<object?>>? RouteKeyResolver { get; init; }

    /// <summary>Called on every <see cref="CompileContext"/> before the compiler uses it; a value set on <see cref="CompilePlanRequest"/> for one call wins.</summary>
    public Action<CompileContext>? ConfigureContext { get; init; }
}
