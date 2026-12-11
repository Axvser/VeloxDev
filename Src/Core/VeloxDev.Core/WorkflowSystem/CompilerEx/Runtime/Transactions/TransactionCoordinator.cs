using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The engine's two-phase coordinator: it drives the write-ahead record and calls the enlisted resources in order.
/// </summary>
/// <remarks>
/// <para>
/// Prepare and commit run in enlistment order; rollback runs in reverse. The durable decision is the record's
/// transition to <see cref="TransactionState.Committing"/> — before it a failure rolls back, after it a failure
/// leaves the record undecided-toward-commit and is reported as
/// <see cref="TransactionCommitException.DecisionRecorded"/>.
/// </para>
/// <para>
/// Resource calls are bounded by <see cref="TransactionOptions.CallTimeout"/>. Enlistment is persisted when the
/// transaction leaves <see cref="TransactionState.Open"/>, not per <see cref="ITransactionScope.Enlist"/> call: the
/// contract's enlist method is synchronous and cannot await a store write.
/// </para>
/// </remarks>
public sealed class TransactionCoordinator : ITransactionCoordinator
{
    private readonly ITransactionStore _store;
    private readonly TransactionOptions _options;
    private readonly ITransactionResourceResolver? _resources;

    /// <summary>Creates a coordinator over a store.</summary>
    /// <param name="store">The durable record store.</param>
    /// <param name="options">The call timeouts; <see langword="null"/> uses the defaults.</param>
    /// <param name="resources">
    /// Recreates the resources an earlier process enlisted; without it, recovery can finish a record that enlisted
    /// nothing but refuses one that names a resource it cannot address.
    /// </param>
    public TransactionCoordinator(
        ITransactionStore store,
        TransactionOptions? options = null,
        ITransactionResourceResolver? resources = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = options ?? new TransactionOptions();
        _resources = resources;
    }

    /// <inheritdoc />
    public async Task<ITransactionScope> BeginAsync(TransactionCoordinates coordinates, CancellationToken ct)
    {
        var runId = coordinates.RunId ?? string.Empty;
        var key = coordinates.IdempotencyKey ?? string.Empty;
        var existing = await _store.LoadOpenAsync(runId, ct).ConfigureAwait(false);

        TransactionRecord? replay = null;
        var attempt = 1;
        foreach (var record in existing)
        {
            if (!string.Equals(record.IdempotencyKey, key, StringComparison.Ordinal)) continue;
            attempt++;

            if (record.State == TransactionState.Committed)
            {
                replay = record;
                break;
            }

            if (record.State == TransactionState.Committing)
            {
                // 决策已写但资源没提交完：能取回已登记的资源时把它推完再回放；
                // 取不回就无法安全推进，仍按「决策已记录」拒绝，交给恢复。
                if (await TryFinishCommitAsync(record).ConfigureAwait(false))
                {
                    replay = record;
                    break;
                }

                throw new TransactionCommitException(
                    true,
                    $"A commit decision is already recorded for '{key}'; recovery must finish it before a new attempt starts.");
            }

            // 上一次停在决策之前：没有可重放的提交，标记回滚后另起一次尝试。
            record.State = TransactionState.RolledBack;
            record.Diagnostic = "Superseded by a new attempt before the commit decision.";
            record.UpdatedUtc = DateTime.UtcNow;
            await _store.SaveAsync(record, ct).ConfigureAwait(false);
        }

        if (replay is not null) return new TransactionScope(replay, null, isReplay: true);

        var now = DateTime.UtcNow;
        var transactionId = key + ":" + attempt.ToString(CultureInfo.InvariantCulture) + ":" + Guid.NewGuid().ToString("N");
        var fresh = new TransactionRecord
        {
            TransactionId = transactionId,
            RunId = runId,
            IdempotencyKey = key,
            NodeKey = coordinates.NodeKey ?? string.Empty,
            Order = coordinates.Order,
            RegionPath = coordinates.RegionPath ?? string.Empty,
            Iteration = coordinates.Iteration,
            PassEpoch = coordinates.PassEpoch,
            State = TransactionState.Open,
            CreatedUtc = now,
            UpdatedUtc = now,
            Attempt = attempt,
        };

        await _store.SaveAsync(fresh, ct).ConfigureAwait(false);
        return new TransactionScope(fresh, [], isReplay: false);
    }

