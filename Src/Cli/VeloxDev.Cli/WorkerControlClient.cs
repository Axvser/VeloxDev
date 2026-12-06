using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using VeloxDev.Serialization;

namespace VeloxDev.Cli;

/// <summary>Parent-side loopback client. One worker process owns all live handle state.</summary>
internal sealed class WorkerControlClient : IAsyncDisposable
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly CliOptions options;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string snapshotPath;
    private readonly string token = Guid.NewGuid().ToString("N");
    private readonly HashSet<string> retiredHandles = new(StringComparer.OrdinalIgnoreCase);
    private Process? process;
    private TcpClient? client;
    private NetworkStream? stream;
    private int requestId;
    private bool disposed;
    private bool nodeLoaded;
    private IReadOnlyList<string> assemblies = [];

    public WorkerControlClient(CliOptions options)
    {
        this.options = options;
        var directory = Path.Combine(Path.GetTempPath(), "veloxdev-control");
        Directory.CreateDirectory(directory);
        snapshotPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
    }

    public async Task<string> StartAsync(WorkflowSessionHost host, int startNodeIndex, string? seed, bool resume, CancellationToken ct)
    {
        EnsureAlive();
        using var lease = host.Acquire();
        assemblies = lease.Session.Plugins.LoadedPaths;
        await File.WriteAllTextAsync(snapshotPath, lease.Session.Scope.Tree.Serialize(), ct).ConfigureAwait(false);
        return await SendAsync(resume ? "continue" : "start", new Dictionary<string, object?>
        {
            ["archive"] = snapshotPath,
            ["startNodeIndex"] = startNodeIndex,
            ["seed"] = seed,
        }, ct).ConfigureAwait(false);
    }

    // 节点级执行用 worker 里的一份独立快照，不碰正在跑的 run 会话。首次调用时把当前活树写过去。
    public async Task<string> LoadNodeSessionAsync(WorkflowSessionHost host, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var lease = host.Acquire();
            assemblies = lease.Session.Plugins.LoadedPaths;
            await File.WriteAllTextAsync(snapshotPath, lease.Session.Scope.Tree.Serialize(), ct).ConfigureAwait(false);
            var result = await SendLockedAsync(
                "load", new Dictionary<string, object?> { ["archive"] = snapshotPath }, ct).ConfigureAwait(false);
            nodeLoaded = true;
            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<string> NodeOperationAsync(
        WorkflowSessionHost host, string op, Dictionary<string, object?> args, CancellationToken ct)
    {
        if (!nodeLoaded) await LoadNodeSessionAsync(host, ct).ConfigureAwait(false);
        return await SendAsync(op, args, ct).ConfigureAwait(false);
    }

    public Task<string> ExecuteNodeAsync(
        WorkflowSessionHost host, int nodeIndex, string? parameter, int? timeoutMs, CancellationToken ct)
        => NodeOperationAsync(host, "execute-node", new()
        {
            ["nodeIndex"] = nodeIndex,
            ["parameter"] = parameter,
            ["timeoutMs"] = timeoutMs,
        }, ct);

    public Task<string> ExecuteNodesAsync(
        WorkflowSessionHost host, string nodeIndicesJson, string? parameter, int? timeoutMs, CancellationToken ct)
        => NodeOperationAsync(host, "execute-nodes", new()
        {
            ["nodeIndicesJson"] = nodeIndicesJson,
            ["parameter"] = parameter,
            ["timeoutMs"] = timeoutMs,
        }, ct);

    public Task<string> BroadcastNodeAsync(
        WorkflowSessionHost host, int nodeIndex, string? parameter, int? timeoutMs, CancellationToken ct)
        => NodeOperationAsync(host, "broadcast-node", new()
        {
            ["nodeIndex"] = nodeIndex,
            ["parameter"] = parameter,
            ["timeoutMs"] = timeoutMs,
        }, ct);

    public Task<string> ReverseBroadcastNodeAsync(
        WorkflowSessionHost host, int nodeIndex, string? parameter, int? timeoutMs, CancellationToken ct)
        => NodeOperationAsync(host, "reverse-broadcast-node", new()
        {
            ["nodeIndex"] = nodeIndex,
            ["parameter"] = parameter,
            ["timeoutMs"] = timeoutMs,
        }, ct);

    public Task<string> PauseAsync(string handle, CancellationToken ct) => SendAsync("pause", new() { ["handle"] = handle }, ct);
    public Task<string> ResumeAsync(string handle, CancellationToken ct) => SendAsync("resume", new() { ["handle"] = handle }, ct);
    public Task<string> StopAsync(string handle, CancellationToken ct) => SendAsync("stop", new() { ["handle"] = handle }, ct);
    public Task<string> StatusAsync(string handle, int maxDataChars, int dataOffset, CancellationToken ct)
    {
        if (retiredHandles.Contains(handle))
        {
            return Task.FromResult(JsonSerializer.Serialize(new
            {
                status = "ok",
                handle,
                isRunning = false,
                runStatus = "Retired",
                outcome = "Retired",
                isPaused = false,
                attempts = 0,
                failures = Array.Empty<object>(),
                logs = Array.Empty<string>(),
                retired = true,
            }));
        }

        return SendAsync("status", new()
        {
            ["handle"] = handle,
            ["maxDataChars"] = maxDataChars,
            ["dataOffset"] = dataOffset,
        }, ct);
    }

    public async Task<string> ListAsync(CancellationToken ct)
    {
        // 没有 worker 时不能为了 list 把它拉起来：那时 assemblies 还没从当前会话取到，worker 会缺插件。
        if (stream is null && process is null)
        {
            var runs = retiredHandles.OrderBy(handle => handle, StringComparer.Ordinal)
                .Select(handle => new { handle, isRunning = false, outcome = "Retired", failureCount = 0 })
                .ToArray();
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                count = runs.Length,
                runs,
                retired = runs.Length > 0,
            });
        }

        var active = await SendAsync("list", new(), ct).ConfigureAwait(false);
        if (retiredHandles.Count == 0) return active;

        // Keep tombstones visible even after a replacement worker starts. They are not live handles and cannot
        // be paused or resumed; the status tool answers Retired without touching the worker.
        try
        {
            using var document = JsonDocument.Parse(active);
            var runs = document.RootElement.TryGetProperty("runs", out var live)
                ? live.EnumerateArray().Select(item => item.Clone()).ToList()
                : [];
            foreach (var handle in retiredHandles.OrderBy(handle => handle, StringComparer.Ordinal))
            {
                runs.Add(JsonSerializer.SerializeToElement(new
                {
                    handle,
                    isRunning = false,
                    outcome = "Retired",
                    failureCount = 0,
                }));
            }
            return JsonSerializer.Serialize(new { status = "ok", count = runs.Count, runs });
        }
        catch (JsonException)
        {
            return active;
        }
    }

    /// <summary>
    /// Stops the worker and turns every live handle into a parent-side tombstone. Called before LoadArchive
    /// replaces the session: an old worker must not outlive the graph it was started from.
    /// </summary>
    public async Task<IReadOnlyList<string>> RetireAllAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (stream is null && process is null) return [];

            var handles = new List<string>();
            if (stream is not null)
            {
                var listed = await SendLockedAsync("list", new(), ct).ConfigureAwait(false);
                try
                {
                    using var document = JsonDocument.Parse(listed);
                    if (document.RootElement.TryGetProperty("runs", out var runs))
                    {
                        foreach (var run in runs.EnumerateArray())
                        {
                            if (run.TryGetProperty("handle", out var handle) &&
                                handle.GetString() is { Length: > 0 } text)
                                handles.Add(text);
                        }
                    }
                }
                catch (JsonException)
                {
                    // A malformed list still means the worker must go; retire no names rather than keep it alive.
                }

                await WorkerProtocol.WriteAsync(stream, new WorkerFrame { Op = "shutdown" }, ct)
                    .ConfigureAwait(false);
            }

            DisposeConnection();
            nodeLoaded = false;
            if (process is { HasExited: false })
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            }
            process?.Dispose();
            process = null;
            foreach (var handle in handles) retiredHandles.Add(handle);
            return handles;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<string> SendAsync(string op, Dictionary<string, object?> args, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await SendLockedAsync(op, args, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<string> SendLockedAsync(string op, Dictionary<string, object?> args, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await EnsureConnectedAsync(ct).ConfigureAwait(false);
        var id = ++requestId;
        await WorkerProtocol.WriteAsync(stream!, new WorkerFrame
        {
            Id = id,
            Op = op,
            Result = JsonSerializer.Serialize(args),
        }, ct).ConfigureAwait(false);
        var response = await WorkerProtocol.ReadAsync(stream!, ct).ConfigureAwait(false)
            ?? throw new IOException("The worker closed the control stream.");
        if (response.Ok != true)
            throw new InvalidOperationException(response.Error ?? "The worker rejected the request.");
        return response.Result ?? "{}";
    }

    private void EnsureAlive()
    {
        if (process is { HasExited: true })
        {
            DisposeConnection();
            process = null;
            nodeLoaded = false;
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (stream is not null) return;
        DisposeConnection();
        nodeLoaded = false;

        var assembly = typeof(WorkerControlClient).Assembly.Location;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(assembly) ?? AppContext.BaseDirectory,
        };

        WorkerEnvironment.Apply(start, options.WorkerMaxMemoryMb);
        start.ArgumentList.Add(assembly);
        start.ArgumentList.Add("worker");
        // 控制 worker 的选项全部由父进程显式传入，不读取任何启动配置。
        start.ArgumentList.Add("--no-config");
        start.ArgumentList.Add("--archive");
        start.ArgumentList.Add(snapshotPath);
        start.ArgumentList.Add("--control-token");
        start.ArgumentList.Add(token);
        foreach (var dependency in assemblies.Count > 0 ? assemblies : options.Assemblies)
        {
            start.ArgumentList.Add("--assembly");
            start.ArgumentList.Add(dependency);
        }
        if (options.RootType is { } root) { start.ArgumentList.Add("--root-type"); start.ArgumentList.Add(root); }
        if (options.CheckpointFile is { } checkpoint) { start.ArgumentList.Add("--checkpoint-file"); start.ArgumentList.Add(checkpoint); }
        if (options.LogFile is { } log) { start.ArgumentList.Add("--log-file"); start.ArgumentList.Add(log); }
        if (options.Workspace is { } workspace) { start.ArgumentList.Add("--workspace"); start.ArgumentList.Add(workspace); }

        // The long-lived worker loads the same dependencies; dropping the policy here would silently weaken it.
        if (!string.IsNullOrWhiteSpace(options.PluginAllowlist))
        {
            start.ArgumentList.Add("--plugin-allowlist");
            start.ArgumentList.Add(Path.GetFullPath(options.PluginAllowlist));
        }
        foreach (var signer in options.PluginSigners)
        {
            start.ArgumentList.Add("--plugin-signer");
            start.ArgumentList.Add(signer);
        }

        process = Process.Start(start) ?? throw new IOException("The worker process could not be started.");
        process.StandardInput.Close();
        // 排空 stderr，避免子进程在管道写满时阻塞；不能随 ct 中断。
        _ = process.StandardError.ReadToEndAsync(CancellationToken.None);

        var readyLine = await ReadLineWithTimeoutAsync(process.StandardOutput, WorkerProtocol.AuthTimeoutMs, ct).ConfigureAwait(false)
            ?? throw new IOException("The worker did not announce a control port.");
        var ready = JsonSerializer.Deserialize<WorkerFrame>(readyLine, WebJsonOptions)
            ?? throw new IOException("The worker sent an invalid ready frame.");
        if (ready.Event != "ready" || ready.Port is null)
            throw new IOException("The worker did not become ready.");

        client = new TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, ready.Port.Value, ct).ConfigureAwait(false);
        stream = client.GetStream();
        await WorkerProtocol.WriteAsync(stream, new WorkerFrame { Op = "auth", Token = token }, ct).ConfigureAwait(false);
    }

    private static async Task<string?> ReadLineWithTimeoutAsync(StreamReader reader, int timeoutMs, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        try { return await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    private void DisposeConnection()
    {
        stream?.Dispose();
        client?.Dispose();
        stream = null;
        client = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            if (stream is not null)
            {
                await WorkerProtocol.WriteAsync(stream, new WorkerFrame { Op = "shutdown" }, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch { /* the worker may already be gone */ }
        DisposeConnection();
        nodeLoaded = false;
        if (process is { HasExited: false })
        {
            try { process.Kill(entireProcessTree: true); } catch { }
        }
        process?.Dispose();
        process = null;
        try { File.Delete(snapshotPath); } catch { }
        gate.Dispose();
    }
}
