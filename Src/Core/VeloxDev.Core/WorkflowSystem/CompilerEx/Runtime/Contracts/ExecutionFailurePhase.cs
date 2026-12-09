using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>Where in a run a failure came from.</summary>
public enum ExecutionFailurePhase
{
    /// <summary>A node threw, or asked to redirect through <see cref="IRunLog.Error"/>.</summary>
    Node = 0,

    /// <summary>A router threw while resolving its route key at run time.</summary>
    Router,

    /// <summary>A node threw while resolving where to redirect to.</summary>
    Redirect,

    /// <summary>The run itself failed — the redirect cap, or a cancellation that ended it.</summary>
    Run,
}
