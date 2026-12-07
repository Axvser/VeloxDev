using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.AI;
using VeloxDev.Cli.Sandbox;
using VeloxDev.Cli.Tasks;

namespace VeloxDev.Cli;

/// <summary>The router's authenticated connection to one task worker.</summary>
internal sealed class TaskWorkerClient : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IWorkerSandboxProcess _sandbox;
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _nextId;
    private bool _disposed;

    private TaskWorkerClient(
        IWorkerSandboxProcess sandbox,
        TcpClient client,
        NetworkStream stream,
        string taskId,
        string surfaceHash,
        long revision,
        bool dirty)
    {
        _sandbox = sandbox;
        _client = client;
        _stream = stream;
        TaskId = taskId;
        SurfaceHash = surfaceHash;
        Revision = revision;
        Dirty = dirty;
    }

    public string TaskId { get; }

    public string SurfaceHash { get; }

    public long Revision { get; private set; }

    public bool Dirty { get; private set; }

    public bool IsAlive => !_disposed && !_sandbox.Process.HasExited;

    public int Pid => _sandbox.Process.Id;

    public string Description => _sandbox.Description;

    public static async Task<TaskWorkerClient> StartAsync(
        TaskDirectory task,
        TaskWorkerSettings settings,
        CancellationToken ct)
    {
        var kind = ResolveKind(settings.Sandbox);
        var sandbox = SandboxFactory.Create(kind);
        var token = Guid.NewGuid().ToString("N");
        var docker = kind == SandboxKind.Docker;
        var controlPort = docker ? FreePort() : 0;
        var containerPort = docker ? controlPort : 0;

        var (executable, prefix) = WorkerCommand();
        var nativeArguments = new List<string>(prefix);
        AddWorkerArguments(nativeArguments, task.Directory, controlPort, "127.0.0.1", token, settings);

        var containerArguments = docker
            ? BuildContainerArguments(task, controlPort, token, settings)
            : [];

        var request = new WorkerStartRequest(
            executable,
            nativeArguments,
            containerArguments,
            task.Directory,
            task.Directory,
            new Dictionary<string, string?>
            {
                ["VELOXDEV_TASK_WORKER"] = "1",
                ["DOTNET_GCHeapHardLimit"] = settings.Limits.MemoryMb is { } memoryMb
                    ? "0x" + ((ulong)memoryMb * 1024 * 1024).ToString("X", System.Globalization.CultureInfo.InvariantCulture)
                    : null,
            },
            settings.Limits,
            controlPort,
            containerPort,
            token,
            settings.DockerImage);

        IWorkerSandboxProcess? started = null;
        try
        {
            started = await sandbox.StartAsync(request, ct).ConfigureAwait(false);

            using var startup = CancellationTokenSource.CreateLinkedTokenSource(ct);
            startup.CancelAfter(settings.StartTimeout);
            var ready = await WorkerProtocol.ReadAsync(started.Process.StandardOutput.BaseStream, startup.Token)
                .ConfigureAwait(false);
            if (ready?.Event != "ready" || ready.Port is not { } port)
                throw new TaskStoreException("The worker did not announce a control port.");

            var client = new TcpClient();
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, port, startup.Token).ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                throw;
            }

            var stream = client.GetStream();
            try
            {
                await WorkerProtocol.WriteAsync(
                    stream, new WorkerFrame { Op = "auth", Token = token }, startup.Token).ConfigureAwait(false);
                var hello = await WorkerProtocol.ReadAsync(stream, startup.Token).ConfigureAwait(false);
                if (hello?.Event != "hello" || hello.SurfaceHash is null || hello.TaskId is null)
                    throw new TaskStoreException("The worker did not complete the surface handshake.");

                if (!string.Equals(hello.TaskId, task.Id, StringComparison.Ordinal))
                    throw new TaskStoreException($"The worker loaded task '{hello.TaskId}', expected '{task.Id}'.");

                return new TaskWorkerClient(
                    started, client, stream, hello.TaskId, hello.SurfaceHash,
                    hello.Revision ?? 0, hello.Dirty ?? false);
            }
            catch
            {
                stream.Dispose();
                client.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            var detail = "";
            if (started is not null)
            {
                try
                {
                    if (started.Process.HasExited)
                        detail = (await started.Process.StandardError.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false)).Trim();
                }
                catch { /* the process may already be gone */ }
                await started.DisposeAsync().ConfigureAwait(false);
            }

            throw detail.Length == 0
                ? ex
                : new TaskStoreException(
                    $"The worker failed to start: {ex.Message}{Environment.NewLine}{detail}", ex);
        }
    }

    public async Task<string> InvokeAsync(
        string tool, AIFunctionArguments arguments, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var id = ++_nextId;
            var frame = new WorkerFrame
            {
                Id = id,
                Op = "invoke",
                Tool = tool,
                Args = arguments.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value is JsonElement element
                        ? element.Clone()
                        : JsonSerializer.SerializeToElement(pair.Value, JsonOptions),
                    StringComparer.OrdinalIgnoreCase),
            };

            await WorkerProtocol.WriteAsync(_stream, frame, ct).ConfigureAwait(false);
            var response = await ReadResponseAsync(id, ct).ConfigureAwait(false);
            if (response.Ok != true)
                throw new TaskStoreException(response.Error ?? $"Tool '{tool}' failed.");

            if (string.Equals(tool, "SaveArchive", StringComparison.OrdinalIgnoreCase))
                Dirty = false;
            return response.Result ?? "";
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(long Revision, bool Dirty)> StatusAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var id = ++_nextId;
            await WorkerProtocol.WriteAsync(_stream, new WorkerFrame { Id = id, Op = "status" }, ct)
                .ConfigureAwait(false);
            var response = await ReadResponseAsync(id, ct).ConfigureAwait(false);
            Revision = response.Revision ?? Revision;
            Dirty = response.Dirty ?? Dirty;
            return (Revision, Dirty);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ShutdownAsync(bool save, CancellationToken ct)
    {
        if (!IsAlive) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var id = ++_nextId;
            await WorkerProtocol.WriteAsync(
                _stream, new WorkerFrame { Id = id, Op = "shutdown", Save = save }, ct).ConfigureAwait(false);
            await ReadResponseAsync(id, ct).ConfigureAwait(false);
        }
        catch
        {
            // 进程可能已经退出；DisposeAsync 会再杀一次。
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { await ShutdownAsync(save: false, CancellationToken.None).ConfigureAwait(false); }
        catch { /* best effort */ }
        _stream.Dispose();
        _client.Dispose();
        _gate.Dispose();
        await _sandbox.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<WorkerFrame> ReadResponseAsync(int id, CancellationToken ct)
    {
        while (true)
        {
            var frame = await WorkerProtocol.ReadAsync(_stream, ct).ConfigureAwait(false)
                ?? throw new TaskStoreException("The worker closed the control channel.");
            if (frame.Id == id) return frame;
            if (frame.Event == "pong") continue;
        }
    }

    private static void AddWorkerArguments(
        List<string> arguments,
        string taskDirectory,
        int controlPort,
        string controlBind,
        string token,
        TaskWorkerSettings settings)
    {
        arguments.Add("--task-directory");
        arguments.Add(taskDirectory);
        arguments.Add("--control-port");
        arguments.Add(controlPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        arguments.Add("--control-bind");
        arguments.Add(controlBind);
        arguments.Add("--control-token");
        arguments.Add(token);

        if (settings.Limits.MemoryMb is { } memoryMb and > 0)
        {
            arguments.Add("--limit-memory-mb");
            arguments.Add(memoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (settings.Limits.CpuPercent is { } cpu and > 0)
        {
            arguments.Add("--limit-cpu-percent");
            arguments.Add(cpu.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (settings.Limits.MaxProcesses is { } processes and > 0)
        {
            arguments.Add("--limit-max-processes");
            arguments.Add(processes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (settings.Limits.MaxOpenFiles is { } files and > 0)
        {
            arguments.Add("--limit-max-open-files");
            arguments.Add(files.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        arguments.AddRange(settings.WorkerHostArguments);
    }

    private static List<string> BuildContainerArguments(
        TaskDirectory task, int controlPort, string token, TaskWorkerSettings settings)
    {
        var containerTask = ContainerTaskDirectory(task);
        var arguments = new List<string>
        {
            "taskworker",
            "--task-directory", containerTask,
            "--control-port", controlPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--control-bind", "0.0.0.0",
            "--control-token", token,
        };

        if (settings.Limits.MemoryMb is { } memoryMb and > 0)
        {
            arguments.Add("--limit-memory-mb");
            arguments.Add(memoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (settings.Limits.CpuPercent is { } cpu and > 0)
        {
            arguments.Add("--limit-cpu-percent");
            arguments.Add(cpu.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (settings.Limits.MaxProcesses is { } processes and > 0)
        {
            arguments.Add("--limit-max-processes");
            arguments.Add(processes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // 容器里只挂载了任务目录，任何宿主侧的路径参数（allowlist/signer）都不能原样带进去。
        arguments.AddRange(FilterContainerArguments(settings.WorkerHostArguments));
        return arguments;
    }

    private static IEnumerable<string> FilterContainerArguments(IReadOnlyList<string> arguments)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (argument is "--plugin-allowlist" or "--plugin-signer")
            {
                // 丢弃选项和它的值；Docker 模式没有把这些宿主路径挂载进容器。
                i++;
                continue;
            }

            yield return argument;
        }
    }

    private static (string Executable, string[] Prefix) WorkerCommand()
    {
        // The router may be embedded in a test runner; the worker must always be this CLI's entry assembly,
        // not Environment.ProcessPath.
        var cliAssembly = typeof(TaskWorkerClient).Assembly.Location;
        if (string.IsNullOrWhiteSpace(cliAssembly))
            throw new TaskStoreException("The CLI assembly location is unavailable; cannot start a task worker.");
        return ("dotnet", [cliAssembly, "taskworker"]);
    }

    internal static string ContainerTaskDirectory(TaskDirectory task)
        => $"/workspace/tasks/{task.Id}";

    private static SandboxKind ResolveKind(SandboxKind configured)
    {
        if (configured is not SandboxKind.Auto) return configured;
        if (OperatingSystem.IsWindows()) return SandboxKind.WindowsJob;
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) return SandboxKind.Native;
        return SandboxKind.BestEffort;
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

/// <summary>The worker-level settings the router needs to launch and supervise tasks.</summary>
internal sealed record TaskWorkerSettings(
    SandboxKind Sandbox,
    string? DockerImage,
    ResourceLimits Limits,
    int MaxWorkers,
    TimeSpan IdleTimeout,
    TimeSpan StartTimeout,
    TimeSpan CallTimeout,
    int MaxFailures,
    IReadOnlyList<string> WorkerHostArguments);
