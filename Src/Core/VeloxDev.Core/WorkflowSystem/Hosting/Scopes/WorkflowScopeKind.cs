using System;

namespace VeloxDev.WorkflowSystem;


/// <summary>The scope a workflow service provider represents.</summary>
public enum WorkflowScopeKind
{
    /// <summary>The process-wide application scope.</summary>
    Application = 0,

    /// <summary>One workflow tree/graph.</summary>
    Graph,

    /// <summary>One compiled run.</summary>
    Runtime,

    /// <summary>One compilation.</summary>
    Compile,
}
