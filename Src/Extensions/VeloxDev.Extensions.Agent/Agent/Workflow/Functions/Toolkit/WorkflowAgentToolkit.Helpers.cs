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
    // ────────────────────────── Helpers ──────────────────────────

    // [NotNullWhen] 是这套索引工具的地基：调用点清一色写 `if (!TryGetNode(...)) return ...;`，
    // 标了它之后 node 在那条守卫之后就是非空，25 处 `node` 才退得掉。netstandard2.0 没有这个
    // 特性，所以本程序集自带一份 —— 见 Compat/NotNullWhenAttribute.cs。
    private bool TryGetNode(int index, [NotNullWhen(true)] out INodeComponent? node, out string error)
    {
        node = null;
        error = string.Empty;
        if (index < 0 || index >= Tree.Nodes.Count)
        {
            error = Error($"Node index {index} out of range [0,{Tree.Nodes.Count}).");
            return false;
        }
        node = Tree.Nodes[index];
        return true;
    }

    private bool TryGetSlot(int nodeIndex, int slotIndex, [NotNullWhen(true)] out ISlotComponent? slot, out string error)
    {
        slot = null;
        if (!TryGetNode(nodeIndex, out var node, out error)) return false;
        if (slotIndex < 0 || slotIndex >= node.Slots.Count)
        {
            error = Error($"Slot index {slotIndex} out of range [0,{node.Slots.Count}) on node {nodeIndex}.");
            return false;
        }
        slot = node.Slots[slotIndex];
        return true;
    }

    private int IndexOfNode(INodeComponent node)
    {
        for (int i = 0; i < Tree.Nodes.Count; i++)
            if (ReferenceEquals(Tree.Nodes[i], node)) return i;
        return -1;
    }

    private (INodeComponent? node, int index) FindNodeById(string runtimeId)
    {
        // Resolve IDs the same way every other tool does (GetComponentId: the component's RuntimeId,
        // provided by its Helper) so an ID returned by ListNodes/GetNodeDetail always round-trips
        // through the by-id tools.
        for (int i = 0; i < Tree.Nodes.Count; i++)
        {
            if (string.Equals(GetComponentId(Tree.Nodes[i]), runtimeId, StringComparison.Ordinal))
                return (Tree.Nodes[i], i);
        }
        return (null, -1);
    }

    private object? FindComponentById(string runtimeId)
    {
        foreach (var node in Tree.Nodes)
        {
            if (GetComponentId(node) == runtimeId)
                return node;

            var propertySlots = BuildSlotPropertyMap(node).Keys;
            foreach (var slot in node.Slots.Concat(propertySlots).Distinct())
            {
                if (GetComponentId(slot) == runtimeId)
                    return slot;
            }
        }
        foreach (var link in Tree.Links)
        {
            if (GetComponentId(link) == runtimeId)
                return link;
        }
        if (GetComponentId(Tree) == runtimeId)
            return Tree;
        return null;
    }

    private static string GetComponentId(object component)
    {
        // Convention: every workflow component's Helper provides a stable RuntimeId (all default
        // templates implement IRuntimeIdentifiable). Falling back to GetHashCode would yield a value
        // that is neither stable across runs nor meaningful to the Agent — so a missing RuntimeId is
        // an error, not something to paper over.
        if (component is IRuntimeIdentifiable identifiable)
            return identifiable.RuntimeId;
        throw new InvalidOperationException(
            $"'{component.GetType().Name}' does not implement IRuntimeIdentifiable — a stable RuntimeId (declared on every workflow component; the generator emits it) is required.");
    }


    /// <summary>Every property the tree records for an object, including the ones it inherits.</summary>
    private static IEnumerable<TreeProperty> PropertiesOf(object target)
    {
        var accessor = AIContextTreeRegistry.FindAccessor(target);
        if (accessor is null) yield break;

        foreach (var node in AIContextDirectory.Shared.MembersAcross(accessor.TypeName, "Properties"))
        {
            var declaring = node.OwnerTypeName is { Length: > 0 } owner
                ? AIContextTreeRegistry.FindAccessor(owner) ?? accessor
                : accessor;

            yield return new TreeProperty(node.Name, node, declaring);
        }
    }

    /// <summary>One property by name, or <see langword="null"/> when the tree records none.</summary>
    private static TreeProperty? FindProperty(object target, string name)
    {
        foreach (var property in PropertiesOf(target))
        {
            if (string.Equals(property.Name, name, StringComparison.Ordinal)) return property;
        }

        return null;
    }

    /// <summary>Renders a compiled run's payload for the model.</summary>
    /// <remarks>
    /// <c>context.Result</c> is whatever the host's own business code put there — an arbitrary object that need
    /// not take part in the archive format. <see cref="VeloxJsonValue.From"/> throws for exactly those, and
    /// letting that escape would turn the whole status call into an error envelope — hiding the status the
    /// Agent asked for, over a payload it only wanted to look at. A payload the format cannot carry is
    /// reported as its text instead, the same fallback <c>AgentObjectToolkit</c> uses for a property value.
    /// </remarks>
    private static VeloxJsonValue DataJson(object? data)
    {
        if (data is null) return VeloxJsonValue.Null;

        try
        {
            return VeloxJsonValue.From(data);
        }
        catch
        {
            return data.ToString();
        }
    }

    /// <summary>
    /// Resolves a node-execution parameter according to <paramref name="mode"/>: auto parses valid JSON and
    /// keeps plain text as a string; json requires valid JSON; text always keeps the raw string.
    /// </summary>
    private static bool TryResolveNodeParameter(
        string? parameter, string? mode, out object? value, out string error)
    {
        value = parameter;
        error = string.Empty;
        var normalized = string.IsNullOrWhiteSpace(mode) ? "auto" : mode!.Trim().ToLowerInvariant();
        if (normalized == "text") return true;
        if (normalized == "auto")
        {
            if (string.IsNullOrWhiteSpace(parameter)) return true;
            try { value = VeloxJsonValue.Parse(parameter!).Materialize(); }
            catch { value = parameter; }
            return true;
        }
        if (normalized != "json")
        {
            error = $"Unknown parameterMode '{mode}'. Use auto, json or text.";
            return false;
        }
        if (parameter is null) { value = null; return true; }
        if (string.IsNullOrWhiteSpace(parameter))
        {
            error = "parameterMode 'json' requires a non-empty JSON parameter.";
            return false;
        }
        if (!LooksLikeJsonValue(parameter))
        {
            error = "Invalid JSON in 'parameter': expected a JSON object, array, string, number, boolean or null.";
            return false;
        }
        try { value = VeloxJsonValue.Parse(parameter).Materialize(); return true; }
        catch (Exception ex)
        {
            error = $"Invalid JSON in 'parameter': {ex.Message}";
            return false;
        }
    }

    private static bool LooksLikeJsonValue(string text)
    {
        if (text.Length == 0) return false;
        if (text[0] is '{' or '[' or '"') return true;
        if (text is "true" or "false" or "null") return true;
        return IsJsonNumber(text);
    }

    private static bool IsJsonNumber(string text)
    {
        var i = 0;
        if (text[i] == '-') i++;
        if (i >= text.Length) return false;
        if (text[i] == '0') i++;
        else if (text[i] >= '1' && text[i] <= '9') { i++; while (i < text.Length && char.IsDigit(text[i])) i++; }
        else return false;
        if (i < text.Length && text[i] == '.')
        {
            i++;
            if (i >= text.Length || !char.IsDigit(text[i])) return false;
            while (i < text.Length && char.IsDigit(text[i])) i++;
        }
        if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
        {
            i++;
            if (i < text.Length && (text[i] == '+' || text[i] == '-')) i++;
            if (i >= text.Length || !char.IsDigit(text[i])) return false;
            while (i < text.Length && char.IsDigit(text[i])) i++;
        }
        return i == text.Length;
    }

    // 文本型结果的同一条规矩：超限时留下预览与原始长度，而不是让全局兜底把整段换成一句提示。
    private static string CapText(string text, int maxChars, string what)
    {
        if (maxChars <= 0 || text.Length <= maxChars) return text;

        return new VeloxJsonObject
        {
            ["status"] = "truncated",
            ["message"] = $"The {what} was {text.Length} characters, over the {maxChars}-character limit. Narrow the request, or inspect it in pieces.",
            ["originalLength"] = text.Length,
            ["limit"] = maxChars,
            ["preview"] = text.Substring(0, maxChars),
        }.ToJson();
    }

    // 载荷分块与 ReadComponentProperty 同一套偏移语义：UTF-16 字符、nextOffset 为 null 表示最后一块。
    // 未分页且不超限时保留原载荷的形状，模型不必为一个完整的小值额外解包。
    private static (VeloxJsonValue Data, bool Complete) PagedRunData(
        object? data, int maxDataChars, int dataOffset)
    {
        var value = DataJson(data);
        var canonical = value.ToJson();

        if (dataOffset == 0 && (maxDataChars <= 0 || canonical.Length <= maxDataChars))
            return (value, true);

        var totalLength = canonical.Length;
        string chunk;
        int? nextOffset;
        if (dataOffset >= totalLength)
        {
            // 越过末尾是合法的：空块且没有下一块，调用方据此确认自己已经读完了。
            chunk = string.Empty;
            nextOffset = null;
        }
        else
        {
            var take = maxDataChars <= 0
                ? totalLength - dataOffset
                : Math.Min(maxDataChars, totalLength - dataOffset);
            chunk = canonical.Substring(dataOffset, take);
            var end = dataOffset + take;
            nextOffset = end < totalLength ? end : null;
        }

        var paged = new VeloxJsonObject
        {
            ["status"] = "truncated",
            ["dataOffset"] = dataOffset,
            ["maxChars"] = maxDataChars,
            ["totalLength"] = totalLength,
            // 与 ReadComponentProperty 共用的 FNV-1a 指纹，用来确认各块拼自同一份载荷。
            ["hash"] = WorkflowValueHash.Of(canonical),
            ["chunk"] = chunk,
            ["nextOffset"] = nextOffset.HasValue ? VeloxJsonValue.From(nextOffset.Value) : VeloxJsonValue.Null,
        };
        return (paged, nextOffset is null);
    }

    /// <summary>A node's position in the <b>world</b> frame — the one the placement tools take.</summary>
    /// <remarks>
    /// <para>
    /// A node's <c>Anchor</c> getter is <b>collapsed by the canvas scale</b> (<c>Anchor.Collapse</c>, so it
    /// renders correctly on a zoomed canvas); the field behind it keeps the world value, and that is the value
    /// <c>CreateNode</c> / <c>SetNodePosition</c> write and the archive stores.
    /// </para>
    /// <para>
    /// Reading the getter therefore answered in a different frame from the one the write side speaks: a node
    /// placed at (3120, 940) read back as (2836.36, 854.55), and the ratio moved whenever the user zoomed —
    /// so an agent could not round-trip a position, and could not compare two readings taken at different zooms.
    /// Multiplying back by the live scale answers in the frame the caller is already working in.
    /// </para>
    /// </remarks>
    private static void AppendScalarProperties(VeloxJsonObject obj, object target, int maxValueChars = 0)
    {
        foreach (var prop in PropertiesOf(target))
        {
            if (!prop.CanRead) continue;

            var pt = prop.Type;
            if (pt is null) continue;

            if (pt == typeof(string) || pt == typeof(int) || pt == typeof(double) || pt == typeof(bool) ||
                pt == typeof(long) || pt == typeof(float) || pt == typeof(decimal))
            {
                var val = prop.Get(target);
                obj[prop.Name] = CappedScalar(
                    val, val != null ? VeloxJsonValue.From(val) : VeloxJsonValue.Null, maxValueChars);
            }
            else if (pt == typeof(Type))
            {
                obj[prop.Name] = (prop.Get(target) as Type)?.FullName;
            }
            else if (pt.IsEnum)
            {
                var val = prop.Get(target);
                // 枚举的旧行为是 null 就不出现这个成员，这里保持不变。
                obj[prop.Name] = val is null
                    ? null
                    : CappedScalar(val, VeloxJsonValue.From(val.ToString()), maxValueChars);
            }
        }
    }

    // 超过上限的标量只留指纹与原长度，正文由 ReadComponentProperty 按 id + 属性名分块取回。
    private static VeloxJsonValue CappedScalar(object? raw, VeloxJsonValue inline, int maxValueChars)
    {
        if (maxValueChars <= 0 || raw is null) return inline;

        var compact = CompactValue.Of(raw);
        if (compact.Length <= maxValueChars) return inline;

        return new VeloxJsonObject
        {
            ["length"] = compact.Length,
            ["hash"] = compact.Hash,
            ["readWith"] = WorkflowValueHash.ReadWithTool,
        };
    }

    /// <summary>
    /// Checks whether a selector type is allowed by a member's <c>[SlotSelectors]</c> whitelist.
    /// </summary>
    /// <param name="member">The enumerator property, as the tree records it.</param>
    /// <param name="selectorType">The selector type being proposed.</param>
    /// <returns><see langword="true"/> when the member declares no whitelist, or the type is on it.</returns>
    private static bool IsEnumTypeAllowed(AIContextNode member, Type selectorType)
    {
        var fullName = selectorType.FullName ?? selectorType.Name;
        var constrained = false;

        foreach (var reference in member.References)
        {
            if (reference.Kind != AIContextRefKind.SlotSelectorType) continue;

            constrained = true;
            if (string.Equals(reference.DeclaredName, fullName, StringComparison.Ordinal)) return true;
        }

        // 一条白名单都没有 = 不设限。
        return !constrained;
    }

    // Enum.TryParse 接受未定义数字（"999" 也能通过）；工具面只接受已定义的枚举成员名或值。
    private static bool TryParseDefinedEnum<TEnum>(string? text, out TEnum value) where TEnum : struct, Enum
    {
        if (!string.IsNullOrWhiteSpace(text)
            && Enum.TryParse(text, ignoreCase: true, out value)
            && Enum.IsDefined(typeof(TEnum), value))
            return true;

        value = default;
        return false;
    }

    /// <summary>The labels a selector type's slots carry, in the order the slots are created.</summary>
    private static string[] SelectorLabels(Type selectorType)
    {
        if (selectorType == typeof(bool)) return ["False", "True"];

        var path = AIContextDirectory.Shared.PathFor(selectorType.FullName ?? selectorType.Name);
        if (path is null) return [];

        return [.. AIContextDirectory.Shared.List(path + "/Members").Select(static m => m.Name)];
    }

    /// <summary>All allowed selector type names a member declares, comma-separated.</summary>
    private static string GetAllowedEnumTypeDisplayNames(AIContextNode member)
        => string.Join(", ", member.References
            .Where(static r => r.Kind == AIContextRefKind.SlotSelectorType)
            .Select(static r => r.DeclaredName)
            .Distinct(StringComparer.Ordinal));

    [Description("Finds nodes by type name (substring match) or property value. Returns compact list like ListNodes but filtered. Saves tokens vs. ListNodes + manual filtering. maxMatches keeps the first N matches; with a cap the reply becomes {status,matchCount,returnedCount,truncated,nodes} — check 'truncated' before treating it as every match.")]
    private string FindNodes(
        [Description("Substring of the node type name to match (case-insensitive). Pass empty string to skip type filter.")] string typeName = "",
        [Description("Optional property name to filter by.")] string? propertyName = null,
        [Description("Optional property value (string) to match.")] string? propertyValue = null,
        [Description("Maximum matches to return. 0 = all (the reply is then a bare array).")] int maxMatches = 0)
    {
        var nodes = Tree.Nodes;
        var result = new VeloxJsonArray();
        var matched = 0;
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var nodeTypeName = node.GetType().Name;
            if (!string.IsNullOrEmpty(typeName) &&
                nodeTypeName.IndexOf(typeName, StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            if (!string.IsNullOrEmpty(propertyName))
            {
                var prop = FindProperty(node, propertyName!);
                if (prop is null || !prop.Value.CanRead) continue;
                var valStr = prop.Value.Get(node)?.ToString() ?? "";
                if (propertyValue != null && !string.Equals(valStr, propertyValue, StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            matched++;
            if (maxMatches > 0 && result.Count >= maxMatches) continue;

            var obj = new VeloxJsonObject
            {
                ["i"] = i,
                ["id"] = GetComponentId(node),
                ["t"] = nodeTypeName,
            };
            AppendScalarProperties(obj, node);
            result.Add(obj);
        }

        if (maxMatches <= 0) return result.ToJson();

        return new VeloxJsonObject
        {
            ["status"] = "ok",
            ["matchCount"] = matched,
            ["returnedCount"] = result.Count,
            ["truncated"] = result.Count < matched,
            ["nodes"] = result,
        }.ToJson();
    }

    [Description("Resolves a slot's runtime ID from its owning property name on a node. For collections, specify the index. Avoids needing GetNodeDetail just to get a slot ID.")]
    private string ResolveSlotId(
        [Description("Node index.")] int nodeIndex,
        [Description("Property name of the slot, e.g. 'InputSlot', 'OutputSlots'.")] string propertyName,
        [Description("For collection properties, the zero-based index within the collection. Ignored for single-slot properties.")] int collectionIndex = 0)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        var prop = FindProperty(node, propertyName);
        if (prop is null) return Error($"Property '{propertyName}' not found on {AgentTypeNames.SimpleOf(node)}.");

        if (prop.Value.HoldsASingleSlot(node))
        {
            if (prop.Value.Get(node) is not ISlotComponent slot) return Error($"Slot property '{propertyName}' is null.");
            return new VeloxJsonObject { ["status"] = "ok", ["id"] = GetComponentId(slot), ["prop"] = propertyName }.ToJson();
        }
        else if (prop.Value.IsSlotEnumerator)
        {
            // 枚举器是**另一**种集合：它装的是 ConditionalSlot，本身不是 IList，所以下面那条通用集合分支
            // 读不到它（以前这里没有这条分支，于是它对枚举器一律答「不是槽也不是槽集合」——
            // 而枚举器明明就是槽集合，只是形状不同）。按条件取第 collectionIndex 个。
            if (prop.Value.Get(node) is not IConditionalSlotProvider enumerator)
                return Error($"SlotEnumerator '{propertyName}' is null.");
            if (collectionIndex < 0 || collectionIndex >= enumerator.Slots.Count)
                return Error($"SlotEnumerator '{propertyName}' index {collectionIndex} out of range (count={enumerator.Slots.Count}).");
            return new VeloxJsonObject
            {
                ["status"] = "ok",
                ["id"] = GetComponentId(enumerator.Slots[collectionIndex].Slot),
                ["prop"] = $"{propertyName}[{collectionIndex}]",
                ["index"] = collectionIndex,
                ["label"] = enumerator.Slots[collectionIndex].Name,
            }.ToJson();
        }
        else if (prop.Value.IsSlotCollection)
        {
            if (prop.Value.Get(node) is not IList col || collectionIndex < 0 || collectionIndex >= col.Count)
                return Error($"Collection property '{propertyName}' index {collectionIndex} out of range or null.");
            if (col[collectionIndex] is not ISlotComponent slot2)
                return Error($"Element at [{collectionIndex}] is not a slot.");
            return new VeloxJsonObject { ["status"] = "ok", ["id"] = GetComponentId(slot2), ["prop"] = propertyName, ["index"] = collectionIndex }.ToJson();
        }
        return Error($"Property '{propertyName}' is not a slot or slot collection.");
    }
}
