using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

public sealed partial class WorkflowAgentToolkit : IDisposable
{
    // ────────────────────────── Compiler Functions ──────────────────────────

    [Description("Compiles the workflow sub-graph from a node and returns the plan: mode, capabilities, nodes in drive order, edges, loop regions and per-node plans. role=Root (default) compiles downstream; role=Terminal compiles the node's ancestor cone. mode=Auto (default) analyzes the shape, or pass Pnfj, SeriesParallel, Dag or Cyclic. maxLoopIterations defaults to 8. summaryOnly=true returns only counts and nodeOrders; use InspectPlan for details.")]
    private Task<string> CompileWorkflow(
        [Description("Node index of the compile entry point (usually the controller/entry node).")] int startNodeIndex,
        [Description("Root (default) compiles downstream from the node; Terminal compiles the ancestor cone that computes this node.")] string role = "Root",
        [Description("Auto (default), Pnfj, SeriesParallel, Dag or Cyclic.")] string mode = "Auto",
        [Description("Iteration cap for loop regions that declare none. Default 8.")] int maxLoopIterations = 8,
        [Description("When true, a cycle with no finite bound compiles instead of failing.")] bool allowUnboundedCycles = false,
        [Description("Return only mode/capabilities/counts and nodeOrders; omit full graph entries. Use InspectPlan or InspectEngineGraph for details.")] bool summaryOnly = false,
        CancellationToken cancellationToken = default)
        => CompileRoleAsync(startNodeIndex, role, mode, maxLoopIterations, allowUnboundedCycles, summaryOnly, cancellationToken);

    [Description("Reverse-compiles a node's ancestor cone (Terminal role, read-only): the upstream producers feeding the node, traced backward from its input slots; returns the plan that computes just that node's result — mode, capabilities, nodes, edges, loop regions and every compiled node's plan. No controller/start node is needed: the cone's entry frontier is derived automatically. Sibling branches that cannot reach the node are absent. A cyclic ancestor cone is rejected (no finite forward decomposition ends at the target). summaryOnly=true returns only counts and nodeOrders.")]
    private Task<string> CompileNodeResult(
        [Description("Node index whose ancestor cone to compile (its output is what a terminal run would compute).")] int nodeIndex,
        [Description("Auto (default), Pnfj, SeriesParallel, Dag or Cyclic.")] string mode = "Auto",
        [Description("Iteration cap for loop regions that declare none. Default 8.")] int maxLoopIterations = 8,
        [Description("When true, a cycle with no finite bound compiles instead of failing.")] bool allowUnboundedCycles = false,
        [Description("Return only mode/capabilities/counts and nodeOrders; omit full graph entries. Use InspectPlan or InspectEngineGraph for details.")] bool summaryOnly = false,
        CancellationToken cancellationToken = default)
        => CompileRoleAsync(nodeIndex, "Terminal", mode, maxLoopIterations, allowUnboundedCycles, summaryOnly, cancellationToken);

    /// <summary>Shared compile-plan body for both compile roles.</summary>
    private async Task<string> CompileRoleAsync(
        int nodeIndex, string roleText, string modeText, int maxLoopIterations, bool allowUnboundedCycles,
        bool summaryOnly, CancellationToken ct)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;

        CompileRole? role;
        if (string.IsNullOrWhiteSpace(roleText) || string.Equals(roleText, "Root", StringComparison.OrdinalIgnoreCase))
            role = CompileRole.Root;
        else if (string.Equals(roleText, "Terminal", StringComparison.OrdinalIgnoreCase))
            role = CompileRole.Terminal;
        else
            return Error($"Unknown compile role '{roleText}'. Use Root or Terminal.");

        GraphMode? mode = null;
        if (!string.IsNullOrWhiteSpace(modeText) &&
            !string.Equals(modeText, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryParseDefinedEnum(modeText.Trim(), out GraphMode parsed))
                return Error($"Unknown graph mode '{modeText}'. Use Auto, Pnfj, SeriesParallel, Dag or Cyclic.");
            mode = parsed;
        }

        var options = new WorkflowCompileOptions
        {
            RequestedMode = mode,
            MaxLoopIterations = maxLoopIterations > 0 ? maxLoopIterations : 8,
            AllowUnboundedCycles = allowUnboundedCycles,
        };

