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

    [Description("Lists slot properties on a node: named single slots, slot collections, and SlotEnumerator properties. Each entry shows property name, kind, count, slot IDs and channel. SlotEnumerator entries also list each conditional slot's name, condition value, runtime ID and channel, plus currentSelectorType and allowedSelectorTypes.")]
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
                var items = new VeloxJsonArray();
                foreach (var item in enumerator.Slots)
                {
                    if (item.Slot is not { } s) continue;
                    var id = GetComponentId(s);
                    ids.Add(id);
                    items.Add(new VeloxJsonObject
                    {
                        ["name"] = item.Name,
                        ["value"] = item.Value?.ToString() ?? string.Empty,
                        ["id"] = id,
                        ["ch"] = s.Channel.ToString(),
                    });
                }

                var entry = new VeloxJsonObject
                {
                    ["name"] = prop.Name,
                    ["collection"] = true,
                    ["slotEnumerator"] = true,
                    ["count"] = ids.Count,
                    ["ids"] = ids,
                    ["items"] = items,
                    ["currentSelectorType"] = enumerator.SelectorTypeName,
                    ["hint"] = BuildSelectorHint(prop.Node, enumerator.SelectorType),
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

    [Description("Sets the selector of a SlotEnumerator on an existing node. For enum/bool, pass the type name in selectorTypeOrJson. For a non-enum ISlotProvider, pass JSON in selectorTypeOrJson and the type name in nonEnumTypeName. Rebuilding branches re-wires new branches onto previous downstream positions by position and restores connections for a reused type. Optional channel applies one SlotChannel to every generated slot.")]
    private async Task<string> SetEnumSlotCollection(
        [Description("Node index.")] int nodeIndex,
        [Description("Name of the slot collection or SlotEnumerator property, e.g. 'OutputSlots'.")] string propertyName,
        [Description("For enum/bool: fully-qualified type name (e.g. 'Demo.ViewModels.NetworkRequestMethod'). For non-enum ISlotProvider: JSON constructed after calling GetTypeSchema to understand the type structure.")] string selectorTypeOrJson,
        [Description("Only required for non-enum ISlotProvider selectors: the fully-qualified .NET type name. Call GetTypeSchema with this name first to inspect structure before constructing JSON. Leave empty for enum/bool selectors.")] string nonEnumTypeName = "",
        [Description("Optional channel to apply to every generated slot: 'None','OneTarget','OneSource','OneBoth','MultipleTargets','MultipleSources','MultipleBoth'. Empty leaves framework defaults.")] string channel = "",
        CancellationToken cancellationToken = default)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var prop = FindProperty(node, propertyName);
        if (prop is null) return Error($"Property '{propertyName}' not found on {AgentTypeNames.SimpleOf(node)}.");
        SlotChannel? forcedChannel = null;
        if (!string.IsNullOrWhiteSpace(channel))
        {
            if (!TryParseDefinedEnum(channel, out SlotChannel ch))
                return Error($"Invalid channel '{channel}'. Valid: {string.Join(", ", SelectorLabels(typeof(SlotChannel)))}.");
            forcedChannel = ch;
        }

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

                return await FinishEnumeratorAsync(targetType.FullName!, propertyName, enumerator, forcedChannel, cancellationToken);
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

            return await FinishEnumeratorAsync(selectorType.FullName!, propertyName, enumerator, forcedChannel, cancellationToken);
        }

        return Error($"Property '{propertyName}' is not a SlotEnumerator.");
    }

    private static async Task<string> FinishEnumeratorAsync(
        string selectorTypeName, string propertyName, IConditionalSlotProvider enumerator,
        SlotChannel? forcedChannel, CancellationToken cancellationToken)
    {
        if (forcedChannel is { } ch)
        {
            foreach (var item in enumerator.Slots)
            {
                if (item.Slot is { } slot && slot.Channel != ch)
                    await WaitForCommandAsync(slot.SetChannelCommand, ch, cancellationToken);
            }
        }
        return EnumeratorResult(selectorTypeName, propertyName, enumerator);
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

    private static string BuildSelectorHint(AIContextNode member, Type? currentSelectorType)
    {
        var allowed = member.References
            .Where(static r => r.Kind == AIContextRefKind.SlotSelectorType)
            .Select(static r => r.DeclaredName)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        static bool IsNonEnum(Type? type) => type is not null && !type.IsEnum && type != typeof(bool);
        var nonEnum = IsNonEnum(currentSelectorType)
            || allowed.Any(name => IsNonEnum(TypeIntrospector.ResolveType(name)));
        return nonEnum
            ? "Use SetEnumSlotCollection with selectorTypeOrJson holding the selector JSON and nonEnumTypeName set to the selector type (call GetTypeSchema first to inspect its structure)."
            : "Use SetEnumSlotCollection to set or change the enum/bool type.";
    }

    private static Dictionary<ISlotComponent, (string Name, object? Value)> BuildConditionalSlotMap(INodeComponent node)
    {
        var map = new Dictionary<ISlotComponent, (string, object?)>();
        foreach (var prop in PropertiesOf(node))
        {
            if (!prop.CanRead || !prop.IsSlotEnumerator) continue;
            if (prop.Get(node) is not IConditionalSlotProvider enumerator) continue;
            foreach (var item in enumerator.Slots)
                if (item.Slot is { } slot) map[slot] = (item.Name, item.Value);
        }
        return map;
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
