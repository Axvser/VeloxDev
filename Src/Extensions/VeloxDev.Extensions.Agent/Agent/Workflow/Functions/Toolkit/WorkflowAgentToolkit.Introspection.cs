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
    // ────────────────────────── Introspection Functions ──────────────────────────

    [Description("Gets JSON schema of a .NET type by full name. Returns properties, types, defaults. maxChars caps the document; an over-long schema is replaced by a truncation envelope naming the original length.")]
    private string GetTypeSchema(
        [Description("Fully-qualified type name.")] string fullTypeName,
        [Description("Maximum characters of the schema document. 0 = no cap.")] int maxChars = 32768)
    {
        var type = TypeIntrospector.ResolveType(fullTypeName);
        if (type == null)
            return Error($"Type '{fullTypeName}' not found.");

        return CapText(TypeIntrospector.GetTypeSchema(type, _scope.Permissions), maxChars, "type schema");
    }

    [Description("Patches custom properties on a node. Rejects: command-backed props (Anchor,Size), framework-managed props (Parent,Slots,RuntimeId,Helper), and source-gen slot props (InputSlot,OutputSlot etc). Use dedicated tools for those. NOT undoable: direct property writes are not history entries.")]
    private string PatchNodeProperties(
        [Description("Node index.")] int nodeIndex,
        [Description("JSON patch object, e.g. '{\"Title\":\"New\"}'.")] string jsonPatch)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var result = AgentPropertyPatcher.Apply(node, jsonPatch, WorkflowPropertyPatchPolicy.Instance, _scope.Permissions);
        RefreshSlotAnchorsIfEnumSlotNode(node);
        return FormatPatchResult(result);
    }

    [Description("Patches custom properties on any component by runtime ID. Same rejection rules as PatchNodeProperties, and likewise NOT undoable.")]
    private string PatchComponentById(
        [Description("Runtime ID of the component.")] string runtimeId,
        [Description("JSON patch object.")] string jsonPatch)
    {
        var component = FindComponentById(runtimeId);
        if (component == null) return Error($"Component '{runtimeId}' not found.");
        var result = AgentPropertyPatcher.Apply(component, jsonPatch, WorkflowPropertyPatchPolicy.Instance, _scope.Permissions);
        if (component is INodeComponent patchedNode)
            RefreshSlotAnchorsIfEnumSlotNode(patchedNode);
        return FormatPatchResult(result);
    }

    // ────────────────────────── Progressive Context Functions ──────────────────────────

    [Description("High-level summary: node/link counts, distinct types, tree ID. Call first to orient.")]
    private string GetWorkflowSummary()
    {
        var nodeTypes = Tree.Nodes.Select(n => n.GetType().Name).Distinct().ToArray();
        var obj = new VeloxJsonObject
        {
            ["treeId"] = GetComponentId(Tree),
            ["treeType"] = Tree.GetType().Name,
            ["nodeCount"] = Tree.Nodes.Count,
            ["linkCount"] = Tree.Links.Count(l => l.IsVisible),
            ["nodeTypes"] = VeloxJsonValue.From(nodeTypes),
        };
        return obj.ToJson();
    }

    [Description("Gets AgentContext docs for a .NET type. Use to learn about properties/commands on demand. The language argument maps any value containing 'Chinese' to Chinese and every other value to English. maxChars caps the document; an over-long table is replaced by a truncation envelope naming the original length.")]
    private string GetComponentContext(
        [Description("Fully-qualified type name.")] string fullTypeName,
        [Description("A language name; 'Chinese' (or a name containing it) selects Chinese, anything else English.")] string language = "English",
        [Description("Maximum characters of the documentation. 0 = no cap.")] int maxChars = 32768)
    {
        var lang = language is not null && language.Contains("Chinese", StringComparison.OrdinalIgnoreCase)
            ? AgentLanguages.Chinese
            : AgentLanguages.English;

        var type = TypeIntrospector.ResolveType(fullTypeName);
        if (type == null)
            return Error($"Type '{fullTypeName}' not found.");

        // 值对象（Anchor / Offset / CellKey 这类）在目录里是 Data 那一档：没有命令，也没有「权威默认值」可言。
        // 按 Type 的形状猜会把它渲染成 Class，与 ProvideFrameworkDataContext / SetData 给同一条目的形状不一致，
        // 而 Fields 那一档只有 Data 会读 —— 一个声明成字段的成员在 Class 下根本不会出现。
        var context = type.IsEnum
            ? AgentContextCollector.GetEnumContext(type, lang, _scope.Permissions)
            : type.IsInterface
                ? AgentContextCollector.GetInterfaceContext(type, lang, _scope.Permissions)
                : AgentContextTreeRenderer.TryEntry(type, out var entry, _scope.Permissions) && entry.Kind == AIContextNodeKind.DataType
                    ? AgentContextCollector.GetDataContext(type, lang, _scope.Permissions)
                    : AgentContextCollector.GetClassContext(type, lang, _scope.Permissions);

        return CapText(context, maxChars, "component context");
    }

    [Description("Lists commands on a node: name and parameter type.")]
    private string ListComponentCommands(
        [Description("Node index.")] int nodeIndex)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;

        var cmds = AgentCommandDiscoverer.DiscoverCommands(node, permissions: _scope.Permissions);
        var arr = new VeloxJsonArray();
        foreach (var cmd in cmds)
        {
            arr.Add(new VeloxJsonObject
            {
                ["n"] = cmd.Name,
                ["p"] = cmd.ParameterClrType?.Name ?? cmd.ParameterType,
            });
        }
        return arr.ToJson();
    }
}