        try
        {
            var graphs = await WorkflowEngine.CompileAsync(
                new WorkflowCompileRequest
                {
                    Node = node,
                    Role = role.Value,
                    Options = options,
                },
                ct);
            if (graphs.Count > 0) _lastCompiledGraph = graphs[0];

            var entries = new VeloxJsonArray();
            foreach (var g in graphs)
            {
                if (summaryOnly) AppendGraphSummary(entries, g, 0);
                else AppendGraphEntries(entries, g, 0);
            }

            var result = new VeloxJsonObject
            {
                ["status"] = "ok",
                ["role"] = role.Value.ToString(),
                ["requestedMode"] = mode?.ToString() ?? "Auto",
                ["graphCount"] = graphs.Count,
                ["nodeOrders"] = BuildCompileOrders(),
            };
            if (summaryOnly)
            {
                result["summaryOnly"] = true;
                result["graphs"] = entries;
            }
            else
            {
                result["entries"] = entries;
            }
            return result.ToJson();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Compile failed: {ex.Message}");
        }
    }

    [Description("Returns the plan of the most recent CompileWorkflow or CompileNodeResult call without recompiling: mode, capabilities, node plans, edges and loop regions. summaryOnly=true returns only counts and nodeOrders.")]
    private string InspectPlan(
        [Description("Return only mode/capabilities/counts and nodeOrders; omit node plans, edges and loops.")] bool summaryOnly = false)
    {
        if (_lastCompiledGraph?.Plan is not { } plan)
            return Error("No compiled plan yet. Call CompileWorkflow / CompileNodeResult first.");

        var result = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["mode"] = plan.Mode.ToString(),
            ["capabilities"] = plan.Capabilities.ToString(),
            ["nodeCount"] = plan.Nodes.Count,
            ["edgeCount"] = plan.Edges.Count,
            ["loopCount"] = plan.Loops.Count,
        };
        if (summaryOnly)
        {
            result["summaryOnly"] = true;
            result["nodeOrders"] = BuildCompileOrders();
        }
        else
        {
            result["nodePlans"] = BuildNodePlansJson(plan);
            result["edges"] = BuildPlanEdgesJson(plan);
            result["loops"] = BuildPlanLoopsJson(plan);
        }
        return result.ToJson();
    }

    [Description("Returns the executor-facing engine graph: engine nodes, slots, edges and loop regions with dense engine ids. Requires a prior CompileWorkflow or CompileNodeResult. summaryOnly=true returns only counts.")]
    private string InspectEngineGraph(
        [Description("Return only mode/capabilities/counts; omit engine nodes, slots, edges and regions.")] bool summaryOnly = false)
    {
        if (_lastCompiledGraph?.Plan is not { } plan)
            return Error("No compiled plan yet. Call CompileWorkflow / CompileNodeResult first.");

        var engine = ((IEngineGraphPlan)plan).EngineGraph;
        if (summaryOnly)
        {
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["summaryOnly"] = true,
                ["mode"] = engine.Mode.ToString(),
                ["capabilities"] = engine.Capabilities.ToString(),
                ["nodeCount"] = engine.NodeCount,
                ["slotCount"] = engine.SlotCount,
                ["edgeCount"] = engine.EdgeCount,
                ["regionCount"] = engine.RegionCount,
            }.ToJson();
        }

        var nodes = new VeloxJsonArray();
        foreach (var node in engine.Nodes)
        {
            nodes.Add(new VeloxJsonObject
            {
                ["id"] = node.Id,
                ["t"] = plan.Nodes[node.Id].GetType().Name,
                ["order"] = node.Order,
                ["join"] = node.JoinPolicy.ToString(),
                ["in"] = VeloxJsonValue.From(node.Incoming),
                ["out"] = VeloxJsonValue.From(node.Outgoing),
                ["inputs"] = VeloxJsonValue.From(node.InputNodes),
                ["slots"] = VeloxJsonValue.From(node.Slots),
                ["loopPath"] = VeloxJsonValue.From(node.LoopPath),
                ["innerRegion"] = node.InnermostRegionId,
                ["headerRegion"] = node.HeaderRegionId,
                ["sink"] = node.IsSink,
            });
        }

        var slots = new VeloxJsonArray();
        foreach (var slot in engine.Slots)
        {
            slots.Add(new VeloxJsonObject
            {
                ["id"] = slot.Id,
                ["node"] = slot.NodeId,
                ["role"] = slot.Role.ToString(),
                ["channel"] = slot.Channel.ToString(),
                ["in"] = VeloxJsonValue.From(slot.IncomingEdges),
                ["out"] = VeloxJsonValue.From(slot.OutgoingEdges),
            });
        }

        var edges = new VeloxJsonArray();
        foreach (var edge in engine.Edges)
        {
            edges.Add(new VeloxJsonObject
            {
                ["id"] = edge.Id,
                ["key"] = edge.Key,
                ["from"] = edge.SenderNodeId,
                ["to"] = edge.ReceiverNodeId,
                ["fromSlot"] = edge.SenderSlotId,
                ["toSlot"] = edge.ReceiverSlotId,
                ["conditional"] = edge.IsConditional,
                ["backEdge"] = edge.IsBackEdge,
                ["validation"] = edge.RequiresRuntimeValidation,
                ["region"] = edge.LoopRegionId,
            });
        }

        var regions = new VeloxJsonArray();
        foreach (var region in engine.Regions)
        {
            regions.Add(new VeloxJsonObject
            {
                ["id"] = region.Id,
                ["header"] = region.HeaderNodeId,
                ["parent"] = region.ParentId,
                ["depth"] = region.Depth,
                ["kind"] = region.Kind.ToString(),
                ["policy"] = region.Policy.ToString(),
                ["maxIterations"] = region.MaxIterations,
                ["body"] = VeloxJsonValue.From(region.Body),
                ["backEdges"] = VeloxJsonValue.From(region.BackEdges),
                ["children"] = VeloxJsonValue.From(region.ChildRegions),
                ["entries"] = region.Entries.Count,
            });
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["mode"] = engine.Mode.ToString(),
            ["capabilities"] = engine.Capabilities.ToString(),
            ["nodeCount"] = engine.NodeCount,
            ["slotCount"] = engine.SlotCount,
            ["edgeCount"] = engine.EdgeCount,
            ["regionCount"] = engine.RegionCount,
            ["nodes"] = nodes,
            ["slots"] = slots,
            ["edges"] = edges,
            ["regions"] = regions,
        }.ToJson();
    }

    [Description("Returns the current compile identity (Order) of every compiled node WITHOUT recompiling. Call CompileWorkflow / CompileNodeResult first to populate it.")]
    private string GetCompileStatus()
    {
        if (_lastCompiledGraph is null)
            return Error("No compiled plan yet. Call CompileWorkflow / CompileNodeResult first.");
        var orders = BuildCompileOrders();
        return new VeloxJsonObject { ["status"] = "ok", ["compiledNodes"] = orders.Count, ["nodes"] = orders }.ToJson();
    }

    [Description("Returns the tree's aggregate execution log — the chronological record of direct (non-compiler) executions appended by nodes (e.g. '01. EXEC Load Seed'). For the compiler run-session log, use a compiled run's 'logs' field instead. Pure query. maxEntries keeps the most recent N entries; 0 returns all.")]
    private string GetExecutionLog(
        [Description("Maximum entries to return, keeping the most recent. 0 = all.")] int maxEntries = 0)
    {
        var logs = new VeloxJsonArray();
        var total = 0;

        // The tree's execution log is a convention-named public property on the concrete tree view
        // model (e.g. TreeViewModel.ExecutionLog). The context tree is what says whether it is there.
        if (FindProperty(Tree, "ExecutionLog") is { } prop && prop.Get(Tree) is System.Collections.IEnumerable entries)
        {
            var all = entries.Cast<object?>().Where(e => e is not null).Select(e => e!.ToString()!).ToList();
            total = all.Count;
            var start = maxEntries > 0 ? Math.Max(0, total - maxEntries) : 0;
            for (var i = start; i < total; i++) logs.Add(all[i]);
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["entryCount"] = total,
            ["returnedCount"] = logs.Count,
            ["truncated"] = logs.Count < total,
            ["entries"] = logs,
        }.ToJson();
    }

    [Description("Serializes the current workflow tree. mode=full returns the library document unchanged when it fits the scope's result cap; over the cap it returns a truncation envelope and points at SaveWorkflowToFile. skeleton returns node positions/types and links without custom properties; summary returns counts and the type distribution. maxChars caps skeleton/summary; it is ignored for full.")]
    private string SerializeWorkflow(
        [Description("full | skeleton | summary. Default full.")] string mode = "full",
        [Description("Maximum characters for skeleton/summary; 0 = no cap. Ignored for full.")] int maxChars = 0)
    {
        var normalized = (mode ?? "full").Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "full":
            {
                var document = Tree.Serialize();
                var cap = _scope.MaxToolResultChars;
                if (cap <= 0 || document.Length <= cap) return document;

                return new VeloxJsonObject
                {
                    ["status"] = "truncated",
                    ["message"] = $"The workflow document was {document.Length} characters, over the {cap}-character result limit. " +
                                  "Write it with the host's file save tool (SaveWorkflowToFile when a workflow directory is configured), " +
                                  "or use skeleton/summary for inspection.",
                    ["originalLength"] = document.Length,
                    ["limit"] = cap,
                    ["suggestedTool"] = _scope.WorkflowDirectory is not null ? "SaveWorkflowToFile" : null,
                }.ToJson();
            }

            case "skeleton":
            {
                var nodes = new VeloxJsonArray();
                for (var i = 0; i < Tree.Nodes.Count; i++)
                {
                    var node = Tree.Nodes[i];
                    var world = node.GetWorldAnchor();
                    var size = node.GetWorldSize();
                    nodes.Add(new VeloxJsonObject
                    {
                        ["i"] = i,
                        ["id"] = GetComponentId(node),
                        ["t"] = node.GetType().Name,
                        ["x"] = world.Horizontal,
                        ["y"] = world.Vertical,
                        ["l"] = world.Layer,
                        ["w"] = size.Width,
                        ["h"] = size.Height,
                        ["slots"] = node.Slots.Count,
                    });
                }

                var links = new VeloxJsonArray();
                foreach (var link in Tree.Links)
                {
                    if (!link.IsVisible) continue;
                    links.Add(new VeloxJsonObject
                    {
                        ["id"] = GetComponentId(link),
                        ["sid"] = link.Sender != null ? GetComponentId(link.Sender) : null,
                        ["rid"] = link.Receiver != null ? GetComponentId(link.Receiver) : null,
                    });
                }

                var skeleton = new VeloxJsonObject
                {
                    ["status"] = "ok",
                    ["mode"] = "skeleton",
                    ["treeType"] = Tree.GetType().Name,
                    ["nodeCount"] = Tree.Nodes.Count,
                    ["linkCount"] = links.Count,
                    ["nodes"] = nodes,
                    ["links"] = links,
                };
                return CapText(skeleton.ToJson(), maxChars, "workflow skeleton");
            }

            case "summary":
            {
                var typeCounts = new VeloxJsonObject();
                foreach (var group in Tree.Nodes
                             .GroupBy(node => node.GetType().Name)
                             .OrderBy(group => group.Key, StringComparer.Ordinal))
                {
                    typeCounts[group.Key] = group.Count();
                }

                var slotCount = Tree.Nodes.Sum(node => node.Slots.Count);
                var connectedSlotCount = Tree.Nodes.Sum(node =>
                    node.Slots.Count(slot => slot.Targets.Count > 0 || slot.Sources.Count > 0));
                var summary = new VeloxJsonObject
                {
                    ["status"] = "ok",
                    ["mode"] = "summary",
                    ["treeType"] = Tree.GetType().Name,
                    ["treeId"] = GetComponentId(Tree),
                    ["nodeCount"] = Tree.Nodes.Count,
                    ["linkCount"] = Tree.Links.Count(link => link.IsVisible),
                    ["slotCount"] = slotCount,
                    ["connectedSlotCount"] = connectedSlotCount,
                    ["nodeTypes"] = typeCounts,
                };
                return CapText(summary.ToJson(), maxChars, "workflow summary");
            }

            default:
                return Error("mode must be 'full', 'skeleton' or 'summary'.");
        }
    }

    [Description("Replaces the current workflow tree with a graph restored from a document produced by SerializeWorkflow. The host must rebind its surface to the restored tree; this scope's tools follow it immediately. Uses the host's registered workflow loader, or TreeDefaultViewModel when none was registered.")]
    private string LoadWorkflow(
        [Description("The graph document produced by SerializeWorkflow.")] string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Error("A graph document is required.");
        var maxBytes = _scope.WorkflowFileMaxBytes;
        if (maxBytes > 0)
        {
            var byteCount = Encoding.UTF8.GetByteCount(json);
            if (byteCount > maxBytes)
                return Error($"The workflow document is {byteCount} bytes, over the {maxBytes}-byte limit (WorkflowFileMaxBytes). Raise it with SetWorkflowFileMaxBytes or use a smaller document.");
        }

        try
        {
            var restored = _scope.LoadWorkflow(json);
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["nodeCount"] = restored.Nodes.Count,
                ["linkCount"] = restored.Links.Count,
                ["requiresHostRebind"] = true,
                ["message"] = "The graph was restored. The host must bind its surface to the new tree.",
            }.ToJson();
        }
        catch (Exception ex)
        {
            return Error($"Failed to load the workflow: {ex.Message}");
        }
    }

    [Description("Writes the current workflow to a file under the host-configured workflow directory. The host must call SetWorkflowDirectory, otherwise this tool is absent. The path is relative, the write is atomic, a per-file .lock stops two processes writing the same file at once, and an existing file is kept as <path>.bak by default. Use this for documents larger than the result cap.")]
    private async Task<string> SaveWorkflowToFile(
        [Description("Relative path under the workflow directory, e.g. 'graph.json'.")] string path,
        [Description("compact | indented. Default compact.")] string format = "compact",
        [Description("Keep the previous file as <path>.bak before replacing it. Default true.")] bool backup = true)
    {
        if (!TryResolveWorkflowPath(path, out var full, out var pathError)) return pathError;

        var compact = string.Equals(format, "compact", StringComparison.OrdinalIgnoreCase);
        if (!compact && !string.Equals(format, "indented", StringComparison.OrdinalIgnoreCase))
            return Error("format must be 'compact' or 'indented'.");

        // 树是 UI 线程的：序列化与计数都先在这里做完，Task.Run 里只碰文件。
        var root = _scope.WorkflowDirectory!;
        var document = compact
            ? Tree.Serialize(SerializationOptions.Create().WithCompact())
            : Tree.Serialize(SerializationOptions.Create().WithIndented());
        var nodeCount = Tree.Nodes.Count;
        var linkCount = Tree.Links.Count;

        var written = await Task.Run(() => WriteWorkflowDocument(root, full, document, backup));
        if (written.Error is not null) return Error(written.Error);

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["path"] = full,
            ["bytes"] = written.Bytes,
            ["format"] = compact ? "compact" : "indented",
            ["nodeCount"] = nodeCount,
            ["linkCount"] = linkCount,
            ["backupPath"] = written.BackupPath,
        }.ToJson();
    }

    [Description("Restores the workflow from a file under the host-configured workflow directory. Replaces the current tree; the host must rebind on TreeChanged. Uses the host's registered workflow loader, or TreeDefaultViewModel when none was registered. A file larger than the scope's WorkflowFileMaxBytes is refused without being read.")]
    private async Task<string> LoadWorkflowFromFile(
        [Description("Relative path under the workflow directory.")] string path)
    {
        if (!TryResolveWorkflowPath(path, out var full, out var pathError)) return pathError;

        // 读文件放到线程池；大小上限在真正读之前查，超限的文件一个字节都不读。
        var maxBytes = _scope.WorkflowFileMaxBytes;
        var read = await Task.Run(() => ReadWorkflowDocument(full, maxBytes));
        if (read.Error is not null) return Error(read.Error);

        // 不能改成 ConfigureAwait(false)：换树是 UI 线程的事，续体必须回到调用线程。
        try
        {
            var restored = _scope.LoadWorkflow(read.Json!);
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["path"] = full,
                ["nodeCount"] = restored.Nodes.Count,
                ["linkCount"] = restored.Links.Count,
                ["requiresHostRebind"] = true,
                ["message"] = "The graph was restored. The host must bind its surface to the new tree.",
            }.ToJson();
        }
        catch (Exception ex)
        {
            return Error($"Failed to load the workflow: {ex.Message}");
        }
    }

    // 同一条路径上的并发写者用一个 .lock 文件互斥：先到者以 FileShare.None 打开它，后来者最多等 5 秒。
    // 只有真正打开它的那一方在 finally 里删除——后来者删掉别人的锁会让互斥形同虚设。
    private static readonly TimeSpan WorkflowFileLockWait = TimeSpan.FromSeconds(5);

    private static (string? Error, long Bytes, string? BackupPath) WriteWorkflowDocument(
        string root, string full, string document, bool backup)
    {
        FileStream? lockStream = null;
        string temp;
        string backupPath;
        string lockPath;
        try
        {
            // 兄弟路径也过沙箱：目录里一个同名链接不能让 .tmp/.bak/.lock 写到外面。
            temp = WorkflowFileSandbox.ResolveWithinRoot(root, full + ".tmp");
            backupPath = WorkflowFileSandbox.ResolveWithinRoot(root, full + ".bak");
            lockPath = WorkflowFileSandbox.ResolveWithinRoot(root, full + ".lock");
        }
        catch (Exception ex)
        {
            return ($"The workflow path could not be resolved safely: {ex.Message}", 0, null);
        }

        try
        {
            var directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    break;
                }
                catch (IOException) when (wait.Elapsed < WorkflowFileLockWait)
                {
                    Thread.Sleep(100);
                }
                catch (IOException)
                {
                    return (
                        "The workflow file is being written by another process. If no writer is active, "
                        + $"delete the stale lock file and retry: {lockPath}",
                        0,
                        null);
                }
            }

            if (backup && File.Exists(full)) File.Copy(full, backupPath, overwrite: true);

            File.WriteAllText(temp, document);
            if (File.Exists(full)) File.Replace(temp, full, null);
            else File.Move(temp, full);

            return (null, Encoding.UTF8.GetByteCount(document),
                backup && File.Exists(backupPath) ? backupPath : null);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best-effort cleanup */ }
            return ($"The workflow could not be written: {ex.Message}", 0, null);
        }
        finally
        {
            lockStream?.Dispose();
            if (lockStream is not null)
            {
                try { File.Delete(lockPath); } catch { /* best-effort cleanup */ }
            }
        }
    }

    private static (string? Json, string? Error) ReadWorkflowDocument(string full, int maxBytes)
    {
        try
        {
            if (!File.Exists(full)) return (null, $"The workflow file was not found: {full}");

            if (maxBytes > 0)
            {
                var length = new FileInfo(full).Length;
                if (length > maxBytes)
                    return (null,
                        $"The workflow file is {length} bytes, over the {maxBytes}-byte limit "
                        + "(WorkflowFileMaxBytes). Raise it with SetWorkflowFileMaxBytes or use a smaller file.");
            }

            return (File.ReadAllText(full), null);
        }
        catch (Exception ex)
        {
            return (null, $"The workflow file could not be read: {ex.Message}");
        }
    }

    private bool TryResolveWorkflowPath(string path, out string full, out string error)
    {
        full = "";
        if (_scope.WorkflowDirectory is not { } root)
        {
            error = Error(
                "No workflow directory is configured on the scope. The host must call SetWorkflowDirectory.");
            return false;
        }

        try
        {
            full = WorkflowFileSandbox.Resolve(root, path);
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = Error(ex.Message);
            return false;
        }
    }

    private VeloxJsonArray BuildCompileOrders()
    {
        var arr = new VeloxJsonArray();
        if (_lastCompiledGraph is not { } graph) return arr;

        // 编译身份归编译产物：不要按节点是否记录通知来筛选。
        for (int i = 0; i < Tree.Nodes.Count; i++)
        {
            var n = Tree.Nodes[i];
            if (graph.TryGetCompileInfo(n, out var info) && info is not null)
            {
                arr.Add(new VeloxJsonObject
                {
                    ["i"] = i,
                    ["id"] = GetComponentId(n),
                    ["t"] = n.GetType().Name,
                    ["order"] = info.Order,
                });
            }
        }
        return arr;
    }

    // 计划是编译产物的唯一内容：一行给出模式、能力、节点、边、循环区域与节点计划。
    private static void AppendGraphSummary(VeloxJsonArray entries, CompiledGraph graph, int depth)
    {
        if (graph.Plan is not { } plan) return;

        entries.Add(new VeloxJsonObject
        {
            ["depth"] = depth,
            ["type"] = "Plan",
            ["mode"] = plan.Mode.ToString(),
            ["capabilities"] = plan.Capabilities.ToString(),
            ["nodeCount"] = plan.Nodes.Count,
            ["edgeCount"] = plan.Edges.Count,
            ["loopCount"] = plan.Loops.Count,
        });
    }

    private static void AppendGraphEntries(VeloxJsonArray entries, CompiledGraph graph, int depth)
    {
        if (graph.Plan is not { } plan) return;

        var obj = new VeloxJsonObject
        {
            ["depth"] = depth,
            ["type"] = "Plan",
            ["mode"] = plan.Mode.ToString(),
            ["capabilities"] = plan.Capabilities.ToString(),
            ["nodes"] = VeloxJsonValue.From(plan.Nodes.Select(n => n.GetType().Name)),
            ["nodePlans"] = BuildNodePlansJson(plan),
            ["edges"] = BuildPlanEdgesJson(plan),
            ["loops"] = BuildPlanLoopsJson(plan),
        };
        entries.Add(obj);
    }

    private static VeloxJsonArray BuildNodePlansJson(GraphPlan plan)
    {
        var result = new VeloxJsonArray();
        for (var i = 0; i < plan.Nodes.Count; i++)
        {
            var node = plan.Nodes[i];
            var item = new VeloxJsonObject
            {
                ["i"] = i,
                ["t"] = node.GetType().Name,
            };
            if (plan.TryGetNodePlan(node, out var nodePlan) && nodePlan is not null)
            {
                item["order"] = nodePlan.Order;
                item["join"] = nodePlan.JoinPolicy.ToString();
                item["scc"] = nodePlan.SccId;
                item["loopDepth"] = nodePlan.LoopDepth;
                item["loopHeader"] = nodePlan.IsLoopHeader;
                item["loopPath"] = VeloxJsonValue.From(nodePlan.LoopPath);
                item["innerRegion"] = nodePlan.InnermostLoopRegionId;
                item["headerRegion"] = nodePlan.LoopHeaderRegionId;
                item["sink"] = nodePlan.IsSink;
                item["in"] = VeloxJsonValue.From(nodePlan.Incoming.Select(edge => edge.Id));
                item["out"] = VeloxJsonValue.From(nodePlan.Outgoing.Select(edge => edge.Id));
                item["inputs"] = VeloxJsonValue.From(nodePlan.InputNodes.Select(n => n.GetType().Name));
                if (nodePlan.Activation.Any)
                    item["activation"] = VeloxJsonValue.From(Enumerable.Range(0, nodePlan.Activation.Capacity)
                        .Where(nodePlan.Activation.IsSet));
            }
            result.Add(item);
        }

        return result;
    }

    private static VeloxJsonArray BuildPlanEdgesJson(GraphPlan plan)
    {
        var result = new VeloxJsonArray();
        foreach (var edge in plan.Edges)
        {
            var item = new VeloxJsonObject
            {
                ["id"] = edge.Id,
                ["key"] = edge.Key,
                ["from"] = edge.Sender.GetType().Name,
                ["to"] = edge.Receiver.GetType().Name,
                ["conditional"] = edge.IsConditional,
                ["backEdge"] = edge.IsBackEdge,
                ["validation"] = edge.RequiresRuntimeValidation,
                ["region"] = edge.LoopRegionId,
            };
            if (edge.RouteKey is not null) item["routeKey"] = edge.RouteKey.ToString();
            result.Add(item);
        }

        return result;
    }

    private static VeloxJsonArray BuildPlanLoopsJson(GraphPlan plan)
    {
        var result = new VeloxJsonArray();
        foreach (var loop in plan.Loops)
        {
            result.Add(new VeloxJsonObject
            {
                ["id"] = loop.Id,
                ["header"] = loop.Header.GetType().Name,
                ["parent"] = loop.ParentId,
                ["depth"] = loop.Depth,
                ["kind"] = loop.Kind.ToString(),
                ["policy"] = loop.Policy.ToString(),
                ["maxIterations"] = loop.MaxIterations,
                ["body"] = VeloxJsonValue.From(loop.Body.Select(n => n.GetType().Name)),
                ["backEdges"] = VeloxJsonValue.From(loop.BackEdges.Select(edge => edge.Id)),
                ["entries"] = loop.Entries.Count,
            });
        }

        return result;
    }
}
