using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

// 2PC 测试的二阶段资源：记录每次调用与共享调用顺序，失败注入让每个阶段都能单独炸。
internal sealed class EnlistableProbeResource : IEnlistableResource
{
    private readonly List<string> _log;

    public EnlistableProbeResource(string id, List<string>? log = null)
    {
        ResourceId = id;
        _log = log ?? [];
    }

    public string ResourceId { get; }

    public List<TransactionContext> Contexts { get; } = [];

    public int PrepareCount { get; private set; }
    public int CommitCount { get; private set; }
    public int RollbackCount { get; private set; }

    public Exception? PrepareFailure { get; set; }
    public Exception? CommitFailure { get; set; }
    public Exception? RollbackFailure { get; set; }

    public Func<TransactionContext, CancellationToken, Task>? PrepareHook { get; set; }
    public Func<TransactionContext, CancellationToken, Task>? CommitHook { get; set; }
    public Func<TransactionContext, CancellationToken, Task>? RollbackHook { get; set; }

    public async Task PrepareAsync(TransactionContext context, CancellationToken ct)
    {
        PrepareCount++;
        Contexts.Add(context);
        _log.Add("prepare:" + ResourceId);
        if (PrepareHook is { } hook) await hook(context, ct).ConfigureAwait(false);
        if (PrepareFailure is { } failure) throw failure;
    }

    public async Task CommitAsync(TransactionContext context, CancellationToken ct)
    {
        CommitCount++;
        Contexts.Add(context);
        _log.Add("commit:" + ResourceId);
        if (CommitHook is { } hook) await hook(context, ct).ConfigureAwait(false);
        if (CommitFailure is { } failure) throw failure;
    }

    public async Task RollbackAsync(TransactionContext context, CancellationToken ct)
    {
        RollbackCount++;
        Contexts.Add(context);
        _log.Add("rollback:" + ResourceId);
        if (RollbackHook is { } hook) await hook(context, ct).ConfigureAwait(false);
        if (RollbackFailure is { } failure) throw failure;
    }
}

// 记录每次 Save 时记录处于哪个状态，用来钉住写前顺序；其余行为交给内存 store。
internal sealed class RecordingTransactionStore : ITransactionStore
{
    private readonly InMemoryTransactionStore _inner = new();
    private readonly object _gate = new();

    public List<TransactionState> States { get; } = [];

    public Task SaveAsync(TransactionRecord record, CancellationToken ct)
    {
        lock (_gate) States.Add(record.State);
        return _inner.SaveAsync(record, ct);
    }

    public Task<TransactionRecord?> LoadAsync(string runId, string transactionId, CancellationToken ct)
        => _inner.LoadAsync(runId, transactionId, ct);

    public Task<IReadOnlyList<TransactionRecord>> LoadOpenAsync(string runId, CancellationToken ct)
        => _inner.LoadOpenAsync(runId, ct);

    public Task<bool> TryAcquireRecoveryLeaseAsync(string runId, TimeSpan lease, CancellationToken ct)
        => _inner.TryAcquireRecoveryLeaseAsync(runId, lease, ct);
}

// 数调用次数的重试策略：提交失败必须一次都不问它。
internal sealed class CountingRetryPolicy : INodeRetryPolicy
{
    private readonly int _maxAttempts;

    public CountingRetryPolicy(int maxAttempts)
    {
        _maxAttempts = Math.Max(1, maxAttempts);
    }

    public int Calls { get; private set; }

    public Task<TimeSpan?> NextRetryAsync(NodeFailure failure, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult<TimeSpan?>(Calls < _maxAttempts ? TimeSpan.Zero : null);
    }
}
