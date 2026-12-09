using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>
/// One observation, in the shape the run's own events already take in this library: a kind, what it was about, and
/// a short detail — rather than one method per kind, so a new kind does not break an existing observer.
/// </summary>
/// <param name="Kind">What happened.</param>
/// <param name="Node">The node this is about, or <c>null</c> for a run- or branch-level observation.</param>
/// <param name="Detail">Free-form context: a failure message, a retry counter, a branch key.</param>
/// <param name="Attempt">
/// The run's attempt number — the same value <see cref="ITaskContext.Attempt"/> carries, i.e. which pass over
/// the graph this is. A retry is <b>not</b> a new attempt and does not move it.
/// </param>
/// <param name="Elapsed">How long the step took, where that is meaningful.</param>
public readonly record struct ExecutionObservation(
    ExecutionObservationKind Kind,
    INodeComponent? Node,
    string? Detail,
    int Attempt,
    TimeSpan Elapsed);
