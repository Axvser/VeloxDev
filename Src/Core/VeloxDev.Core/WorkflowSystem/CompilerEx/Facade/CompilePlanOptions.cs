using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Plan-compilation tuning values for the plan-oriented compiler seam.
/// </summary>
/// <remarks>
/// This record is additive to <see cref="CompileOptions"/> and is used by <see cref="IPlanCompiler"/>. Leaving
/// <see cref="RequestedMode"/> <see langword="null"/> analyzes the graph; setting <see cref="GraphMode.Pnfj"/>
/// requests the legacy structured fast path.
/// </remarks>
public sealed record CompilePlanOptions
{
    /// <summary>The requested mode; <see langword="null"/> analyzes the graph and chooses the smallest mode.</summary>
    public GraphMode? RequestedMode { get; init; }

    /// <summary>When <see langword="false"/>, a cycle with no finite bound is a compile error.</summary>
    public bool AllowUnboundedCycles { get; init; }

    /// <summary>When <see langword="true"/>, an irreducible cyclic component is a compile error instead of a flat fallback.</summary>
    public bool RejectIrreducibleLoops { get; init; }

    /// <summary>The iteration cap applied to a loop region that does not declare its own.</summary>
    public int DefaultMaxLoopIterations { get; init; } = 1000;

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

    /// <summary>Overrides the compile-time route key query.</summary>
    public Func<INodeComponent, Task<object?>>? RouteKeyResolver { get; init; }

    /// <summary>Called on every <see cref="CompileContext"/> before the compiler uses it.</summary>
    public Action<CompileContext>? ConfigureContext { get; init; }
}
