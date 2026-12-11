using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// An in-process <see cref="ITransactionStore"/>; the store the runtime tests and single-process hosts use.
/// </summary>
/// <remarks>
/// Records are copied on write and on read, so a caller that keeps mutating its scope cannot change what the store
/// has already accepted. The recovery lease is an in-memory expiry stamp: it never protects against a second
/// process, which is what the durable file store is for.
/// </remarks>
public sealed class InMemoryTransactionStore : ITransactionStore, ITransactionRecoveryLease
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<string, TransactionRecord>> _runs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _leases = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task SaveAsync(TransactionRecord record, CancellationToken ct)
    {
        if (record is null) throw new ArgumentNullException(nameof(record));
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var runId = record.RunId ?? string.Empty;
            if (!_runs.TryGetValue(runId, out var transactions))
            {
                transactions = new Dictionary<string, TransactionRecord>(StringComparer.Ordinal);
                _runs[runId] = transactions;
            }

            transactions[record.TransactionId] = Clone(record);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<TransactionRecord?> LoadAsync(string runId, string transactionId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_runs.TryGetValue(runId ?? string.Empty, out var transactions) &&
                transactions.TryGetValue(transactionId ?? string.Empty, out var record))
            {
                return Task.FromResult<TransactionRecord?>(Clone(record));
            }
        }

        return Task.FromResult<TransactionRecord?>(null);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TransactionRecord>> LoadOpenAsync(string runId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var open = new List<TransactionRecord>();
        lock (_gate)
        {
            if (_runs.TryGetValue(runId ?? string.Empty, out var transactions))
            {
                foreach (var record in transactions.Values)
                {
                    if (IsOpen(record.State)) open.Add(Clone(record));
                }
            }
        }

        return Task.FromResult<IReadOnlyList<TransactionRecord>>(open);
    }

    /// <inheritdoc />
    public Task<bool> TryAcquireRecoveryLeaseAsync(string runId, TimeSpan lease, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = runId ?? string.Empty;
        var now = DateTime.UtcNow;

        lock (_gate)
        {
            if (_leases.TryGetValue(key, out var expires) && expires > now) return Task.FromResult(false);
            _leases[key] = now + (lease < TimeSpan.Zero ? TimeSpan.Zero : lease);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task ReleaseRecoveryLeaseAsync(string runId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate) _leases.Remove(runId ?? string.Empty);
        return Task.CompletedTask;
    }

    // 终态只有回滚完成 / 失败 / 放弃；Committed 仍要能被找到，回放才知道这次驱动已经做过。
    private static bool IsOpen(TransactionState state)
        => state is not (TransactionState.RolledBack or TransactionState.Failed or TransactionState.Abandoned);

    private static TransactionRecord Clone(TransactionRecord source)
    {
        var clone = new TransactionRecord
        {
            FormatVersion = source.FormatVersion,
            TransactionId = source.TransactionId,
            RunId = source.RunId,
            IdempotencyKey = source.IdempotencyKey,
            NodeKey = source.NodeKey,
            Order = source.Order,
            RegionPath = source.RegionPath,
            Iteration = source.Iteration,
            PassEpoch = source.PassEpoch,
            State = source.State,
            Result = source.Result,
            HasResult = source.HasResult,
            Diagnostic = source.Diagnostic,
            CreatedUtc = source.CreatedUtc,
            UpdatedUtc = source.UpdatedUtc,
            Attempt = source.Attempt,
            Resources = new List<TransactionResourceRecord>(source.Resources.Count),
        };

        foreach (var resource in source.Resources)
        {
            clone.Resources.Add(new TransactionResourceRecord
            {
                ResourceId = resource.ResourceId,
                PrepareOrder = resource.PrepareOrder,
            });
        }

        return clone;
    }
}
