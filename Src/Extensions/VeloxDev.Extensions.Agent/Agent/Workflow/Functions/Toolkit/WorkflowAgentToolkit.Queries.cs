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
    // ────────────────────────── Query Functions ──────────────────────────

    [Description("Lists all nodes. Returns compact JSON: [{i,id,t,x,y,l,w,h,slots,...props}]. x/y/w/h are WORLD coordinates — the same frame CreateNode and SetNodePosition take, unaffected by the canvas zoom. Use GetNodeDetail for full info. maxNodes keeps the first N nodes; with a cap the reply becomes {status,totalNodes,returnedNodes,truncated,nodes} — check 'truncated' before treating it as the whole graph.")]
    private string ListNodes(
        [Description("Maximum nodes to return, from the start of the node list. 0 = all (the reply is then a bare array).")] int maxNodes = 0)
    {
        var nodes = Tree.Nodes;
        var limit = maxNodes > 0 ? Math.Min(maxNodes, nodes.Count) : nodes.Count;
        var result = new VeloxJsonArray();
        for (int i = 0; i < limit; i++)
        {
            var node = nodes[i];
            var world = node.GetWorldAnchor();
            var size = node.GetWorldSize();
            var obj = new VeloxJsonObject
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
            };
            AppendScalarProperties(obj, node);
            result.Add(obj);
        }

        if (maxNodes <= 0) return result.ToJson();

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["totalNodes"] = nodes.Count,
            ["returnedNodes"] = result.Count,
            ["truncated"] = result.Count < nodes.Count,
            ["nodes"] = result,
        }.ToJson();
    }

    [Description("Returns the nodes the user currently has selected for the Agent (Ctrl+click on a canvas node in the desktop demos). Use this when asked which node is selected, or when a request says 'the selected node'. An empty list means nothing is selected — do not infer a selection from ListNodes. The same selection is repeated in this turn's dynamic prompt under 'Current Node Selection'.")]
    private string GetAgentSelection()
    {
        var selected = Tree.GetAgentSelection();
        var nodes = new VeloxJsonArray();

        foreach (var node in selected)
        {
            nodes.Add(new VeloxJsonObject
            {
                ["i"] = IndexOfNode(node),
                ["id"] = GetComponentId(node),
                ["t"] = AgentTypeNames.SimpleOf(node),
            });
        }

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["count"] = selected.Count,
            ["nodes"] = nodes,
        }.ToJson();
    }

    [Description("Gets full detail of a node by index: properties, slots with connections. x/y/w/h are WORLD coordinates — the same frame CreateNode and SetNodePosition take, unaffected by the canvas zoom. Scalar/enum values longer than maxValueChars appear as {length,hash,readWith} instead of their text; read one back with ReadComponentProperty using this node's id and the property name. Use ListComponentCommands for commands.")]
    private string GetNodeDetail(
        [Description("Zero-based index of the node.")] int nodeIndex,
        [Description("Longest scalar/enum value to inline. Longer values become {length,hash,readWith}. 0 = no cap.")] int maxValueChars = 256)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        return BuildNodeDetailJson(node, nodeIndex, maxValueChars);
    }

    [Description("Gets full detail of a node by runtime ID. Stable across add/remove. Scalar/enum values longer than maxValueChars appear as {length,hash,readWith}; read one back with ReadComponentProperty using this id and the property name.")]
    private string GetNodeDetailById(
        [Description("Runtime ID of the node.")] string runtimeId,
        [Description("Longest scalar/enum value to inline. Longer values become {length,hash,readWith}. 0 = no cap.")] int maxValueChars = 256)
    {
        var (node, index) = FindNodeById(runtimeId);
        if (node == null)
            return Error(
                $"Node '{runtimeId}' not found. Runtime IDs belong to the currently loaded tree; after " +
                "LoadWorkflow / LoadWorkflowFromFile or a tree replacement, call ListNodes or FindNodes to get the current ID.");
        return BuildNodeDetailJson(node, index, maxValueChars);
    }

    private string BuildNodeDetailJson(INodeComponent node, int nodeIndex, int maxValueChars)
    {
        var world = node.GetWorldAnchor();
        var size = node.GetWorldSize();
        var obj = new VeloxJsonObject
        {
            ["i"] = nodeIndex,
            ["id"] = GetComponentId(node),
            ["t"] = node.GetType().Name,
            ["fullType"] = node.GetType().FullName,
            ["x"] = world.Horizontal,
            ["y"] = world.Vertical,
            ["l"] = world.Layer,
            ["w"] = size.Width,
            ["h"] = size.Height,
        };

        AppendScalarProperties(obj, node, maxValueChars);

        // Build slot→property name mapping for richer context
        var slotPropertyMap = BuildSlotPropertyMap(node);

        var slotsArr = new VeloxJsonArray();
        for (int s = 0; s < node.Slots.Count; s++)
        {
            var slot = node.Slots[s];
            var slotObj = new VeloxJsonObject
            {
                ["si"] = s,
                ["id"] = GetComponentId(slot),
                ["ch"] = slot.Channel.ToString(),
                ["st"] = slot.State.ToString(),
            };
            if (slotPropertyMap.TryGetValue(slot, out var propName))
                slotObj["prop"] = propName;

            if (slot.Targets.Count > 0)
            {
                var targets = new VeloxJsonArray();
                foreach (var t in slot.Targets)
                {
                    if (t.Parent != null)
                        targets.Add($"{GetComponentId(t.Parent)}:{GetComponentId(t)}");
                }
                slotObj["tgt"] = targets;
            }

            if (slot.Sources.Count > 0)
            {
                var sources = new VeloxJsonArray();
                foreach (var src in slot.Sources)
                {
                    if (src.Parent != null)
                        sources.Add($"{GetComponentId(src.Parent)}:{GetComponentId(src)}");
                }
                slotObj["src"] = sources;
            }

            AppendScalarProperties(slotObj, slot, maxValueChars);
            slotsArr.Add(slotObj);
        }
        obj["slots"] = slotsArr;

        return obj.ToJson();
    }

    [Description("Reads one scalar or enum property of any component (node, slot or link) by runtime ID, in chunks. Use this when GetNodeDetail or GetWorkflowState reports a value as {length,hash,readWith} — that descriptor means the text was too large to inline. offset and maxChars count UTF-16 characters. Pass the returned nextOffset back as offset to get the next chunk; nextOffset is null on the last chunk. totalLength and hash describe the whole value, so concatenating chunks in order rebuilds it exactly. To keep chunks from two versions apart, pass the hash from the first reply as expectedHash: if the value changed, the reply is status:'stale' with the new totalLength/hash and no chunk — restart at offset 0.")]
    private string ReadComponentProperty(
        [Description("Runtime ID of the component (node, slot or link).")] string runtimeId,
        [Description("Property name as reported by GetNodeDetail, GetWorkflowState or ListNodes.")] string propertyName,
        [Description("UTF-16 character offset into the value. Default 0.")] int offset = 0,
        [Description("Maximum characters in this chunk. Default 8192; must be positive and at most 65536.")] int maxChars = 8192,
        [Description("Optional hash of the whole value from an earlier reply. When supplied and the value differs, the reply is status:'stale'.")] string? expectedHash = null)
    {
        const int hardMaxChars = 65536;

        if (offset < 0)
            return PropertyReadError(runtimeId, propertyName, "offset must be 0 or greater.");
        if (maxChars <= 0)
            return PropertyReadError(runtimeId, propertyName, "maxChars must be greater than 0.");
        if (maxChars > hardMaxChars)
            return PropertyReadError(
                runtimeId, propertyName, $"maxChars must be at most {hardMaxChars}; {maxChars} is too large.");

        var component = FindComponentById(runtimeId);
        if (component is null)
            return PropertyReadError(
                runtimeId, propertyName,
                $"Component '{runtimeId}' was not found. Runtime IDs belong to the currently loaded tree; " +
                "after LoadWorkflow / LoadWorkflowFromFile or a tree replacement, call ListNodes or FindNodes to get the current ID.");

        object? raw = null;
        var found = false;
        foreach (var property in WorkflowStateTracker.ScalarProperties(component))
        {
            if (!string.Equals(property.Key, propertyName, StringComparison.Ordinal)) continue;
            raw = property.Value;
            found = true;
            break;
        }

        if (!found)
        {
            // 同一份 AIContext 数据能区分三种失败：没这个成员、有但不是标量、有但读不出来。
            var declared = FindProperty(component, propertyName);
            if (declared is null)
                return PropertyReadError(
                    runtimeId, propertyName,
                    $"Property '{propertyName}' was not found on {AgentTypeNames.SimpleOf(component)}. " +
                    "Check the spelling against GetNodeDetail or GetWorkflowState.");
            if (!declared.Value.CanRead)
                return PropertyReadError(
                    runtimeId, propertyName, $"Property '{propertyName}' is not readable.");
            if (declared.Value.Type is not { } declaredType
                || (!WorkflowStateTracker.IsScalarType(declaredType) && !declaredType.IsEnum))
                return PropertyReadError(
                    runtimeId, propertyName,
                    $"Property '{propertyName}' is not a scalar or enum ({declared.Value.Type?.Name ?? "unknown"}); " +
                    "ReadComponentProperty reads only scalar and enum values.");
            return PropertyReadError(
                runtimeId, propertyName,
                $"Property '{propertyName}' is declared as a scalar but could not be read from " +
                $"{AgentTypeNames.SimpleOf(component)}.");
        }

        // 状态快照与这里必须同源：CompactValue 的规范化文本同时给出长度与 FNV 指纹。
        var compact = CompactValue.Of(raw);
        var text = compact.Text ?? string.Empty;
        var totalLength = text.Length;
        var hash = compact.Hash;

        if (expectedHash is not null && !string.Equals(expectedHash, hash, StringComparison.OrdinalIgnoreCase))
        {
            var stale = new VeloxJsonObject
            {
                ["status"] = "stale",
                ["id"] = runtimeId,
                ["property"] = propertyName,
                ["offset"] = offset,
                ["maxChars"] = maxChars,
                ["totalLength"] = totalLength,
                ["hash"] = hash,
                ["expectedHash"] = expectedHash,
                ["nextOffset"] = VeloxJsonValue.Null,
                ["message"] = $"The value changed since expectedHash was captured (now {totalLength} characters, hash {hash}). " +
                              "No chunk was returned; restart at offset 0.",
            };
            if (raw is null) stale["null"] = true;
            return stale.ToJson();
        }

        string chunk;
        int? nextOffset;
        if (offset >= totalLength)
        {
            // 越过末尾是合法的：返回空块，不再指向下一块。
            chunk = string.Empty;
            nextOffset = null;
        }
        else
        {
            // 只有字符串按 maxChars 切；数字/布尔/枚举的文本一次性给完。
            var take = raw is string ? Math.Min(maxChars, totalLength - offset) : totalLength - offset;
            chunk = text.Substring(offset, take);
            var end = offset + take;
            nextOffset = end < totalLength ? end : null;
        }

        var result = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["id"] = runtimeId,
            ["property"] = propertyName,
            ["offset"] = offset,
            ["maxChars"] = maxChars,
            ["totalLength"] = totalLength,
            ["chunk"] = chunk,
            ["nextOffset"] = nextOffset.HasValue ? VeloxJsonValue.From(nextOffset.Value) : VeloxJsonValue.Null,
            ["hash"] = hash,
        };
        if (raw is null) result["null"] = true;
        return result.ToJson();
    }

    // 分块读的错误带上 id / property，模型不必从 message 里再解析它们。
    private static string PropertyReadError(string runtimeId, string propertyName, string message)
        => throw new AgentToolException(
            AgentToolErrorCodes.InvalidArgument,
            message,
            new Dictionary<string, object?> { ["id"] = runtimeId, ["property"] = propertyName });

    [Description("Lists visible connections, compact (id / sid / rid). Without arguments it keeps the original bare array. Pass nodeIndex to keep only links touching that node and direction to choose out / in / any; maxLinks + offset page the result. A filtered or paged reply is an envelope with total / returned / truncated / nextOffset.")]
    private string ListConnections(
        [Description("Optional node index. Only links whose sender or receiver belongs to this node are returned.")] int? nodeIndex = null,
        [Description("With nodeIndex: 'out' keeps links sent by the node, 'in' keeps links received by it, 'any' keeps both. Default 'any'.")] string direction = "any",
        [Description("Number of matching links to skip. Default 0.")] int offset = 0,
        [Description("Maximum links to return. 0 = all.")] int maxLinks = 0)
    {
        INodeComponent? node = null;
        if (nodeIndex.HasValue && !TryGetNode(nodeIndex.Value, out node, out var nodeError))
            return nodeError;

        var dir = (direction ?? "any").Trim().ToLowerInvariant();
        if (dir is not ("out" or "in" or "any"))
            return Error("direction must be 'out', 'in' or 'any'.");

        var matched = new List<ILinkComponent>();
        foreach (var link in Tree.Links)
        {
            if (!link.IsVisible) continue;

            if (node is not null)
            {
                var outgoing = ReferenceEquals(link.Sender?.Parent, node);
                var incoming = ReferenceEquals(link.Receiver?.Parent, node);
                var keep = dir switch
                {
                    "out" => outgoing,
                    "in" => incoming,
                    _ => outgoing || incoming,
                };
                if (!keep) continue;
            }

            matched.Add(link);
        }

        var bareArray = node is null && offset <= 0 && maxLinks <= 0;
        var skip = Math.Max(0, offset);
        var take = maxLinks > 0 ? maxLinks : matched.Count;
        var page = matched.Skip(skip).Take(take).ToList();

        var links = new VeloxJsonArray();
        foreach (var link in page)
        {
            links.Add(new VeloxJsonObject
            {
                ["id"] = GetComponentId(link),
                ["sid"] = link.Sender != null ? GetComponentId(link.Sender) : null,
                ["rid"] = link.Receiver != null ? GetComponentId(link.Receiver) : null,
            });
        }

        if (bareArray) return links.ToJson();

        var end = skip + page.Count;
        var envelope = new VeloxJsonObject
        {
            ["status"] = "ok",
            ["total"] = matched.Count,
            ["returned"] = page.Count,
            ["truncated"] = end < matched.Count,
            ["links"] = links,
        };
        if (end < matched.Count) envelope["nextOffset"] = end;
        return envelope.ToJson();
    }

    [Description("Scrolls the host's canvas so the node sits at the viewport center. Read-only with respect to the graph; returns an error when no surface navigator is attached (the host is not showing this tree). Zoom is preserved.")]
    private string LocateNode(
        [Description("Node index.")] int nodeIndex)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        return node.Locate()
            ? Ok($"Node {nodeIndex} centered in the viewport.")
            : Error("The node could not be located: no surface navigator is attached, or the node has no finite position.");
    }

    [Description("Scrolls the host's canvas so the slot's parent node sits at the viewport center. Read-only; returns an error when no surface navigator is attached.")]
    private string LocateSlot(
        [Description("Node index.")] int nodeIndex,
        [Description("Slot index within the node.")] int slotIndex)
    {
        if (!TryGetSlot(nodeIndex, slotIndex, out var slot, out var error)) return error;
        return slot!.Locate()
            ? Ok($"Slot [{nodeIndex}][{slotIndex}] centered in the viewport.")
            : Error("The slot could not be located: no surface navigator is attached, or its node has no finite position.");
    }

    [Description("Scrolls the host's canvas so the midpoint of the link's endpoint nodes sits at the viewport center. Read-only; returns an error when no surface navigator is attached.")]
    private string LocateLink(
        [Description("Link runtime ID.")] string linkId)
    {
        if (FindComponentById(linkId) is not ILinkComponent link)
            return Error($"Link '{linkId}' not found.");
        return link.Locate()
            ? Ok($"Link '{linkId}' centered in the viewport.")
            : Error("The link could not be located: no surface navigator is attached, or its endpoints have no finite position.");
    }
}
