using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using VeloxDev.Cli.Tasks;

namespace VeloxDev.Cli;

/// <summary>The router's live worker set: lazy start, per-task serialization, idle eviction and circuit breaking.</summary>
internal sealed class TaskRegistry : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Slot> _slots = new(StringComparer.Ordinal);
    private readonly TaskStore _store;
    private readonly TaskToolSurface _surface;
    private readonly TaskRuntimeSettings _settings;
    private readonly Timer _idleTimer;
    private bool _disposed;

    public TaskRegistry(TaskStore store, TaskToolSurface surface, TaskRuntimeSettings settings)
    {
        _store = store;
        _surface = surface;
        _settings = settings;
        _idleTimer = new Timer(_ => _ = EvictIdleAsync(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public TaskStore Store => _store;

    public TaskToolSurface Surface => _surface;

    public async Task<string> InvokeAsync(
        string taskId, string tool, AIFunctionArguments arguments, CancellationToken ct)
    {
        var id = TaskId.Normalize(taskId);
        _store.Read(id); // 不存在/损坏的任务在启动 worker 之前就拒绝。

        var slot = _slots.GetOrAdd(id, _ => new Slot());
        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (slot.Faulted && DateTimeOffset.UtcNow < slot.NextRetry)
                throw new TaskStoreException(
                    $"Task '{id}' is faulted after repeated worker failures; retry after {slot.NextRetry:O} or call ResetTask.");

            var client = await EnsureClientAsync(id, slot, ct).ConfigureAwait(false);
            using var call = CancellationTokenSource.CreateLinkedTokenSource(ct);
            call.CancelAfter(_settings.Worker.CallTimeout);
            try
            {
                var result = await client.InvokeAsync(tool, arguments, call.Token).ConfigureAwait(false);
                slot.LastUsed = DateTimeOffset.UtcNow;
                slot.Failures = 0;
                slot.Faulted = false;
                return result;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await DropAsync(slot).ConfigureAwait(false);
                throw new TaskStoreException($"Tool '{tool}' on task '{id}' exceeded the call timeout.");
            }
            catch (TaskStoreException)
            {
                await DropAsync(slot).ConfigureAwait(false);
                slot.Failures++;
                if (slot.Failures >= _settings.Worker.MaxFailures)
                {
                    slot.Faulted = true;
                    slot.NextRetry = DateTimeOffset.UtcNow.AddSeconds(30);
                }

                throw;
            }
            catch (Exception ex)
            {
                await DropAsync(slot).ConfigureAwait(false);
                slot.Failures++;
                if (slot.Failures >= _settings.Worker.MaxFailures)
                {
                    slot.Faulted = true;
                    slot.NextRetry = DateTimeOffset.UtcNow.AddSeconds(30);
                }

                throw new TaskStoreException($"Task '{id}' worker call failed: {ex.Message}", ex);
            }
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    public async Task CloseAsync(string taskId, bool save, CancellationToken ct)
    {
        var id = TaskId.Normalize(taskId);
        if (!_slots.TryRemove(id, out var slot)) return;
        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (slot.Client is not null)
            {
                using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(ct);
                shutdown.CancelAfter(_settings.Worker.CallTimeout);
                try { await slot.Client.ShutdownAsync(save, shutdown.Token).ConfigureAwait(false); }
                catch { /* dispose below still kills the process */ }
                await slot.Client.DisposeAsync().ConfigureAwait(false);
                slot.Client = null;
            }
        }
        finally
        {
            slot.Gate.Release();
            slot.Gate.Dispose();
        }
    }

    public Task ResetAsync(string taskId)
        => CloseAsync(taskId, save: false, CancellationToken.None);

    public object DescribeState(string taskId)
    {
        var id = TaskId.Normalize(taskId);
        if (!_slots.TryGetValue(id, out var slot))
        {
            return new { taskId = id, state = "closed" };
        }

        return new
        {
            taskId = id,
            state = slot.Faulted ? "faulted" : slot.Client is null ? "closed" : "open",
            pid = slot.Client is { IsAlive: true } client ? (int?)client.Pid : null,
            surfaceHash = slot.Client?.SurfaceHash,
            dirty = slot.Client?.Dirty,
            revision = slot.Client?.Revision,
            failures = slot.Failures,
            backend = slot.Client?.Description,
            lastUsed = slot.LastUsed,
        };
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _idleTimer.DisposeAsync().ConfigureAwait(false);
        foreach (var id in _slots.Keys)
        {
            try { await CloseAsync(id, save: false, CancellationToken.None).ConfigureAwait(false); }
            catch { /* shutdown is best effort */ }
        }
    }

    private async Task<TaskWorkerClient> EnsureClientAsync(string id, Slot slot, CancellationToken ct)
    {
        if (slot.Client is { } existing && existing.IsAlive) return existing;
        if (slot.Client is not null)
        {
            await slot.Client.DisposeAsync().ConfigureAwait(false);
            slot.Client = null;
        }

        if (AliveCount() >= _settings.Worker.MaxWorkers)
            await EvictOneIdleAsync().ConfigureAwait(false);
        if (AliveCount() >= _settings.Worker.MaxWorkers)
            throw new TaskStoreException(
                $"The workspace already runs the maximum of {_settings.Worker.MaxWorkers} task workers.");

        var task = TaskDirectory.Open(_store.DirectoryFor(id));
        var client = await TaskWorkerClient.StartAsync(task, _settings.Worker, ct).ConfigureAwait(false);
        if (!string.Equals(client.SurfaceHash, _surface.Hash, StringComparison.Ordinal))
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw new TaskStoreException(
                "The task worker exposes a different tool surface than the router; rebuild both from the same CLI.");
        }

        slot.Client = client;
        slot.LastUsed = DateTimeOffset.UtcNow;
        return client;
    }

    private static async Task DropAsync(Slot slot)
    {
        if (slot.Client is null) return;
        try { await slot.Client.DisposeAsync().ConfigureAwait(false); }
        catch { /* already gone */ }
        slot.Client = null;
    }

    private int AliveCount()
        => _slots.Values.Count(slot => slot.Client is { IsAlive: true });

    private async Task EvictOneIdleAsync()
    {
        var candidate = _slots
            .Where(pair => pair.Value.Client is { IsAlive: true })
            .OrderBy(pair => pair.Value.LastUsed)
            .Select(pair => pair.Key)
            .FirstOrDefault();
        if (candidate is null) return;

        // 空闲淘汰默认保存；调用方显式 CloseTask(save:false) 才能丢弃编辑。
        await CloseAsync(candidate, save: true, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task EvictIdleAsync()
    {
        if (_disposed) return;
        var cutoff = DateTimeOffset.UtcNow - _settings.Worker.IdleTimeout;
        foreach (var pair in _slots)
        {
            if (pair.Value.Client is not { IsAlive: true }) continue;
            if (pair.Value.LastUsed > cutoff) continue;
            try
            {
                // CloseAsync takes the slot gate itself; taking it here would deadlock.
                await CloseAsync(pair.Key, save: true, CancellationToken.None).ConfigureAwait(false);
            }
            catch { /* one stuck task must not stop eviction */ }
        }
    }

    private sealed class Slot
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public TaskWorkerClient? Client { get; set; }
        public DateTimeOffset LastUsed { get; set; } = DateTimeOffset.UtcNow;
        public int Failures { get; set; }
        public DateTimeOffset NextRetry { get; set; } = DateTimeOffset.MinValue;
        public bool Faulted { get; set; }
    }
}

/// <summary>Router-level task settings: worker configuration plus workspace limits.</summary>
internal sealed record TaskRuntimeSettings(
    TaskWorkerSettings Worker,
    IReadOnlyList<string> ImportRoots,
    int MaxTasks);
