using Microsoft.Extensions.AI;
using System.Linq;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

public sealed partial class WorkflowAgentToolkit : IDisposable
{
    [Description("Deletes several nodes and all connections touching them as one undoable step. Accepts a JSON array of node indices, e.g. [0,1,2]. Duplicates and out-of-range indices are skipped and reported; a node whose Deleting hook vetoes deletion stays in the tree. Undo restores the whole set and the nodes' original order in one step.")]
    private string DeleteNodes(
        [Description("JSON array of node indices, e.g. [0,1,2].")] string nodeIndicesJson)
    {
        if (!TryParseNodeIndices(nodeIndicesJson, out var indices, out var parseError))
            return Error(parseError);

        var (nodes, errors) = ResolveNodes(indices);
        if (nodes.Count == 0)
        {
            if (errors.Count == 0) return new VeloxJsonObject { ["status"] = "ok", ["requested"] = 0, ["deleted"] = 0, ["remaining"] = Tree.Nodes.Count }.ToJson();
            return Error("No valid node indices: " + errors[0]);
        }

        var group = Tree.SelectGroup(nodes);
        var deleted = group.Delete();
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

    [Description("Copies several nodes and the links between them as one undoable step, offset by (offsetX, offsetY) in view space (same delta semantics as MoveNode). Accepts a JSON array of node indices, e.g. [0,1,2]. Links crossing the selection boundary are not copied. Returns the new node indices and runtime ids.")]
    private string ForkNodes(
        [Description("JSON array of node indices, e.g. [0,1,2].")] string nodeIndicesJson,
        [Description("Horizontal offset in view-space px applied to every copy.")] double offsetX = 80,
        [Description("Vertical offset in view-space px applied to every copy.")] double offsetY = 80)
    {
        if (!TryParseNodeIndices(nodeIndicesJson, out var indices, out var parseError))
            return Error(parseError);

        var (nodes, errors) = ResolveNodes(indices);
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
            foreach (var clone in result.Nodes)
            {
                created.Add(new VeloxJsonObject
                {
                    ["i"] = IndexOfNode(clone),
                    ["id"] = GetComponentId(clone),
                    ["t"] = AgentTypeNames.SimpleOf(clone),
                });
            }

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

    [Description("Moves several nodes by the same relative offset as one call (same view-space delta semantics as MoveNode; not undoable). Accepts a JSON array of node indices, e.g. [0,1,2].")]
    private string MoveNodes(
        [Description("JSON array of node indices, e.g. [0,1,2].")] string nodeIndicesJson,
        [Description("Horizontal offset px.")] double offsetX,
        [Description("Vertical offset px.")] double offsetY,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryParseNodeIndices(nodeIndicesJson, out var indices, out var parseError))
            return Error(parseError);

        var (nodes, errors) = ResolveNodes(indices);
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

    private static bool TryParseNodeIndices(string json, out int[] indices, out string error)
    {
        try
        {
            indices = [.. ((VeloxJsonArray)VeloxJsonValue.Parse(json)).Select(t => ((VeloxJsonScalar)t).AsInt32())];
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            indices = [];
            error = $"Invalid JSON array: {ex.Message}";
            return false;
        }
    }

    private (List<INodeComponent> Nodes, List<string> Errors) ResolveNodes(int[] indices)
    {
        var nodes = new List<INodeComponent>();
        var errors = new List<string>();
        var seen = new HashSet<int>();
        foreach (var index in indices)
        {
            if (!seen.Add(index)) continue;
            if (index < 0 || index >= Tree.Nodes.Count)
            {
                errors.Add($"Index {index} out of range [0,{Tree.Nodes.Count}).");
                continue;
            }

            nodes.Add(Tree.Nodes[index]);
        }

        return (nodes, errors);
    }

    private static VeloxJsonArray ToJsonArray(List<string> items)
    {
        var array = new VeloxJsonArray();
        foreach (var item in items) array.Add(item);
        return array;
    }
}