    /// <inheritdoc />
    public async Task CommitAsync(ITransactionScope scope, CancellationToken ct)
    {
        var transaction = Require(scope);
        if (transaction.IsReplay) return;

        var record = transaction.Record;
        switch (record.State)
        {
            case TransactionState.Committed:
                return;

            case TransactionState.Committing:
                // 恢复路径：决策已写，重试资源提交，绝不回滚。
                await CommitResourcesAsync(transaction, isRecovery: true, CancellationToken.None).ConfigureAwait(false);
                return;

            case TransactionState.RolledBack:
            case TransactionState.Failed:
            case TransactionState.Abandoned:
                throw new InvalidOperationException(
                    $"Transaction '{record.TransactionId}' is {record.State} and cannot be committed.");
        }

        record.State = TransactionState.Preparing;
        record.UpdatedUtc = DateTime.UtcNow;
        await _store.SaveAsync(record, ct).ConfigureAwait(false);

        var prepared = new List<IEnlistableResource>(transaction.Resources.Count);
        try
        {
            foreach (var resource in transaction.Resources)
            {
                await CallAsync(token => resource.PrepareAsync(ContextOf(transaction, isRecovery: false), token), ct)
                    .ConfigureAwait(false);
                prepared.Add(resource);
            }

            // 决策写入之前仍可回滚：取消在这里生效。
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await RollbackResourcesAsync(record, prepared, CancellationToken.None).ConfigureAwait(false);
            record.State = TransactionState.RolledBack;
            record.Diagnostic = "The caller cancelled before the commit decision.";
            record.UpdatedUtc = DateTime.UtcNow;
            await _store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            await RollbackResourcesAsync(record, prepared, CancellationToken.None).ConfigureAwait(false);
            record.State = TransactionState.RolledBack;
            record.Diagnostic = ex.Message;
            record.UpdatedUtc = DateTime.UtcNow;
            await _store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);
            throw new TransactionPrepareException(
                $"Preparing transaction '{record.TransactionId}' failed; its prepared resources were rolled back. {ex.Message}",
                ex);
        }

        if (transaction.HasResult)
        {
            record.Result = transaction.Result;
            record.HasResult = true;
        }

