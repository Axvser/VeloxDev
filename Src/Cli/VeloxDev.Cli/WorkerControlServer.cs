using Microsoft.Extensions.AI;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Serialization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VeloxDev.Cli;

/// <summary>Worker-side TCP control server. Node code and all live run handles stay in this process.</summary>
internal static class WorkerControlServer
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        string? archive = null, rootType = null, checkpoint = null, log = null, workspace = null, token = null;
        string? pluginAllowlist = null;
        var assemblies = new List<string>();
        var pluginSigners = new List<string>();
        var port = 0;
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--archive": archive = Next(args, ref i); break;
                case "--assembly": assemblies.Add(Next(args, ref i)); break;
                case "--root-type": rootType = Next(args, ref i); break;
                case "--checkpoint-file": checkpoint = Next(args, ref i); break;
                case "--log-file": log = Next(args, ref i); break;
                case "--workspace": workspace = Next(args, ref i); break;
                case "--plugin-allowlist": pluginAllowlist = Next(args, ref i); break;
                case "--plugin-signer": pluginSigners.Add(Next(args, ref i)); break;
                case "--control-token": token = Next(args, ref i); break;
                case "--control-port":
                    if (!int.TryParse(Next(args, ref i), out port) || port is < 0 or > 65535)
                    {
                        Console.Error.WriteLine("worker: --control-port requires a TCP port number");
                        return 2;
                    }
                    break;
                }
        }
        if (archive is null || token is null)
        {
            Console.Error.WriteLine("worker: --archive and --control-token are required");
            return 2;
        }

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        await WorkerProtocol.WriteAsync(Console.OpenStandardOutput(),
            new WorkerFrame { Event = "ready", Port = boundPort, Pid = Environment.ProcessId },
            cancellationToken).ConfigureAwait(false);

        using var accept = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        accept.CancelAfter(WorkerProtocol.AuthTimeoutMs);
        TcpClient client;
        try
        {
            client = await listener.AcceptTcpClientAsync(accept.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        finally
        {
            listener.Stop();
        }

        using var _ = client;
        await using var stream = client.GetStream();
        var auth = await WorkerProtocol.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
        if (auth is null || auth.Op != "auth" || !string.Equals(auth.Token, token, StringComparison.Ordinal))
        {
            await WorkerProtocol.WriteAsync(stream, new WorkerFrame { Ok = false, Error = "unauthorized" }, CancellationToken.None).ConfigureAwait(false);
            return 3;
        }

        WorkflowSession? session = null;
        WorkflowSession? nodeSession = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                idle.CancelAfter(WorkerProtocol.IdleTimeoutMs);
                WorkerFrame? frame;
                try { frame = await WorkerProtocol.ReadAsync(stream, idle.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return 0; }
                if (frame is null) return 0;

                if (frame.Op == "shutdown")
                {
                    await WorkerProtocol.WriteAsync(stream, new WorkerFrame { Id = frame.Id, Ok = true }, CancellationToken.None).ConfigureAwait(false);
                    return 0;
                }

                var response = new WorkerFrame { Id = frame.Id, Ok = true };
                try
                {
                    var request = new WorkerRequest { Id = frame.Id, Op = frame.Op ?? "" };
                    if (frame.Result is { } resultJson)
                    {
                        using var doc = JsonDocument.Parse(resultJson);
                        foreach (var property in doc.RootElement.EnumerateObject())
                            request.Args[property.Name] = property.Value.Clone();
                    }

                    if (request.Op == "start" || request.Op == "continue")
                    {
                        session?.DisposeAsync().AsTask().GetAwaiter().GetResult();
                        session = null;
                        var snapshot = request.String("archive") ?? archive;
                        var options = CliOptions.CreateWorker(
                            snapshot, assemblies, rootType, checkpoint, log, workspace, pluginAllowlist, pluginSigners);
                        session = WorkflowSession.Create(options, forceExecution: true);
                        response.Result = await InvokeAsync(session,
                            request.Op == "continue" ? "ContinueCompiledWorkflow" : "StartCompiledWorkflow",
                            request, cancellationToken).ConfigureAwait(false);
                    }
                    else if (request.Op == "load")
                    {
                        // 节点级执行有自己的快照会话，和正在跑的 run 句柄互不影响。
                        nodeSession?.DisposeAsync().AsTask().GetAwaiter().GetResult();
                        nodeSession = null;
                        var snapshot = request.String("archive") ?? archive;
                        var options = CliOptions.CreateWorker(
                            snapshot, assemblies, rootType, checkpoint, log, workspace, pluginAllowlist, pluginSigners);
                        nodeSession = WorkflowSession.Create(options, forceExecution: true);
                        response.Result = JsonSerializer.Serialize(new
                        {
                            status = "ok",
                            nodeCount = nodeSession.Scope.Tree.Nodes.Count,
                            linkCount = nodeSession.Scope.Tree.Links.Count,
                        });
                    }
                    else if (request.Op is "execute-node" or "execute-nodes" or "broadcast-node" or "reverse-broadcast-node")
                    {
                        if (nodeSession is null)
                        {
                            response.Ok = false;
                            response.Error = "No node session is active; call 'load' first.";
                        }
                        else
                        {
                            var tool = request.Op switch
                            {
                                "execute-node" => "ExecuteNode",
                                "execute-nodes" => "ExecuteNodes",
                                "broadcast-node" => "BroadcastNode",
                                "reverse-broadcast-node" => "ReverseBroadcastNode",
                                _ => throw new InvalidOperationException($"Unknown node operation '{request.Op}'."),
                            };
                            var text = await InvokeAsync(nodeSession, tool, request, cancellationToken).ConfigureAwait(false);
                            response.Result = WithStateFile(nodeSession, text);
                        }
                    }
                    else if (session is null)
                    {
                        response.Ok = false;
                        response.Error = "No worker session is active.";
                    }
                    else
                    {
                        var tool = request.Op switch
                        {
                            "pause" => "PauseCompiledRun",
                            "resume" => "ResumeCompiledRun",
                            "stop" => "StopCompiledRun",
                            "status" => "GetCompiledRunStatus",
                            "list" => "ListCompiledRuns",
                            _ => null,
                        };
                        if (tool is null)
                        {
                            response.Ok = false;
                            response.Error = $"Unknown worker operation '{request.Op}'.";
                        }
                        else
                        {
                            response.Result = await InvokeAsync(session, tool, request, cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception ex)
                {
                    response.Ok = false;
                    response.Error = ex.Message;
                }

                await WorkerProtocol.WriteAsync(stream, response, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            if (session is not null) await session.DisposeAsync().ConfigureAwait(false);
            if (nodeSession is not null) await nodeSession.DisposeAsync().ConfigureAwait(false);
        }
        return 0;
    }

    private static async Task<string> InvokeAsync(
        WorkflowSession session, string name, WorkerRequest request, CancellationToken ct)
    {
        var tool = session.Toolkit.CreateTools(WorkflowToolCategory.All)
            .OfType<AIFunction>()
            .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Worker tool '{name}' is unavailable.");
        var arguments = new AIFunctionArguments();
        if (request.Int("startNodeIndex") is { } start) arguments["startNodeIndex"] = start;
        if (request.Int("nodeIndex") is { } nodeIndex) arguments["nodeIndex"] = nodeIndex;
        if (request.Int("maxDataChars") is { } max) arguments["maxDataChars"] = max;
        if (request.Int("dataOffset") is { } offset) arguments["dataOffset"] = offset;
        if (request.Int("timeoutMs") is { } timeout) arguments["timeoutMs"] = timeout;
        if (request.String("seed") is { } seed) arguments["seed"] = seed;
        if (request.String("handle") is { } handle) arguments["handle"] = handle;
        if (request.String("nodeIndicesJson") is { } indices) arguments["nodeIndicesJson"] = indices;
        if (request.String("parameter") is { } parameter) arguments["parameter"] = parameter;
        return (await tool.InvokeAsync(arguments, ct).ConfigureAwait(false))?.ToString() ?? "";
    }

    // 节点级操作在 worker 的快照上执行；把 post-op 树写成 stateFile，父进程不自动合并。
    private static string WithStateFile(WorkflowSession session, string result)
    {
        try
        {
            var path = WorkerStatePaths.NewStateFile(session.Workspace);
            File.WriteAllText(path, session.Scope.Tree.Serialize(SerializationOptions.Create().WithCompact()));

            if (JsonNode.Parse(result) is JsonObject envelope)
            {
                envelope["stateFile"] = path;
                envelope["stateFileNote"] =
                    "The worker executed on its snapshot; adopt this file with LoadArchive to keep the changes.";
                return envelope.ToJsonString();
            }

            return result;
        }
        catch
        {
            // 写状态文件失败不能把工具结果变成另一个错误；调用方仍拿到原始结果。
            return result;
        }
    }

    private static string Next(string[] args, ref int index)
        => ++index < args.Length ? args[index] : throw new ArgumentException($"missing value after {args[index - 1]}");
}
