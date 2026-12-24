using Microsoft.Extensions.AI;
using System.Linq;
using System.Text.Json;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

public sealed partial class WorkflowAgentToolkit : IDisposable
{
    [Description("Deletes several nodes and all connections touching them as one undoable step. Accepts a JSON array of node indices, e.g. [0,1,2], as the array itself or as JSON text. Duplicates and out-of-range indices are skipped and reported; a node whose Deleting hook vetoes deletion stays in the tree. Undo restores the whole set and the nodes' original order in one step.")]
    private string DeleteNodes(
        [Description("JSON array of node indices, e.g. [0,1,2]. Pass the array itself or its JSON text.")] JsonElement nodeIndicesJson)
    {
        if (!TryParseNodeIndices(nodeIndicesJson, out var indices, out var parseError, out var errors))
            return Error(parseError);

        var (nodes, resolveErrors) = ResolveNodes(indices);
        errors.AddRange(resolveErrors);
        if (nodes.Count == 0)
        {
            if (errors.Count == 0) return new VeloxJsonObject { ["status"] = "ok", ["requested"] = 0, ["deleted"] = 0, ["remaining"] = Tree.Nodes.Count }.ToJson();
            return Error("No valid node indices: " + errors[0]);
        }

        var group = Tree.SelectGroup(nodes);
        var deleted = group.Delete();

        // Submit 会吞掉动作里的异常；以节点是否真的脱离树为准，不能把没删成的节点报成已删。
        var applied = 0;
        foreach (var node in nodes)
        {
            if (node.Parent != Tree) applied++;
        }
        if (applied != deleted)
        {
            errors.Add($"Deletion did not complete: {deleted} node(s) selected for removal, {applied} actually removed.");
            deleted = applied;
        }

        var result = new VeloxJsonObject
        {
            ["status"] = errors.Count == 0 && deleted == nodes.Count ? "ok" : "partial",
            ["requested"] = nodes.Count,
            ["deleted"] = deleted,
            ["skipped"] = nodes.Count - deleted,
            ["remaining"] = Tree.Nodes.Count,
        };
        if (errors.Count > 0) result["errors"] = ToJsonArray(errors);
        return result.ToJson();
    }

    [Description("Copies several nodes and the links between them as one undoable step, offset by (offsetX, offsetY) in view space (same delta semantics as MoveNode). Accepts a JSON array of node indices, e.g. [0,1,2], as the array itself or as JSON text. Links crossing the selection boundary are not copied. Returns the new node indices and runtime ids.")]
    private string ForkNodes(
        [Description("JSON array of node indices, e.g. [0,1,2]. Pass the array itself or its JSON text.")] JsonElement nodeIndicesJson,
        [Description("Horizontal offset in view-space px applied to every copy.")] double offsetX = 80,
        [Description("Vertical offset in view-space px applied to every copy.")] double offsetY = 80)
    {
        if (!TryParseNodeIndices(nodeIndicesJson, out var indices, out var parseError, out var errors))
            return Error(parseError);

        var (nodes, resolveErrors) = ResolveNodes(indices);
        errors.AddRange(resolveErrors);
        if (nodes.Count == 0)
        {
            if (errors.Count == 0) return Error("No node indices were supplied.");
            return Error("No valid node indices: " + errors[0]);
        }

        try
        {
            var group = Tree.SelectGroup(nodes);
            var result = group.Fork(new Offset(offsetX, offsetY));

            var created = new VeloxJsonArray();
            var missingNodes = 0;
            foreach (var clone in result.Nodes)
            {
                var index = IndexOfNode(clone);
                if (index < 0) missingNodes++;
                created.Add(new VeloxJsonObject
                {
                    ["i"] = index,
                    ["id"] = GetComponentId(clone),
                    ["t"] = AgentTypeNames.SimpleOf(clone),
                });
            }

            // Fork 的提交同样被 Submit 吞掉异常：复制体不在树里时不能报 ok。
            var missingLinks = 0;
            foreach (var link in result.Links)
            {
                if (!ContainsReference(Tree.Links, link)) missingLinks++;
            }
            if (missingNodes > 0 || missingLinks > 0)
                return Error($"Fork did not complete: {missingNodes} node(s) and {missingLinks} link(s) are missing from the tree.");

            var json = new VeloxJsonObject
            {
                ["status"] = errors.Count == 0 ? "ok" : "partial",
                ["nodes"] = result.Nodes.Count,
                ["links"] = result.Links.Count,
                ["created"] = created,
            };
            if (errors.Count > 0) json["errors"] = ToJsonArray(errors);
            return json.ToJson();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error($"Fork failed: {ex.Message}");
        }
    }

