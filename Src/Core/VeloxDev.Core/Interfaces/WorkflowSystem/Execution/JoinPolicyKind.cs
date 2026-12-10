using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The built-in join behaviors a <see cref="NodePlan"/> may select.
/// </summary>
/// <remarks>
/// A plan resolves the kind at compile time. The executor maps it to an <see cref="IJoinPolicy"/>, unless a
/// graph- or run-scoped policy overrides the built-in implementation.
/// </remarks>
public enum JoinPolicyKind
{
    /// <summary>Drive when the single incoming edge arrives; the usual chain behavior.</summary>
    Single = 0,

    /// <summary>Drive when every incoming edge has arrived or is dead.</summary>
    WaitAll = 1,

    /// <summary>Drive when every edge activated for this token has arrived or is dead.</summary>
    WaitAllActive = 2,

    /// <summary>Drive on the first arrival; later arrivals are merged or ignored.</summary>
    WaitAny = 3,
}
