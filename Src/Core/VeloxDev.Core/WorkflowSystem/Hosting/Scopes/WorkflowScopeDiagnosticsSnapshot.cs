using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem;


/// <summary>Debug-only counters for workflow service scopes. They never affect execution.</summary>
public readonly record struct WorkflowScopeDiagnosticsSnapshot(
    long ApplicationCreated,
    long ApplicationDisposed,
    long GraphCreated,
    long GraphDisposed,
    long RuntimeCreated,
    long RuntimeDisposed,
    long CompileCreated,
    long CompileDisposed)
{
    /// <summary>Scopes created but not disposed.</summary>
    public long Live => (ApplicationCreated - ApplicationDisposed)
        + (GraphCreated - GraphDisposed)
        + (RuntimeCreated - RuntimeDisposed)
        + (CompileCreated - CompileDisposed);
}
