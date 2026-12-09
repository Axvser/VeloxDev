using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


/// <summary>The tree helper's scope facade: graph provider plus the handlers resolved from it.</summary>
public interface IWorkflowScopeHost : IGraphServiceHost
{
    /// <summary>The handler sets resolved from the graph scope.</summary>
    WorkflowScopeHandlers Handlers { get; }

    /// <summary>Resolves handler sets from a run/compile provider, cached by provider identity.</summary>
    WorkflowScopeHandlers Resolve(IWorkflowServiceProvider provider);

    /// <summary>Raised after the effective graph scope changed.</summary>
    event EventHandler? Changed;
}
