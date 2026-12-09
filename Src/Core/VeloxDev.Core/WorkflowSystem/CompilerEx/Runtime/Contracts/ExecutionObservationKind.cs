using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>One thing a compiled run did, in the order it did it.</summary>
public enum ExecutionObservationKind
{
    /// <summary>The run began. <see cref="ExecutionObservation.Node"/> is <c>null</c>.</summary>
    RunStarted = 0,

    /// <summary>A fan-out branch began. <see cref="ExecutionObservation.Node"/> is <c>null</c>.</summary>
    BranchStarted,

    /// <summary>A fan-out branch ended (normally, by failure, or by cancellation). <see cref="ExecutionObservation.Node"/> is <c>null</c>.</summary>
    BranchEnded,

    /// <summary>A node is about to be driven.</summary>
    NodeStarted,

    /// <summary>A node returned without throwing.</summary>
    NodeSucceeded,

    /// <summary>A node threw, or requested a redirect through <see cref="IRunLog.Error"/>.</summary>
    NodeFailed,

    /// <summary>A node is being driven again after a failure; the retry number is in the observation's detail.</summary>
    NodeRetried,

    /// <summary>The run ended. <see cref="ExecutionObservation.Node"/> is <c>null</c>.</summary>
    RunEnded,
}
