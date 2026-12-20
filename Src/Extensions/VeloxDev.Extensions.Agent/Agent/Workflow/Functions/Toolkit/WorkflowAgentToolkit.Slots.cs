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
    // ────────────────────────── Slot Collection Functions ──────────────────────────

    [Description("Lists slot properties on a node: named single slots, slot collection properties, and SlotEnumerator properties. Shows property name, whether it is a single slot, collection or SlotEnumerator, the current count and slot IDs.")]
    private string ListSlotProperties(
        [Description("Node index.")] int nodeIndex)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var result = new VeloxJsonArray();

        foreach (var prop in PropertiesOf(node))
        {
            if (!prop.CanRead) continue;

            // SlotEnumerator<TSlot>
            if (prop.IsSlotEnumerator)
            {
                if (prop.Get(node) is not IConditionalSlotProvider enumerator) continue;

                var ids = new VeloxJsonArray();
                foreach (var item in enumerator.Slots)
                {
                    if (item.Slot is { } s) ids.Add(GetComponentId(s));
                }

                var entry = new VeloxJsonObject
                {
                    ["name"] = prop.Name,
                    ["collection"] = true,
                    ["slotEnumerator"] = true,
                    ["count"] = ids.Count,
                    ["ids"] = ids,
                    ["currentSelectorType"] = enumerator.SelectorTypeName,
                    ["hint"] = "Use SetEnumSlotCollection to set or change the enum/bool type.",
                };

                // Expose allowed selector types from [SlotSelectors] on the enumerator property itself.
                var allowedNames = GetAllowedEnumTypeDisplayNames(prop.Node);
                if (!string.IsNullOrEmpty(allowedNames))
                    entry["allowedSelectorTypes"] = VeloxJsonValue.From(allowedNames.Split([", "], StringSplitOptions.RemoveEmptyEntries));

                result.Add(entry);
                continue;
            }

            if (prop.HoldsASingleSlot(node))
            {
                var slot = prop.Get(node) as ISlotComponent;
                result.Add(new VeloxJsonObject
                {
                    ["name"] = prop.Name,
                    ["collection"] = false,
                    ["id"] = slot != null ? GetComponentId(slot) : null,
                    ["ch"] = slot?.Channel.ToString(),
                });
            }
            else if (prop.IsSlotCollection)
            {
                var col = prop.Get(node) as IList;
                var ids = new VeloxJsonArray();
                if (col != null)
                {
                    foreach (var item in col)
                    {
                        if (item is ISlotComponent s)
                            ids.Add(GetComponentId(s));
                    }
                }
                var entry = new VeloxJsonObject
                {
                    ["name"] = prop.Name,
                    ["collection"] = true,
                    ["count"] = col?.Count ?? 0,
                    ["ids"] = ids,
                };

                result.Add(entry);
            }
        }
        return result.ToJson();
    }

    [Description("Adds a new slot to a collection property on a node (e.g. OutputSlots). The slot is created via the node's CreateSlotComponent infrastructure and registered through the node's CreateSlotCommand (the native slot-mount path).")]
    private async Task<string> AddSlotToCollection(
        [Description("Node index.")] int nodeIndex,
        [Description("Name of the slot collection property, e.g. 'OutputSlots'.")] string propertyName,
        [Description("Fully-qualified slot type name.")] string fullSlotTypeName,
        [Description("Channel: 'None','OneTarget','OneSource','OneBoth','MultipleTargets','MultipleSources','MultipleBoth'.")] string channel = "MultipleBoth",
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        if (!TryParseDefinedEnum(channel, out SlotChannel ch))
            return Error($"Invalid channel '{channel}'. Valid: {string.Join(", ", SelectorLabels(typeof(SlotChannel)))}.");
        var prop = FindProperty(node, propertyName);
        if (prop is null) return Error($"Property '{propertyName}' not found on {AgentTypeNames.SimpleOf(node)}.");
        // 枚举器也带 IsSlotCollection 标志（它确实是槽的集合），但它的条目不落在 IList 里 —— 它的槽由选择器
        // 决定，增删要走 SetEnumSlotCollection。先把它分出去，否则下面那句「集合是空的」会把模型引到错的方向。
        if (prop.Value.IsSlotEnumerator)
            return Error($"Property '{propertyName}' is a SlotEnumerator — its slots come from the selector, not from this tool. Use 'SetEnumSlotCollection' to rebuild them.");
        if (!prop.Value.IsSlotCollection)
            return Error($"Property '{propertyName}' is not a slot collection.");

        if (prop.Value.Get(node) is not IList col) return Error($"Collection '{propertyName}' is null.");

        var slotType = TypeIntrospector.ResolveType(fullSlotTypeName);
        if (slotType == null) return Error($"Type '{fullSlotTypeName}' not found.");
        if (!typeof(ISlotComponent).IsAssignableFrom(slotType))
            return Error($"'{fullSlotTypeName}' does not implement ISlotComponent.");

        var slotAccessor = AIContextTreeRegistry.FindAccessor(slotType.FullName ?? slotType.Name);
        if (slotAccessor is null) return Error($"Type '{fullSlotTypeName}' is not in the agent context tree.");
        if (!slotAccessor.HasPublicParameterlessConstructor)
            return Error($"Type '{fullSlotTypeName}' cannot be created with no arguments.");

        try
        {
            var slot = (ISlotComponent)slotAccessor.Create();
            slot.Channel = ch;

            // CreateSlotCommand mounts the slot into the node and its slot collections (the same
            // path a human triggers by adding a slot via the GUI). It produces the framework's
            // undo entry — the toolkit never Submit()s its own gesture.
            await WaitForCommandAsync(node.CreateSlotCommand, slot, cancellationToken);

            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["id"] = GetComponentId(slot),
                ["count"] = col.Count,
            }.ToJson();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Failed to add slot: {ex.Message}");
        }
    }

    [Description("Removes a slot from a collection property on a node by slot runtime ID. Triggers the slot's DeleteCommand (the native slot-removal path).")]
    private async Task<string> RemoveSlotFromCollection(
        [Description("Node index.")] int nodeIndex,
        [Description("Name of the slot collection property, e.g. 'OutputSlots'.")] string propertyName,
        [Description("Runtime ID of the slot to remove.")] string slotRuntimeId,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var prop = FindProperty(node, propertyName);
        if (prop is null) return Error($"Property '{propertyName}' not found on {AgentTypeNames.SimpleOf(node)}.");
        // 枚举器也带 IsSlotCollection 标志（它确实是槽的集合），但它的条目不落在 IList 里 —— 它的槽由选择器
        // 决定，增删要走 SetEnumSlotCollection。先把它分出去，否则下面那句「集合是空的」会把模型引到错的方向。
        if (prop.Value.IsSlotEnumerator)
            return Error($"Property '{propertyName}' is a SlotEnumerator — its slots come from the selector, not from this tool. Use 'SetEnumSlotCollection' to rebuild them.");
        if (!prop.Value.IsSlotCollection)
            return Error($"Property '{propertyName}' is not a slot collection.");

        if (prop.Value.Get(node) is not IList col) return Error($"Collection '{propertyName}' is null.");

        for (int i = 0; i < col.Count; i++)
        {
            if (col[i] is ISlotComponent slot && GetComponentId(slot) == slotRuntimeId)
            {
                var capturedSlot = slot;
                try
                {
                    await WaitForCommandAsync(capturedSlot.DeleteCommand, null, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return Error($"Failed to remove slot '{slotRuntimeId}': {ex.Message}");
                }
                return Ok($"Removed slot '{slotRuntimeId}' from '{propertyName}'. Count={col.Count}.");
            }
        }
        return Error($"Slot '{slotRuntimeId}' not found in '{propertyName}'.");
    }

    [Description("Sets the selector of a SlotEnumerator on an EXISTING node. enum/bool: pass the type name in 'selectorTypeOrJson' (e.g. 'Demo.NetworkRequestMethod', 'System.Boolean'). Non-enum ISlotProvider: GetTypeSchema(type) first, then pass JSON in 'selectorTypeOrJson' and the type name in 'nonEnumTypeName'. Do NOT delete/recreate the node. New branches are auto re-wired onto the previous branches' downstream (by position); a reused type's connections are restored — do NOT manually rewire.")]
    private string SetEnumSlotCollection(
        [Description("Node index.")] int nodeIndex,
        [Description("Name of the slot collection or SlotEnumerator property, e.g. 'OutputSlots'.")] string propertyName,
        [Description("For enum/bool: fully-qualified type name (e.g. 'Demo.ViewModels.NetworkRequestMethod'). For non-enum ISlotProvider: JSON constructed after calling GetTypeSchema to understand the type structure.")] string selectorTypeOrJson,
        [Description("Only required for non-enum ISlotProvider selectors: the fully-qualified .NET type name. Call GetTypeSchema with this name first to inspect structure before constructing JSON. Leave empty for enum/bool selectors.")] string nonEnumTypeName = "")
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var prop = FindProperty(node, propertyName);
        if (prop is null) return Error($"Property '{propertyName}' not found on {AgentTypeNames.SimpleOf(node)}.");

        // SlotEnumerator<TSlot> path
        if (prop.Value.IsSlotEnumerator)
        {
            if (prop.Value.Get(node) is not IConditionalSlotProvider enumerator)
                return Error($"SlotEnumerator '{propertyName}' is null.");

            // Determine whether we are in enum/bool mode or arbitrary-object mode
            bool isNonEnum = !string.IsNullOrWhiteSpace(nonEnumTypeName);

            if (isNonEnum)
            {
                // Non-enum path: deserialize JSON → concrete object, pass directly to SetSelector
                var targetType = TypeIntrospector.ResolveType(nonEnumTypeName);
                if (targetType == null) return Error($"Type '{nonEnumTypeName}' not found.");

                // Validate against [SlotSelectors] whitelist when present.
                if (prop.Value.Node.Has(AIContextFlags.HasSlotSelectors) && !IsEnumTypeAllowed(prop.Value.Node, targetType))
                {
                    var allowed = GetAllowedEnumTypeDisplayNames(prop.Value.Node);
                    return Error($"Selector type '{nonEnumTypeName}' is not allowed for '{propertyName}'. Allowed types: {allowed}");
                }

                object? selectorValue;
                try
                {
                    selectorValue = VeloxJsonSerializer.Deserialize(selectorTypeOrJson, targetType);
                }
                catch (Exception ex)
                {
                    // 解析不了的两种原因要分开说：类型名打得开但读写器没编出来，是「加 [Archivable]」，
                    // 而 JSON 写错了是别的问题。合成一句会把模型引到错的方向。
                    return VeloxJsonRegistry.ReaderFor(targetType) is null
                        ? Error($"'{nonEnumTypeName}' has no archive reader, so the host cannot rebuild it from JSON. " +
                                "A type takes part in the archive format only when the generator compiled a reader for it — " +
                                "add [Archivable] to it (or declare it from a type that is already in) and rebuild.")
                        : Error($"Failed to deserialize selector JSON as '{nonEnumTypeName}': {ex.Message}");
                }

                if (selectorValue == null) return Error($"Deserialized selector value is null.");
                if (!IsEnumeratorInstalled(enumerator, node)) return Error($"SlotEnumerator '{propertyName}' is not installed on node {nodeIndex} — mount the node first, then retry.");

                // SetSelector captures the previous state and submits its own undoable
                // ActionPair internally. Do NOT wrap it in another Submit here —
                // that would create nested undo entries and break Ctrl+Z semantics.
                try
                {
                    InvokeSetSelector(enumerator, selectorValue);
                }
                catch (Exception ex)
                {
                    return Error($"SetSelector failed: {ex.Message}");
                }

                return EnumeratorResult(targetType.FullName!, propertyName, enumerator);
            }

            // Enum/bool path (original behaviour)
            var selectorType = selectorTypeOrJson == "System.Boolean" || selectorTypeOrJson == "bool"
                ? typeof(bool)
                : TypeIntrospector.ResolveType(selectorTypeOrJson);
            if (selectorType == null) return Error($"Type '{selectorTypeOrJson}' not found.");
            if (!selectorType.IsEnum && selectorType != typeof(bool))
                return Error($"'{selectorTypeOrJson}' is not an enum or bool type. If you intended to pass a non-enum selector value, supply the type name in 'nonEnumTypeName' and JSON in 'selectorTypeOrJson'.");

            // Validate against [SlotSelectors] allowed types if present on the enumerator property.
            // Framework-owned enum types (SlotChannel, SlotState, …) are always valid regardless of
            // any developer-specified whitelist — they must never be blocked by [SlotSelectors].
            if (prop.Value.Node.Has(AIContextFlags.HasSlotSelectors) && !WorkflowAgentScope.IsFrameworkEnum(selectorType))
            {
                if (!IsEnumTypeAllowed(prop.Value.Node, selectorType))
                {
                    var allowed = GetAllowedEnumTypeDisplayNames(prop.Value.Node);
                    return Error($"Selector type '{selectorTypeOrJson}' is not allowed for '{propertyName}'. Allowed types: {allowed}");
                }
            }

            if (!IsEnumeratorInstalled(enumerator, node)) return Error($"SlotEnumerator '{propertyName}' is not installed on node {nodeIndex} — mount the node first, then retry.");

            // SetSelector captures the previous state (including old slots/links) and submits
            // its own undoable ActionPair internally. Call it directly — wrapping it in
            // another Submit created nested undo entries and required an anchor-refresh workaround.
            try
            {
                InvokeSetSelector(enumerator, selectorType);
            }
            catch (Exception ex)
            {
                return Error($"SetSelector failed: {ex.Message}");
            }

            return EnumeratorResult(selectorType.FullName!, propertyName, enumerator);
        }

        return Error($"Property '{propertyName}' is not a SlotEnumerator.");
    }

    /// <summary>
    /// The success shape both selector routes answer with: what was installed, and the slots that came of it.
    /// </summary>
    /// <remarks>
    /// The non-enum route used to answer without the slots — only <c>ok</c> and the type name. A model that had
    /// just handed over a provider therefore had no way to see what its JSON had produced, and the observed
    /// behaviour was a loop: set it, list it, set it again with fewer ports, list it again. Reporting the slots
    /// is what lets the caller stop, and it is what every other mutating tool here already does.
    /// </remarks>
    private static string EnumeratorResult(string selectorTypeName, string propertyName, IConditionalSlotProvider enumerator)
    {
        var slots = new VeloxJsonArray();
        foreach (var item in enumerator.Slots)
        {
            slots.Add(new VeloxJsonObject
            {
                ["id"] = GetComponentId(item.Slot),
                ["label"] = item.Name,
                ["value"] = item.Value?.ToString() ?? string.Empty,
            });
        }

        return new VeloxJsonObject
        {
            // `ok` 是这个工具一直以来的形状；`status` 是其余每个工具的形状，两个都发，
            // 免得只认 `status` 的读法把一次成功当成失败，转头去重试或改问宿主。
            ["status"] = "ok",
            ["ok"] = true,
            ["selectorType"] = selectorTypeName,
            ["property"] = propertyName,
            ["count"] = slots.Count,
            ["slots"] = slots,
        }.ToJson();
    }

    /// <summary>
    /// Builds a reverse map
    /// </summary>
    private static Dictionary<ISlotComponent, string> BuildSlotPropertyMap(INodeComponent node)
    {
        var map = new Dictionary<ISlotComponent, string>();

        foreach (var prop in PropertiesOf(node))
        {
            if (!prop.CanRead) continue;

            if (prop.HoldsASingleSlot(node))
            {
                if (prop.Get(node) is ISlotComponent slot)
                    map[slot] = prop.Name;
            }
            else if (prop.IsSlotEnumerator)
            {
                if (prop.Get(node) is not IConditionalSlotProvider enumerator) continue;

                for (int i = 0; i < enumerator.Slots.Count; i++)
                {
                    if (enumerator.Slots[i].Slot is { } s) map[s] = $"{prop.Name}[{i}]";
                }
            }
            else if (prop.IsSlotCollection)
            {
                if (prop.Get(node) is IList col)
                {
                    for (int i = 0; i < col.Count; i++)
                    {
                        if (col[i] is ISlotComponent s)
                            map[s] = $"{prop.Name}[{i}]";
                    }
                }
            }
        }
        return map;
    }
}
