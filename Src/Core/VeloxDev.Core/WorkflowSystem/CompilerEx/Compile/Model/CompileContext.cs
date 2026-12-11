using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The compile-time context: the compile identity assigned to each node during compilation.
/// <see cref="ICompileContext.Order"/> is the node's position in the plan's canonical topological order; a node
/// that is never driven (an unselected branch) has no plan entry and is not compiled.
/// </summary>
public sealed partial class CompileContext : ICompileContext, ICompileServiceHost
{
    /// <summary>The compile-scoped provider attached by the DI package; <c>null</c> when no container is used.</summary>
    public IWorkflowServiceProvider? Services { get; set; }
    /// <summary>Compile-time identity, always true (static-check phase).</summary>
    public bool IsCompilePhase => true;

    /// <summary>No edge payload at compile-time, always null.</summary>
    public object? Value => null;

    /// <summary>Sender output slot of the edge to validate; null on the identity instance held by the node itself, only filled in on edge instances constructed by the compiler.</summary>
    public ISlotComponent? Sender { get; set; }

    /// <summary>Receiver input slot of the edge to validate; null on the identity instance held by the node itself, only filled in on edge instances constructed by the compiler.</summary>
    public ISlotComponent? Receiver { get; set; }

    /// <summary>Join-point input source nodes (registered at compile-time; aggregated into a <see cref="NodeInput"/> join input when Count &gt; 1 at runtime). Null on non-join nodes.</summary>
    public IReadOnlyList<INodeComponent>? InputNodes { get; set; }

    [VeloxProperty] private int _order = -1;         // Position in the plan's canonical topological order
}
