using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using VeloxDev.Serialization;

namespace VeloxDev.Cli;

/// <summary>Parent-side loopback client. One worker process owns all live handle state.</summary>
internal sealed class WorkerControlClient : IAsyncDisposable
{
    private readonly CliOptions options;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string snapshotPath;
    private readonly string token = Guid.NewGuid().ToString("N");
    private Process? process;
    private TcpClient? client;
    private NetworkStream? stream;
    private int requestId;
    private bool disposed;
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

    public Task<string> PauseAsync(string handle, CancellationToken ct) => SendAsync("pause", new() { ["handle"] = handle }, ct);
    public Task<string> ResumeAsync(string handle, CancellationToken ct) => SendAsync("resume", new() { ["handle"] = handle }, ct);
    public Task<string> StopAsync(string handle, CancellationToken ct) => SendAsync("stop", new() { ["handle"] = handle }, ct);
    public Task<string> StatusAsync(string handle, int maxDataChars, CancellationToken ct)
        => SendAsync("status", new() { ["handle"] = handle, ["maxDataChars"] = maxDataChars }, ct);
    public Task<string> ListAsync(CancellationToken ct) => SendAsync("list", new(), ct);

    private async Task<string> SendAsync(string op, Dictionary<string, object?> args, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (disposed) throw new ObjectDisposedException(nameof(WorkerControlClient));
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
        finally
        {
            gate.Release();
        }
    }

    private void EnsureAlive()
    {
        if (process is { HasExited: true })
        {
            DisposeConnection();
            process = null;
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (stream is not null) return;
        DisposeConnection();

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
        start.ArgumentList.Add(assembly);
        start.ArgumentList.Add("worker");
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

        process = Process.Start(start) ?? throw new IOException("The worker process could not be started.");
        process.StandardInput.Close();
        _ = process.StandardError.ReadToEndAsync();

        var readyLine = await ReadLineWithTimeoutAsync(process.StandardOutput, WorkerProtocol.AuthTimeoutMs, ct).ConfigureAwait(false)
            ?? throw new IOException("The worker did not announce a control port.");
        var ready = JsonSerializer.Deserialize<WorkerFrame>(readyLine, new JsonSerializerOptions(JsonSerializerDefaults.Web))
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