    [Description("Moves several nodes by the same relative offset as one call (same view-space delta semantics as MoveNode; not undoable). Accepts a JSON array of node indices, e.g. [0,1,2], as the array itself or as JSON text.")]
    private string MoveNodes(
        [Description("JSON array of node indices, e.g. [0,1,2]. Pass the array itself or its JSON text.")] JsonElement nodeIndicesJson,
        [Description("Horizontal offset px.")] double offsetX,
        [Description("Vertical offset px.")] double offsetY,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryParseNodeIndices(nodeIndicesJson, out var indices, out var parseError, out var errors))
            return Error(parseError);

        var (nodes, resolveErrors) = ResolveNodes(indices);
        errors.AddRange(resolveErrors);
        if (nodes.Count == 0)
        {
            if (errors.Count == 0) return new VeloxJsonObject { ["status"] = "ok", ["requested"] = 0, ["moved"] = 0 }.ToJson();
            return Error("No valid node indices: " + errors[0]);
        }

        int moved;
        try
        {
            var group = Tree.SelectGroup(nodes);
            moved = group.Move(new Offset(offsetX, offsetY));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error($"Move failed: {ex.Message}");
        }

        foreach (var node in nodes)
        {
            if (node.Parent == Tree) RefreshSlotAnchors(node);
        }

        var result = new VeloxJsonObject
        {
            ["status"] = errors.Count == 0 && moved == nodes.Count ? "ok" : "partial",
            ["requested"] = nodes.Count,
            ["moved"] = moved,
        };
        if (errors.Count > 0) result["errors"] = ToJsonArray(errors);
        return result.ToJson();
    }

    // 模型可能传原生数组，也可能传 JSON 文本；逐元素严格解析，非法元素报告后跳过，绝不回落成下标 0。
    private static bool TryParseNodeIndices(
        JsonElement nodeIndicesJson,
        out int[] indices,
        out string parseError,
        out List<string> errors)
    {
        indices = [];
        parseError = string.Empty;
        errors = [];

        if (nodeIndicesJson.ValueKind == JsonValueKind.String)
        {
            var text = nodeIndicesJson.GetString();
            if (text is null || string.IsNullOrWhiteSpace(text))
            {
                parseError = "Invalid JSON array: the value is empty.";
                return false;
            }

            try
            {
                using var document = JsonDocument.Parse(text);
                return TryParseNodeIndices(document.RootElement.Clone(), out indices, out parseError, out errors);
            }
            catch (JsonException ex)
            {
                parseError = $"Invalid JSON array: {ex.Message}";
                return false;
            }
        }

        if (nodeIndicesJson.ValueKind != JsonValueKind.Array)
        {
            parseError = "Invalid JSON array: expected a JSON array of node indices, e.g. [0,1,2].";
            return false;
        }

        var parsed = new List<int>();
        var position = 0;
        foreach (var item in nodeIndicesJson.EnumerateArray())
        {
            if (TryReadNodeIndex(item, out var index)) parsed.Add(index);
            else errors.Add($"Element {position} is not a node index: {item.GetRawText()}.");
            position++;
        }

        indices = parsed.ToArray();
        return true;
    }

    private static bool TryReadNodeIndex(JsonElement element, out int index)
    {
        index = 0;
        if (element.ValueKind == JsonValueKind.Number) return element.TryGetInt32(out index);
        if (element.ValueKind == JsonValueKind.String)
            return int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
        return false;
    }

    private (List<INodeComponent> Nodes, List<string> Errors) ResolveNodes(int[] indices)
    {
        var nodes = new List<INodeComponent>();
        var errors = new List<string>();
        var seen = new HashSet<int>();
        foreach (var index in indices)
        {
            if (!seen.Add(index))
            {
                errors.Add($"Duplicate index {index} skipped.");
                continue;
            }
            if (index < 0 || index >= Tree.Nodes.Count)
            {
                errors.Add($"Index {index} out of range [0,{Tree.Nodes.Count}).");
                continue;
            }

            nodes.Add(Tree.Nodes[index]);
        }

        return (nodes, errors);
    }

    private static bool ContainsReference<T>(IList<T> items, T item) where T : class
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], item)) return true;
        }
        return false;
    }

    private static VeloxJsonArray ToJsonArray(List<string> items)
    {
        var array = new VeloxJsonArray();
        foreach (var item in items) array.Add(item);
        return array;
    }
}
