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

/// <summary>Counts scope creation/disposal so a host can diagnose leaked graph, run or compile scopes.</summary>
public static class WorkflowScopeDiagnostics
{
    private static readonly long[] Created = new long[4];
    private static readonly long[] Disposed = new long[4];

    /// <summary>An immutable snapshot of the counters.</summary>
    public static WorkflowScopeDiagnosticsSnapshot Snapshot => new(
        Read(WorkflowScopeKind.Application, Created), Read(WorkflowScopeKind.Application, Disposed),
        Read(WorkflowScopeKind.Graph, Created), Read(WorkflowScopeKind.Graph, Disposed),
        Read(WorkflowScopeKind.Runtime, Created), Read(WorkflowScopeKind.Runtime, Disposed),
        Read(WorkflowScopeKind.Compile, Created), Read(WorkflowScopeKind.Compile, Disposed));

    /// <summary>Resets every counter. Intended for tests and diagnostic endpoints.</summary>
    public static void Reset()
    {
        for (var i = 0; i < Created.Length; i++)
        {
            Interlocked.Exchange(ref Created[i], 0);
            Interlocked.Exchange(ref Disposed[i], 0);
        }
    }

    internal static void OnCreated(WorkflowScopeKind kind) => Interlocked.Increment(ref Created[(int)kind]);
    internal static void OnDisposed(WorkflowScopeKind kind) => Interlocked.Increment(ref Disposed[(int)kind]);

    private static long Read(WorkflowScopeKind kind, long[] values) => Interlocked.Read(ref values[(int)kind]);
}
