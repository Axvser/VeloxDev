using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.AI;
using VeloxDev.Cli.Protocol;
using VeloxDev.Cli.Sandbox;
using VeloxDev.Cli.Tasks;

namespace VeloxDev.Cli;

/// <summary>The hidden worker process that owns exactly one task and its component assemblies.</summary>
/// <remarks>
/// The router passes only a task directory, a control endpoint and host-level policy flags. The worker acquires the
/// task lock, copies <c>source/</c> into a disposable runtime snapshot, loads only that snapshot, and then serves
/// tool calls over an authenticated loopback channel. It never exposes MCP itself; the router is the only client.
/// </remarks>
internal static class TaskWorkerHost
{
    private static readonly JsonSerializerOptions ResultJson = new(JsonSerializerDefaults.Web);

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        string? taskDirectory = null;
        string? token = null;
        string controlBind = "127.0.0.1";
        var controlPort = 0;
        var limits = new ResourceLimits();
        var hostArguments = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--task-directory":
                    taskDirectory = Next(args, ref i);
                    break;
                case "--control-port":
                    if (!int.TryParse(Next(args, ref i), out controlPort) || controlPort is < 0 or > 65535)
                        return Usage("--control-port requires a TCP port number.");
                    break;
                case "--control-bind":
                    controlBind = Next(args, ref i) ?? controlBind;
                    break;
                case "--control-token":
                    token = Next(args, ref i);
                    break;
                case "--limit-memory-mb":
                    limits = limits with { MemoryMb = ReadInt(args, ref i) };
                    break;
                case "--limit-cpu-percent":
                    limits = limits with { CpuPercent = ReadInt(args, ref i) };
                    break;
                case "--limit-max-processes":
                    limits = limits with { MaxProcesses = ReadInt(args, ref i) };
                    break;
                case "--limit-max-open-files":
                    limits = limits with { MaxOpenFiles = ReadInt(args, ref i) };
                    break;
                default:
                    // 其余参数原样交给 CliOptions；task 专用的只有上面这几个。
                    hostArguments.Add(args[i]);
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(taskDirectory) || string.IsNullOrWhiteSpace(token))
            return Usage("--task-directory and --control-token are required.");

        PosixLimits.Apply(limits);

        TaskDirectory task;
        try
        {
            task = TaskDirectory.Open(taskDirectory);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"taskworker: {ex.Message}");
            return 2;
        }

        TaskLock taskLock;
        try
        {
            taskLock = task.Acquire(TimeSpan.Zero);
        }
        catch (TaskBusyException ex)
        {
            Console.Error.WriteLine($"taskworker: {ex.Message}");
            return 3;
        }

        using (taskLock)
        {
            WorkflowSessionHost? host = null;
            try
            {
                var metadata = task.Read();
                var openId = TaskId.NewId();
                var snapshot = TaskImporter.CreateSnapshot(task, metadata, openId);
                TaskImporter.CleanupRuntime(task, keepOpenId: openId);

                var taskContext = new CliTaskContext(
                    task.Id,
                    task.Directory,
                    task.SourceDirectory,
                    snapshot.Directory,
                    Path.Combine(task.Directory, TaskLayout.RunsDirectoryName),
                    Path.Combine(task.Directory, TaskLayout.CheckpointsDirectoryName),
                    Path.Combine(task.Directory, TaskLayout.StateDirectoryName),
                    metadata.Description);

                var options = BuildOptions(snapshot, task, metadata, hostArguments);
                host = WorkflowSessionHost.Create(options, taskContext: taskContext);
                host.Current.UseSaveTarget(task.ArchivePath);

                var surface = TaskToolCatalog.Build(host);
                var lookup = surface.Tools.ToDictionary(tool => tool.Name, StringComparer.OrdinalIgnoreCase);

                var listener = new TcpListener(IPAddress.Parse(controlBind), controlPort);
                listener.Start();
                var boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                try
                {
                    await WorkerProtocol.WriteAsync(
                        Console.OpenStandardOutput(),
                        new WorkerFrame { Event = "ready", Port = boundPort, Pid = Environment.ProcessId },
                        cancellationToken).ConfigureAwait(false);

                    using var accept = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    accept.CancelAfter(WorkerProtocol.AuthTimeoutMs);
                    using var client = await listener.AcceptTcpClientAsync(accept.Token).ConfigureAwait(false);
                    listener.Stop();

                    await using var stream = client.GetStream();
                    var auth = await WorkerProtocol.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                    if (auth?.Op != "auth" ||
                        !string.Equals(auth.Token, token, StringComparison.Ordinal))
                    {
                        await WorkerProtocol.WriteAsync(
                            stream,
                            new WorkerFrame { Ok = false, Error = "unauthorized" },
                            CancellationToken.None).ConfigureAwait(false);
                        return 3;
                    }

                    await WorkerProtocol.WriteAsync(stream, new WorkerFrame
                    {
                        Event = "hello",
                        TaskId = task.Id,
                        SurfaceHash = surface.Hash,
                        Tools = [.. surface.Tools.Select(tool => tool.Name)],
                        Revision = metadata.Revision,
                    }, cancellationToken).ConfigureAwait(false);

                    var dirty = false;
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        var frame = await WorkerProtocol.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                        if (frame is null) break;

                        if (frame.Op == "shutdown")
                        {
                            if (frame.Save == true)
                            {
                                var saved = await SaveAsync(task, lookup, metadata, cancellationToken)
                                    .ConfigureAwait(false);
                                if (saved.Metadata is not null) metadata = saved.Metadata;
                                if (saved.Error is not null)
                                {
                                    await WorkerProtocol.WriteAsync(stream, new WorkerFrame
                                    {
                                        Id = frame.Id,
                                        Ok = false,
                                        Error = saved.Error,
                                    }, CancellationToken.None).ConfigureAwait(false);
                                    break;
                                }
                            }

                            await WorkerProtocol.WriteAsync(
                                stream,
                                new WorkerFrame { Id = frame.Id, Ok = true },
                                CancellationToken.None).ConfigureAwait(false);
                            break;
                        }

                        var response = new WorkerFrame { Id = frame.Id, Ok = true };
                        try
                        {
                            switch (frame.Op)
                            {
                                case "ping":
                                    response.Event = "pong";
                                    break;
                                case "status":
                                    response.Event = "status";
                                    response.Revision = metadata.Revision;
                                    response.Dirty = dirty;
                                    break;
                                case "invoke":
                                    if (string.IsNullOrWhiteSpace(frame.Tool) ||
                                        !lookup.TryGetValue(frame.Tool, out var tool))
                                    {
                                        response.Ok = false;
                                        response.Error = $"Unknown tool '{frame.Tool}'.";
                                        break;
                                    }

                                    if (!host.Policy.IsAllowed(tool.Name, tool.PolicyReadOnly))
                                    {
                                        response.Ok = false;
                                        response.Error = $"Tool '{tool.Name}' is denied by the tool policy.";
                                        break;
                                    }

                                    var arguments = BuildArguments(frame.Tool, frame.Args);
                                    var result = await tool.Function.InvokeAsync(arguments, cancellationToken)
                                        .ConfigureAwait(false);
                                    var text = ResultText(result);

                                    if (string.Equals(tool.Name, "SaveArchive", StringComparison.OrdinalIgnoreCase) &&
                                        !IsDryRun(frame.Args) && !IsErrorResult(text))
                                    {
                                        metadata = UpdateSavedMetadata(task, metadata);
                                        dirty = false;
                                    }
                                    else if (!tool.ReadOnly && !IsErrorResult(text))
                                    {
                                        dirty = true;
                                    }

                                    response.Result = text;
                                    break;
                                default:
                                    response.Ok = false;
                                    response.Error = $"Unknown operation '{frame.Op}'.";
                                    break;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            response.Ok = false;
                            response.Error = "cancelled";
                        }
                        catch (Exception ex)
                        {
                            response.Ok = false;
                            response.Error = ex.Message;
                        }

                        await WorkerProtocol.WriteAsync(stream, response, cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    try { listener.Stop(); } catch { /* already stopped */ }
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"taskworker: {ex.Message}");
                return 1;
            }
            finally
            {
                if (host is not null) await host.DisposeAsync().ConfigureAwait(false);
                TaskImporter.CleanupRuntime(task);
            }
        }
    }

    private static CliOptions BuildOptions(
        TaskSnapshot snapshot, TaskDirectory task, TaskMetadata metadata, IReadOnlyList<string> hostArguments)
    {
        var directory = Path.Combine(task.Directory, TaskLayout.RunsDirectoryName);
        Directory.CreateDirectory(directory);

        var args = new List<string>
        {
            "mcp",
            "--archive", snapshot.ArchivePath,
            "--manifest", snapshot.ManifestPath,
            "--workspace", task.Directory,
            "--in-process-execution",
            "--no-assembly-copy",
            "--no-run-csv",
            "--log-file", Path.Combine(directory, "worker.log"),
        };

        if (!string.IsNullOrWhiteSpace(metadata.RootType))
        {
            args.Add("--root-type");
            args.Add(metadata.RootType);
        }

        args.AddRange(hostArguments);
        return CliOptions.Parse([.. args]);
    }

    private static AIFunctionArguments BuildArguments(string? tool, Dictionary<string, JsonElement>? source)
    {
        var arguments = new AIFunctionArguments();
        if (source is null) return arguments;

        foreach (var pair in source)
        {
            // 任务模式只有一个归档；模型传路径不能改变保存目标。
            if (string.Equals(tool, "SaveArchive", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(pair.Key, "path", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            arguments[pair.Key] = pair.Value;
        }

        return arguments;
    }

    private static string ResultText(object? result)
        => result switch
        {
            null => "",
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString() ?? "",
            JsonElement element => element.GetRawText(),
            _ => JsonSerializer.Serialize(result, ResultJson),
        };

    private static bool IsErrorResult(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("status", out var status) &&
                   string.Equals(status.GetString(), "error", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsDryRun(Dictionary<string, JsonElement>? source)
        => source is not null &&
           source.TryGetValue("dryRun", out var dryRun) &&
           dryRun.ValueKind is JsonValueKind.True;

    private static TaskMetadata UpdateSavedMetadata(TaskDirectory task, TaskMetadata metadata)
    {
        var hashes = new Dictionary<string, string>(metadata.Hashes, StringComparer.Ordinal)
        {
            [TaskLayout.ArchiveRelativePath] = TaskImporter.HashFile(task.ArchivePath),
        };

        var next = metadata with
        {
            Revision = metadata.Revision + 1,
            UpdatedAt = DateTimeOffset.UtcNow,
            Hashes = hashes,
        };
        task.Write(next);
        return next;
    }

    private static async Task<(TaskMetadata? Metadata, string? Error)> SaveAsync(
        TaskDirectory task,
        Dictionary<string, TaskToolDescriptor> lookup,
        TaskMetadata metadata,
        CancellationToken ct)
    {
        if (!lookup.TryGetValue("SaveArchive", out var save))
            return (null, "SaveArchive is not available under this tool policy.");

        try
        {
            var result = await save.Function.InvokeAsync(new AIFunctionArguments(), ct).ConfigureAwait(false);
            var text = ResultText(result);
            if (IsErrorResult(text)) return (null, text);
            return (UpdateSavedMetadata(task, metadata), null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    private static string? Next(string[] args, ref int index)
        => ++index < args.Length ? args[index] : null;

    private static int ReadInt(string[] args, ref int index)
    {
        var text = Next(args, ref index);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    private static int Usage(string message)
    {
        Console.Error.WriteLine($"taskworker: {message}");
        return 2;
    }
}
