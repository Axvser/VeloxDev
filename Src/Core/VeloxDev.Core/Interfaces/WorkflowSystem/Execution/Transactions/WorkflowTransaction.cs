using System;
using System.Threading;

namespace VeloxDev.WorkflowSystem.Transactions;

/// <summary>
/// The ambient accessor for the transaction of the drive a node is running in.
/// </summary>
/// <remarks>
/// <para>
/// The driver pushes the current <see cref="ITransactionScope"/> for the duration of the node body, so a node does
/// not receive the transaction as a parameter. Use <see cref="Enlist"/> when the node requires two-phase semantics —
/// it fails loudly when no transaction is active — and <see cref="TryEnlist"/> when the node is merely
/// transaction-compatible and works without one.
/// </para>
/// <para>
/// Only explicitly enlisted resources are covered. The engine does not scan a helper, infer external effects, or
/// claim exactly-once for anything a node did not hand over here.
/// </para>
/// </remarks>
public static class WorkflowTransaction
{
    private static readonly AsyncLocal<ITransactionScope?> CurrentScope = new();

    /// <summary>The transaction of the current drive, or <see langword="null"/> when none is active.</summary>
    public static ITransactionScope? Current => CurrentScope.Value;

    /// <summary>Enrols a resource in the current transaction.</summary>
    /// <param name="resource">The resource to enrol.</param>
    /// <exception cref="InvalidOperationException">No transaction is active on this drive.</exception>
    public static void Enlist(IEnlistableResource resource)
        => (Current ?? throw new InvalidOperationException(
                "This node enrolled an external effect in a transaction, but the run has no transaction store " +
                "configured. Register an ITransactionStore and enable TransactionOptions, or use TryEnlist."))
            .Enlist(resource);

    /// <summary>Enrols a resource when a transaction is active.</summary>
    /// <param name="resource">The resource to enrol.</param>
    /// <returns><see langword="true"/> when the resource was enrolled; <see langword="false"/> when no transaction is active.</returns>
    public static bool TryEnlist(IEnlistableResource resource)
    {
        if (CurrentScope.Value is not { } scope) return false;
        scope.Enlist(resource);
        return true;
    }

    // 驱动在节点体之前压入本尝试的作用域，finally 恢复上一层：重试、并行分支各有自己的异步流。
    internal static IDisposable Push(ITransactionScope scope)
    {
        var previous = CurrentScope.Value;
        CurrentScope.Value = scope;
        return new ScopeRestore(previous);
    }

    private sealed class ScopeRestore(ITransactionScope? previous) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            CurrentScope.Value = previous;
        }
    }
}
