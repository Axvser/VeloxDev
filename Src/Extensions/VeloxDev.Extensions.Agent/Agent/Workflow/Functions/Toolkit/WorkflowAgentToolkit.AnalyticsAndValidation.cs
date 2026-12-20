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
    // ────────────────────────── Analytics Functions ──────────────────────────

    [Description("Gets statistics for a node: in-degree, out-degree, total connections, connected node IDs, slot utilization. Useful for understanding node importance and connectivity.")]
    private string GetNodeStatistics(
        [Description("Node index.")] int nodeIndex)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error) || node is null) return error;

        int inDegree = 0;
        int outDegree = 0;
        var connectedNodeIds = new HashSet<string>();

        foreach (var slot in node.Slots)
        {
            foreach (var target in slot.Targets)
            {
                outDegree++;
                if (target.Parent != null)
                    connectedNodeIds.Add(GetComponentId(target.Parent));
            }
            foreach (var source in slot.Sources)
            {
                inDegree++;
                if (source.Parent != null)
                    connectedNodeIds.Add(GetComponentId(source.Parent));
            }
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["nodeIndex"] = nodeIndex,
            ["id"] = GetComponentId(node),
            ["type"] = node.GetType().Name,
            ["inDegree"] = inDegree,
            ["outDegree"] = outDegree,
            ["totalConnections"] = inDegree + outDegree,
            ["connectedNodes"] = connectedNodeIds.Count,
            ["slotCount"] = node.Slots.Count,
            ["connectedNodeIds"] = VeloxJsonValue.From(connectedNodeIds.ToArray()),
        }.ToJson();
    }

    [Description("Lists all node and slot types that can be created: the concrete workflow component types the context tree carries that have a parameterless constructor.")]
    private string ListCreatableTypes()
    {
        var nodeTypes = new VeloxJsonArray();
        var slotTypes = new VeloxJsonArray();

        // 目录已经按四个组件接口分好了类，这里只要再问一句「能不能无参构造」。
        AppendCreatable("Nodes", nodeTypes);
        AppendCreatable("Slots", slotTypes);

        return new VeloxJsonObject
        {
            ["nodeTypes"] = nodeTypes,
            ["slotTypes"] = slotTypes,
        }.ToJson();

        void AppendCreatable(string kind, VeloxJsonArray into)
        {
            foreach (var root in new[] { AIContextTreeRegistry.FrameworkRoot, AIContextTreeRegistry.CustomerRoot })
            {
                foreach (var name in WorkflowAgentScope.TreeTypeNames($"{root}/Components/{kind}"))
                {
                    var accessor = AIContextTreeRegistry.FindAccessor(name);
                    if (accessor is null || !accessor.HasPublicParameterlessConstructor) continue;

                    into.Add(new VeloxJsonObject
                    {
                        ["fullName"] = name,
                        ["name"] = AgentTypeNames.Simple(name),
                    });
                }
            }
        }
    }

    [Description("Structural lint for the workflow: zero-size nodes, nodes with no slots, duplicate links, cycles (one error per back edge — compiled execution needs an acyclic graph), and SlotEnumerators with no selector (their ports cannot exist yet). Returns records with level / node / id / msg; cycles are errors, the rest are warnings or info.")]
    private string ValidateWorkflow()
    {
        var warnings = new VeloxJsonArray();

        for (int i = 0; i < Tree.Nodes.Count; i++)
        {
            var node = Tree.Nodes[i];
            var nodeId = GetComponentId(node);

            // Check zero size
            if (node.Size.Width <= 0 || node.Size.Height <= 0)
                warnings.Add(new VeloxJsonObject { ["level"] = "error", ["node"] = i, ["id"] = nodeId, ["msg"] = $"Node has zero/negative size ({node.Size.Width}×{node.Size.Height})." });

            // Check isolated node (no connections at all)
            bool hasAnyConnection = false;
            foreach (var slot in node.Slots)
            {
                if (slot.Targets.Count > 0 || slot.Sources.Count > 0)
                {
                    hasAnyConnection = true;
                    break;
                }
            }
            if (!hasAnyConnection && node.Slots.Count > 0)
                warnings.Add(new VeloxJsonObject { ["level"] = "warn", ["node"] = i, ["id"] = nodeId, ["msg"] = "Node is isolated (has slots but no connections)." });

            // Check node with no slots
            if (node.Slots.Count == 0)
                warnings.Add(new VeloxJsonObject { ["level"] = "info", ["node"] = i, ["id"] = nodeId, ["msg"] = "Node has no slots." });

            // A slot that has a visual port but no connection is not an error; a SlotEnumerator that has
            // no selector at all is: its ports cannot exist until SetEnumSlotCollection runs.
            foreach (var prop in PropertiesOf(node))
            {
                if (!prop.IsSlotEnumerator) continue;
                if (prop.Get(node) is IConditionalSlotProvider provider && provider.SelectorType is null)
                    warnings.Add(new VeloxJsonObject
                    {
                        ["level"] = "warn",
                        ["node"] = i,
                        ["id"] = nodeId,
                        ["msg"] = $"SlotEnumerator '{prop.Name}' has no selector; configure it with SetEnumSlotCollection.",
                    });
            }
        }

        // A cycle cannot compile. Report each back edge once, with the node that closes it.
        var visibleLinks = Tree.Links.Where(l => l.IsVisible && l.Sender?.Parent is not null && l.Receiver?.Parent is not null).ToList();
        var adjacency = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var link in visibleLinks)
        {
            var from = GetComponentId(link.Sender!.Parent!);
            var to = GetComponentId(link.Receiver!.Parent!);
            if (!adjacency.TryGetValue(from, out var targets)) adjacency[from] = targets = [];
            targets.Add(to);
        }

        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0 unvisited, 1 in stack, 2 done
        var reported = new HashSet<string>(StringComparer.Ordinal);
        void Walk(string id)
        {
            state[id] = 1;
            if (adjacency.TryGetValue(id, out var targets))
            {
                foreach (var next in targets)
                {
                    state.TryGetValue(next, out var colour);
                    if (colour == 1)
                    {
                        var key = $"{id}→{next}";
                        if (reported.Add(key))
                            warnings.Add(new VeloxJsonObject { ["level"] = "error", ["msg"] = $"Cycle detected on connection {key}; compiled execution requires an acyclic graph." });
                        continue;
                    }
                    if (colour == 0) Walk(next);
                }
            }
            state[id] = 2;
        }
        foreach (var id in adjacency.Keys)
            if (!state.ContainsKey(id)) Walk(id);

        // Check for duplicate connections
        var seenLinks = new HashSet<string>();
        foreach (var link in Tree.Links)
        {
            if (!link.IsVisible) continue;
            var key = $"{GetComponentId(link.Sender)}→{GetComponentId(link.Receiver)}";
            if (!seenLinks.Add(key))
                warnings.Add(new VeloxJsonObject { ["level"] = "warn", ["id"] = GetComponentId(link), ["msg"] = $"Duplicate connection: {key}." });
        }

        // 宿主程序集注册的领域校验器排在结构检查之后，共用同一份记录形状；一个校验器抛错不能带走整次检查。
        // 进程级注册表与树 graph scope 里的校验器取并集：前者兼容模块初始化器，后者按树隔离。
        var validators = new List<IWorkflowTreeValidator>(WorkflowValidation.Snapshot());
        foreach (var scoped in AgentServiceLookup.All<IWorkflowTreeValidator>(Tree))
        {
            if (!validators.Contains(scoped)) validators.Add(scoped);
        }

        foreach (var validator in validators)
        {
            try
            {
                var issues = validator.Validate(Tree);
                if (issues is null) continue;

                foreach (var issue in issues)
                {
                    var record = new VeloxJsonObject
                    {
                        ["level"] = issue.Level,
                        ["node"] = issue.NodeIndex,
                        ["msg"] = issue.Message,
                        ["validator"] = validator.Name,
                    };
                    if (!string.IsNullOrWhiteSpace(issue.ComponentId)) record["id"] = issue.ComponentId;
                    if (!string.IsNullOrWhiteSpace(issue.Code)) record["code"] = issue.Code;
                    warnings.Add(record);
                }
            }
            catch (Exception ex)
            {
                warnings.Add(new VeloxJsonObject
                {
                    ["level"] = "warn",
                    ["msg"] = $"Validator '{validator.Name}' failed: {ex.Message}",
                    ["validator"] = validator.Name,
                });
            }
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["nodeCount"] = Tree.Nodes.Count,
            ["linkCount"] = Tree.Links.Count(l => l.IsVisible),
            ["warningCount"] = warnings.Count,
            ["warnings"] = warnings,
        }.ToJson();
    }
}