        // Prepared 与 Committing 用 None 落盘：决策一旦开始写，调用方的取消不该把它写一半。
        record.State = TransactionState.Prepared;
        record.UpdatedUtc = DateTime.UtcNow;
        await _store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);

        record.State = TransactionState.Committing;
        record.UpdatedUtc = DateTime.UtcNow;
        await _store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);

        await CommitResourcesAsync(transaction, isRecovery: false, CancellationToken.None).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RollbackAsync(ITransactionScope scope, CancellationToken ct)
    {
        var transaction = Require(scope);
        var record = transaction.Record;

        if (record.State is TransactionState.Committing or TransactionState.Committed)
        {
            throw new TransactionDecisionRecordedException(
                $"Transaction '{record.TransactionId}' already recorded a commit decision; only a compensator can reverse its effect.");
        }

        if (record.State is TransactionState.RolledBack or TransactionState.Failed or TransactionState.Abandoned)
            return;

        record.State = TransactionState.RollbackRequested;
        record.UpdatedUtc = DateTime.UtcNow;
        await _store.SaveAsync(record, ct).ConfigureAwait(false);

        var resources = new List<IEnlistableResource>(transaction.Resources);
        await RollbackResourcesAsync(record, resources, CancellationToken.None).ConfigureAwait(false);

        record.State = TransactionState.RolledBack;
        record.UpdatedUtc = DateTime.UtcNow;
        await _store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<TransactionRecoveryReport> RecoverAsync(string runId, CancellationToken ct)
    {
        var key = runId ?? string.Empty;

        // 同一个 run 只能有一个恢复者：第二个进程若也来推资源，会把同一笔外部效果提交两次。
        if (!await _store.TryAcquireRecoveryLeaseAsync(key, _options.RecoveryLease, ct).ConfigureAwait(false))
        {
            throw new TransactionRecoveryLeaseException(
                $"Run '{key}' is already being recovered by another caller; refusing to start a second recovery.");
        }

        try
        {
            var records = await _store.LoadOpenAsync(key, ct).ConfigureAwait(false);
            var committed = new List<TransactionRecord>();
            var rolledBack = new List<TransactionRecord>();

            foreach (var record in records)
            {
                switch (record.State)
                {
                    case TransactionState.Committed:
                        // 终态证据：不再碰资源，只让合并把它的产物补进检查点。
                        committed.Add(record);
                        break;

                    case TransactionState.Committing:
                        // 决策已写：推完提交，绝不回滚。
                        await RecoverCommitAsync(record).ConfigureAwait(false);
                        committed.Add(record);
                        break;

                    case TransactionState.RollbackRequested:
                    case TransactionState.Prepared:
                    case TransactionState.Preparing:
                    case TransactionState.Open:
                        // 决策之前：逆序回滚；资源契约要求容忍「还没 prepare」。
                        await RecoverRollbackAsync(record, ct).ConfigureAwait(false);
                        rolledBack.Add(record);
                        break;

                    default:
                        break;   // RolledBack / Failed / Abandoned：终态，忽略
                }
            }

            return new TransactionRecoveryReport(committed, rolledBack);
        }
        finally
        {
            // 租约只护住恢复本身；不释放会让本进程下一次启动在同一 TTL 内被自己挡住。
            if (_store is ITransactionRecoveryLease lease)
                await lease.ReleaseRecoveryLeaseAsync(key, CancellationToken.None).ConfigureAwait(false);
        }
    }

    // 恢复路径的提交：决策已写，资源调用一律用 None；失败保持 Committing，报告给调用方按运行失败收尾。
    private async Task RecoverCommitAsync(TransactionRecord record)
    {
        var resources = ResolveResources(record);
        await CommitRecordAsync(record, resources, isRecovery: true, CancellationToken.None).ConfigureAwait(false);
    }

    // 恢复路径的回滚：先落 RollbackRequested，再逆序调用；任一资源撤不回来就保留状态并拒绝继续。
    private async Task RecoverRollbackAsync(TransactionRecord record, CancellationToken ct)
    {
        var resources = ResolveResources(record);

        record.State = TransactionState.RollbackRequested;
        record.UpdatedUtc = DateTime.UtcNow;
        await _store.SaveAsync(record, ct).ConfigureAwait(false);

        var failed = false;
        string? diagnostic = null;
        for (var i = resources.Count - 1; i >= 0; i--)
        {
            var resource = resources[i];
            try
            {
                await CallAsync(token => resource.RollbackAsync(ContextOf(record, isRecovery: true), token), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failed = true;
                diagnostic = ex.Message;
            }
        }

        if (failed)
        {
            record.Diagnostic = diagnostic;
            record.UpdatedUtc = DateTime.UtcNow;
            await _store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);
            throw new TransactionRecoveryException(
                $"Rolling back transaction '{record.TransactionId}' failed; the record stays RollbackRequested. {diagnostic}");
        }

        record.State = TransactionState.RolledBack;
        record.UpdatedUtc = DateTime.UtcNow;
        await _store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);
    }

    // 已记录的决策能否在本进程里推完：只有资源都可取回才安全，否则交给下一次恢复。
    private async Task<bool> TryFinishCommitAsync(TransactionRecord record)
    {
        IReadOnlyList<IEnlistableResource> resources;
        try
        {
            resources = ResolveResources(record);
        }
        catch (TransactionRecoveryException)
        {
            return false;
        }

        try
        {
            // 决策已经落盘：这次推完不能用调用方的取消令牌中途打断。
            await CommitRecordAsync(record, resources, isRecovery: true, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (TransactionCommitException)
        {
            return false;
        }
    }

    // 按登记顺序取回资源；记录里有资源但宿主给不出，恢复就不能假装这笔事务已经处理完。
    private IReadOnlyList<IEnlistableResource> ResolveResources(TransactionRecord record)
    {
        if (record.Resources.Count == 0) return Array.Empty<IEnlistableResource>();

        if (_resources is null)
        {
            throw new TransactionRecoveryException(
                $"Transaction '{record.TransactionId}' enlisted {record.Resources.Count} resource(s), " +
                "but no ITransactionResourceResolver is configured; recovery cannot address them.");
        }

        var ordered = new List<TransactionResourceRecord>(record.Resources);
        ordered.Sort(static (left, right) => left.PrepareOrder.CompareTo(right.PrepareOrder));

        var resolved = new List<IEnlistableResource>(ordered.Count);
        foreach (var entry in ordered)
        {
            var resource = _resources.Resolve(entry.ResourceId);
            if (resource is null)
            {
                throw new TransactionRecoveryException(
                    $"Transaction '{record.TransactionId}' enlisted resource '{entry.ResourceId}', " +
                    "but the resolver could not recreate it; recovery refuses to guess.");
            }

            resolved.Add(resource);
        }

        return resolved;
    }

    // 提交阶段：决策已经写入，资源调用一律用 None；失败留给恢复重试。
    private async Task CommitResourcesAsync(TransactionScope transaction, bool isRecovery, CancellationToken ct)
        => await CommitRecordAsync(transaction.Record, transaction.Resources, isRecovery, ct).ConfigureAwait(false);

    private async Task CommitRecordAsync(
        TransactionRecord record, IReadOnlyList<IEnlistableResource> resources, bool isRecovery, CancellationToken ct)
    {
        try
        {
            foreach (var resource in resources)
            {
                await CallAsync(token => resource.CommitAsync(ContextOf(record, isRecovery), token), ct)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            record.Diagnostic = ex.Message;
            record.UpdatedUtc = DateTime.UtcNow;
            await _store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);
            throw new TransactionCommitException(
                true,
                $"Committing transaction '{record.TransactionId}' failed after the decision; recovery will finish it. {ex.Message}",
                ex);
        }

        record.State = TransactionState.Committed;
        record.UpdatedUtc = DateTime.UtcNow;
        await _store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);
    }

    // 逆序回滚；单个资源撤不回来不让其余资源停下，也不盖住最初那次失败。
    private async Task RollbackResourcesAsync(
        TransactionRecord record, IReadOnlyList<IEnlistableResource> resources, CancellationToken ct)
    {
        for (var i = resources.Count - 1; i >= 0; i--)
        {
            var resource = resources[i];
            try
            {
                await CallAsync(token => resource.RollbackAsync(ContextOf(record, isRecovery: false), token), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                record.Diagnostic = ex.Message;
            }
        }
    }

    // 一次资源调用的硬上限：超时按失败处理；调用方自己的取消原样穿出。
    private async Task CallAsync(Func<CancellationToken, Task> call, CancellationToken ct)
    {
        var timeout = _options.CallTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            await call(ct).ConfigureAwait(false);
            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await call(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"The transaction call exceeded its timeout of {timeout}.");
        }
    }

    private static TransactionContext ContextOf(TransactionScope scope, bool isRecovery)
    {
        var record = scope.Record;
        return new TransactionContext(
            record.TransactionId,
            record.IdempotencyKey,
            new TransactionCoordinates(
                record.RunId, record.IdempotencyKey, record.NodeKey, record.Order,
                record.RegionPath, record.Iteration, record.PassEpoch),
            isRecovery);
    }

    private static TransactionContext ContextOf(TransactionRecord record, bool isRecovery)
        => new(
            record.TransactionId,
            record.IdempotencyKey,
            new TransactionCoordinates(
                record.RunId, record.IdempotencyKey, record.NodeKey, record.Order,
                record.RegionPath, record.Iteration, record.PassEpoch),
            isRecovery);

    private static TransactionScope Require(ITransactionScope scope)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        return scope as TransactionScope
               ?? throw new ArgumentException("The scope was not created by a TransactionCoordinator.", nameof(scope));
    }

    // 一次尝试的作用域：资源列表与写前记录同生共死，回放作用域不持有活资源。
    private sealed class TransactionScope : ITransactionScope
    {
        private readonly List<IEnlistableResource> _resources;

        internal TransactionScope(TransactionRecord record, List<IEnlistableResource>? resources, bool isReplay)
        {
            Record = record;
            _resources = resources ?? [];
            IsReplay = isReplay;
            ReplayResult = isReplay && record.HasResult ? record.Result : null;
        }

        internal TransactionRecord Record { get; }

        internal object? Result { get; private set; }

        internal bool HasResult { get; private set; }

        public string TransactionId => Record.TransactionId;

        public string IdempotencyKey => Record.IdempotencyKey;

        public TransactionState State => Record.State;

        public bool IsReplay { get; }

        public object? ReplayResult { get; }

        public IReadOnlyList<IEnlistableResource> Resources => _resources;

        public void Enlist(IEnlistableResource resource)
        {
            if (resource is null) throw new ArgumentNullException(nameof(resource));
            if (Record.State != TransactionState.Open)
            {
                throw new InvalidOperationException(
                    $"Resources can only enlist while the transaction is Open; it is {Record.State}.");
            }

            foreach (var existing in _resources)
            {
                if (!string.Equals(existing.ResourceId, resource.ResourceId, StringComparison.Ordinal)) continue;
                if (ReferenceEquals(existing, resource)) return;
                throw new InvalidOperationException(
                    $"A different resource with id '{resource.ResourceId}' is already enlisted.");
            }

            _resources.Add(resource);
            Record.Resources.Add(new TransactionResourceRecord
            {
                ResourceId = resource.ResourceId,
                PrepareOrder = _resources.Count - 1,
            });
        }

        public void SetResult(object? result)
        {
            if (IsReplay) throw new InvalidOperationException("A replay scope does not accept a new result.");
            Result = result;
            HasResult = true;
        }
    }
}
