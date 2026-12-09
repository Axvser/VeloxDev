using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>The binding phase of one workflow component.</summary>
public enum GraphBindingPhase
{
    /// <summary>No graph host has been offered yet.</summary>
    Unbound = 0,

    /// <summary>A graph host is currently effective.</summary>
    Bound = 1,

    /// <summary>A graph host was bound and has since been removed.</summary>
    Detached = 2,
}
