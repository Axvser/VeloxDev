using System;
using System.Collections.Generic;
using System.Globalization;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow;

// 紧凑状态协议：全量按列存数组，增量只带变化的节点/连线。
// 身份一律用 RuntimeId —— 下标会随增删移动，不能当身份；基线也只按 RuntimeId 对齐。
internal static class WorkflowStateProjector
{
    // 列的固定顺序就是 rows 的元素顺序；两边必须一起改。
    private static readonly string[] NodeColumns =
        ["id", "type", "title", "x", "y", "w", "h", "l", "slots", "props"];

    private static readonly string[] LinkColumns = ["id", "sender", "receiver"];

    // 骨架视图只给身份与类型：它服务于「先看清拓扑」，不承担属性读取。
    private static readonly string[] SkeletonNodeColumns = ["id", "type"];

    // 属性名撞上这些结构字段时加 "props." 前缀，避免在同名的 fields 里互相覆盖。
    private static readonly HashSet<string> StructuralNames = new(StringComparer.Ordinal)
    {
        "id", "type", "title", "x", "y", "w", "h", "l", "slots", "props",
    };

    internal static CompactGraph Capture(ITreeComponent tree)
    {
        var graph = new CompactGraph();

        for (var i = 0; i < tree.Nodes.Count; i++)
            graph.Nodes.Add(CaptureNode(tree.Nodes[i]));

        foreach (var link in tree.Links)
        {
            if (!link.IsVisible) continue;
            graph.Links.Add(new CompactLink(
                WorkflowStateTracker.GetRuntimeId(link),
                link.Sender is null ? null : WorkflowStateTracker.GetRuntimeId(link.Sender),
                link.Receiver is null ? null : WorkflowStateTracker.GetRuntimeId(link.Receiver)));
        }

        return graph;
    }

    internal static VeloxJsonObject BuildFull(CompactGraph graph, long version, string reason, int maxValueChars)
    {
        var result = new VeloxJsonObject
        {
            ["status"] = "full",
            ["full"] = true,
            ["reason"] = reason,
            ["version"] = version,
            ["nodeCols"] = ColumnArray(NodeColumns),
        };

        var nodes = new VeloxJsonArray();
        foreach (var node in graph.Nodes)
            nodes.Add(BuildNodeRow(node, maxValueChars));
        result["nodes"] = nodes;

        result["linkCols"] = ColumnArray(LinkColumns);
        var links = new VeloxJsonArray();
        foreach (var link in graph.Links)
            links.Add(BuildLinkRow(link));
        result["links"] = links;

        return result;
    }

    // 骨架或按节点分页的全量视图。两者都不是基线：不签发版本，调用方也不该拿它算增量。
    internal static VeloxJsonObject BuildPartial(
        CompactGraph graph, bool skeleton, int maxNodes, int nodeOffset, int maxValueChars, string reason)
    {
        var totalNodes = graph.Nodes.Count;
        var start = Math.Min(nodeOffset, totalNodes);
        var available = totalNodes - start;
        var count = maxNodes > 0 ? Math.Min(maxNodes, available) : available;

        var nodes = new VeloxJsonArray();
        var includedSlots = new HashSet<string>(StringComparer.Ordinal);
        for (var i = start; i < start + count; i++)
        {
            var node = graph.Nodes[i];
            foreach (var slot in node.SlotIds)
                includedSlots.Add(slot);
            nodes.Add(skeleton ? BuildSkeletonNodeRow(node) : BuildNodeRow(node, maxValueChars));
        }

        // 只保留两端槽位都属于本页节点的连线；端点落在页外的连线没有可解析的另一端。
        var links = new VeloxJsonArray();
        foreach (var link in graph.Links)
        {
            if (link.Sender is null || link.Receiver is null
                || !includedSlots.Contains(link.Sender) || !includedSlots.Contains(link.Receiver))
                continue;
            links.Add(BuildLinkRow(link));
        }

        var end = start + count;
        var linksOmitted = graph.Links.Count - links.Count;

        return new VeloxJsonObject
        {
            ["status"] = "full",
            ["full"] = true,
            ["reason"] = reason,
            // 局部视图不是基线：没有版本，下一次完整读重新开始。
            ["resumable"] = false,
            ["version"] = VeloxJsonValue.Null,
            ["nodeCols"] = ColumnArray(skeleton ? SkeletonNodeColumns : NodeColumns),
            ["totalNodes"] = totalNodes,
            ["returnedNodes"] = nodes.Count,
            ["nodeOffset"] = nodeOffset,
            ["nextNodeOffset"] = end < totalNodes ? VeloxJsonValue.From(end) : VeloxJsonValue.Null,
            ["truncated"] = end < totalNodes,
            ["nodes"] = nodes,
            ["linkCols"] = ColumnArray(LinkColumns),
            ["totalLinks"] = graph.Links.Count,
            ["returnedLinks"] = links.Count,
            ["linksOmitted"] = linksOmitted,
            ["linksTruncated"] = linksOmitted > 0,
            ["links"] = links,
        };
    }

    internal static VeloxJsonObject BuildDiff(
        CompactGraph previous, CompactGraph current, long baseVersion, long version, int maxValueChars)
    {
        var result = new VeloxJsonObject
        {
            ["status"] = "diff",
            ["full"] = false,
            ["baseVersion"] = baseVersion,
            ["version"] = version,
            ["nodeCols"] = ColumnArray(NodeColumns),
            ["linkCols"] = ColumnArray(LinkColumns),
        };

        var prevNodes = IndexNodes(previous);
        var currNodes = IndexNodes(current);

        var addedNodes = new VeloxJsonArray();
        var removedNodes = new VeloxJsonArray();
        var modifiedNodes = new VeloxJsonArray();

        foreach (var node in current.Nodes)
        {
            if (!prevNodes.TryGetValue(node.Id, out var old))
            {
                addedNodes.Add(BuildNodeRow(node, maxValueChars));
                continue;
            }

            var fields = DiffNode(old, node, maxValueChars);
            if (fields.Count > 0)
                modifiedNodes.Add(new VeloxJsonObject { ["id"] = node.Id, ["fields"] = fields });
        }

        foreach (var node in previous.Nodes)
        {
            if (!currNodes.ContainsKey(node.Id))
                removedNodes.Add(new VeloxJsonObject { ["id"] = node.Id, ["type"] = node.Type });
        }

        result["addedNodes"] = addedNodes;
        result["removedNodes"] = removedNodes;
        result["modifiedNodes"] = modifiedNodes;

        var prevLinks = IndexLinks(previous);
        var currLinks = IndexLinks(current);
        var addedLinks = new VeloxJsonArray();
        var removedLinks = new VeloxJsonArray();

        foreach (var link in current.Links)
        {
            if (!prevLinks.TryGetValue(link.Id, out var old))
            {
                addedLinks.Add(BuildLinkRow(link));
            }
            else if (!SameEndpoints(old, link))
            {
                // 同一个 RuntimeId 换了端点：先移除旧指向，再作为新连线给出。
                removedLinks.Add(BuildLinkObject(old));
                addedLinks.Add(BuildLinkRow(link));
            }
        }

        foreach (var link in previous.Links)
        {
            if (!currLinks.ContainsKey(link.Id))
                removedLinks.Add(BuildLinkObject(link));
        }

        result["addedLinks"] = addedLinks;
        result["removedLinks"] = removedLinks;

        return result;
    }

    private static CompactNode CaptureNode(INodeComponent node)
    {
        var world = node.GetWorldAnchor();
        var size = node.GetWorldSize();

        var captured = new CompactNode
        {
            Id = WorkflowStateTracker.GetRuntimeId(node),
            Type = AgentTypeNames.SimpleOf(node),
            X = world.Horizontal,
            Y = world.Vertical,
            Layer = world.Layer,
            W = size.Width,
            H = size.Height,
        };

        foreach (var slot in node.Slots)
            captured.SlotIds.Add(WorkflowStateTracker.GetRuntimeId(slot));

        foreach (var property in WorkflowStateTracker.ScalarProperties(node))
        {
            var value = CompactValue.Of(property.Value);
            if (string.Equals(property.Key, "Title", StringComparison.OrdinalIgnoreCase))
                captured.Title = value;
            else
                captured.Props.Add(new CompactProperty(property.Key, value));
        }

        return captured;
    }

    private static VeloxJsonArray BuildNodeRow(CompactNode node, int maxValueChars)
    {
        var row = new VeloxJsonArray();
        row.Add(node.Id);
        row.Add(node.Type);
        row.Add(Render(node.Title, maxValueChars));
        row.Add(node.X);
        row.Add(node.Y);
        row.Add(node.W);
        row.Add(node.H);
        row.Add(node.Layer);

        var slots = new VeloxJsonArray();
        foreach (var id in node.SlotIds)
            slots.Add(id);
        row.Add(slots);

        if (node.Props.Count == 0)
        {
            row.Add(VeloxJsonValue.Null);
        }
        else
        {
            var props = new VeloxJsonObject();
            foreach (var prop in node.Props)
                props[prop.Name] = Render(prop.Value, maxValueChars);
            row.Add(props);
        }

        return row;
    }

    private static VeloxJsonArray BuildSkeletonNodeRow(CompactNode node)
    {
        var row = new VeloxJsonArray();
        row.Add(node.Id);
        row.Add(node.Type);
        return row;
    }

    private static VeloxJsonArray BuildLinkRow(CompactLink link)
    {
        var row = new VeloxJsonArray();
        row.Add(link.Id);
        row.Add(link.Sender);
        row.Add(link.Receiver);
        return row;
    }

    private static VeloxJsonObject BuildLinkObject(CompactLink link)
        => new()
        {
            ["id"] = link.Id,
            ["sender"] = link.Sender,
            ["receiver"] = link.Receiver,
        };

    private static VeloxJsonObject DiffNode(CompactNode previous, CompactNode current, int maxValueChars)
    {
        var fields = new VeloxJsonObject();

        Compare(fields, "type", CompactValue.FromText(previous.Type), CompactValue.FromText(current.Type), int.MaxValue);
        Compare(fields, "title", previous.Title, current.Title, maxValueChars);
        Compare(fields, "x", CompactValue.FromReal(previous.X), CompactValue.FromReal(current.X), int.MaxValue);
        Compare(fields, "y", CompactValue.FromReal(previous.Y), CompactValue.FromReal(current.Y), int.MaxValue);
        Compare(fields, "w", CompactValue.FromReal(previous.W), CompactValue.FromReal(current.W), int.MaxValue);
        Compare(fields, "h", CompactValue.FromReal(previous.H), CompactValue.FromReal(current.H), int.MaxValue);
        Compare(fields, "l", CompactValue.FromInteger(previous.Layer), CompactValue.FromInteger(current.Layer), int.MaxValue);
        CompareSlots(fields, previous, current, maxValueChars);

        var oldProps = IndexProps(previous);
        var newProps = IndexProps(current);

        foreach (var prop in current.Props)
        {
            var field = FieldName(prop.Name);
            if (!oldProps.TryGetValue(prop.Name, out var old))
                fields[field] = Entry(CompactValue.Null, prop.Value, maxValueChars);
            else
                Compare(fields, field, old, prop.Value, maxValueChars);
        }

        foreach (var prop in previous.Props)
        {
            if (!newProps.ContainsKey(prop.Name))
                fields[FieldName(prop.Name)] = Entry(prop.Value, CompactValue.Null, maxValueChars);
        }

        return fields;
    }

    private static void Compare(
        VeloxJsonObject fields, string name, in CompactValue from, in CompactValue to, int maxValueChars)
    {
        if (from.SameAs(to)) return;
        fields[name] = Entry(from, to, maxValueChars);
    }

    private static VeloxJsonObject Entry(in CompactValue from, in CompactValue to, int maxValueChars)
        => new()
        {
            // from 永远只给指纹：旧值可能是整段脚本，增量里不能再塞一遍。
            ["from"] = Descriptor(from),
            ["to"] = Render(to, maxValueChars),
        };

    private static void CompareSlots(
        VeloxJsonObject fields, CompactNode previous, CompactNode current, int maxValueChars)
    {
        if (SameSequence(previous.SlotIds, current.SlotIds)) return;

        var joined = string.Join(",", current.SlotIds);
        var from = CompactValue.FromText(string.Join(",", previous.SlotIds));

        VeloxJsonValue to;
        if (maxValueChars > 0 && joined.Length > maxValueChars)
        {
            to = Descriptor(CompactValue.FromText(joined));
        }
        else
        {
            var slots = new VeloxJsonArray();
            foreach (var id in current.SlotIds)
                slots.Add(id);
            to = slots;
        }

        fields["slots"] = new VeloxJsonObject
        {
            ["from"] = Descriptor(from),
            ["to"] = to,
        };
    }

    private static VeloxJsonObject Descriptor(in CompactValue value, bool readable = false)
    {
        var descriptor = new VeloxJsonObject
        {
            ["length"] = value.Length,
            ["hash"] = value.Hash,
        };

        // 空串与 null 的长度/哈希相同，只有这个标记能把它们分开。
        if (value.IsNull) descriptor["null"] = true;

        // 只给当前值挂读取入口：增量里的 from 是旧值，可能已经不存在了。
        if (readable) descriptor["readWith"] = WorkflowValueHash.ReadWithTool;

        return descriptor;
    }

    private static VeloxJsonValue Render(in CompactValue value, int maxValueChars)
    {
        if (value.IsNull) return VeloxJsonValue.Null;
        if (maxValueChars > 0 && value.Length > maxValueChars) return Descriptor(value, readable: true);

        return value.Kind switch
        {
            CompactValueKind.Text => value.Text ?? string.Empty,
            CompactValueKind.Boolean => value.Raw is bool flag && flag,
            CompactValueKind.Integer or CompactValueKind.Real => VeloxJsonValue.From(value.Raw),
            _ => VeloxJsonValue.Null,
        };
    }

    private static VeloxJsonArray ColumnArray(IReadOnlyList<string> columns)
    {
        var array = new VeloxJsonArray();
        for (var i = 0; i < columns.Count; i++)
            array.Add(columns[i]);
        return array;
    }

    private static Dictionary<string, CompactNode> IndexNodes(CompactGraph graph)
    {
        var index = new Dictionary<string, CompactNode>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
            index[node.Id] = node;
        return index;
    }

    private static Dictionary<string, CompactLink> IndexLinks(CompactGraph graph)
    {
        var index = new Dictionary<string, CompactLink>(StringComparer.Ordinal);
        foreach (var link in graph.Links)
            index[link.Id] = link;
        return index;
    }

    private static Dictionary<string, CompactValue> IndexProps(CompactNode node)
    {
        var index = new Dictionary<string, CompactValue>(StringComparer.Ordinal);
        foreach (var prop in node.Props)
            index[prop.Name] = prop.Value;
        return index;
    }

    private static string FieldName(string propertyName)
        => StructuralNames.Contains(propertyName) ? "props." + propertyName : propertyName;

    private static bool SameSequence(List<string> left, List<string> right)
    {
        if (left.Count != right.Count) return false;
        for (var i = 0; i < left.Count; i++)
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal)) return false;
        return true;
    }

    private static bool SameEndpoints(CompactLink left, CompactLink right)
        => string.Equals(left.Sender, right.Sender, StringComparison.Ordinal)
           && string.Equals(left.Receiver, right.Receiver, StringComparison.Ordinal);
}

internal sealed class CompactGraph
{
    internal List<CompactNode> Nodes { get; } = [];
    internal List<CompactLink> Links { get; } = [];
}

internal sealed class CompactNode
{
    internal string Id = string.Empty;
    internal string Type = string.Empty;
    internal CompactValue Title = CompactValue.Null;
    internal double X;
    internal double Y;
    internal double W;
    internal double H;
    internal int Layer;
    internal List<string> SlotIds { get; } = [];
    internal List<CompactProperty> Props { get; } = [];
}

internal readonly struct CompactLink(string id, string? sender, string? receiver)
{
    internal string Id { get; } = id;
    internal string? Sender { get; } = sender;
    internal string? Receiver { get; } = receiver;
}

internal readonly struct CompactProperty(string name, CompactValue value)
{
    internal string Name { get; } = name;
    internal CompactValue Value { get; } = value;
}

internal enum CompactValueKind
{
    Null,
    Text,
    Boolean,
    Integer,
    Real,
}

// 属性的规范化值：Text 用于比较与哈希，Raw 保留原始类型用于渲染数字/布尔。
internal readonly struct CompactValue
{
    private CompactValue(CompactValueKind kind, string? text, object? raw, bool isNull)
    {
        Kind = kind;
        Text = text;
        Raw = raw;
        IsNull = isNull;
        Length = text?.Length ?? 0;
        Hash = WorkflowValueHash.Of(text ?? string.Empty);
    }

    internal CompactValueKind Kind { get; }
    internal string? Text { get; }
    internal object? Raw { get; }
    internal bool IsNull { get; }
    internal int Length { get; }
    internal string Hash { get; }

    internal static CompactValue Null { get; } = new(CompactValueKind.Null, null, null, isNull: true);

    internal static CompactValue FromText(string value) => new(CompactValueKind.Text, value, value, isNull: false);

    internal static CompactValue FromInteger(long value)
        => new(CompactValueKind.Integer, value.ToString(CultureInfo.InvariantCulture), value, isNull: false);

    internal static CompactValue FromReal(double value)
        => new(CompactValueKind.Real, value.ToString("R", CultureInfo.InvariantCulture), value, isNull: false);

    internal static CompactValue Of(object? value)
    {
        switch (value)
        {
            case null:
                return Null;
            case string text:
                return new CompactValue(CompactValueKind.Text, text, text, isNull: false);
            case bool flag:
                return new CompactValue(
                    CompactValueKind.Boolean, flag ? "true" : "false", flag, isNull: false);
            case int number:
                return new CompactValue(
                    CompactValueKind.Integer, number.ToString(CultureInfo.InvariantCulture), number, isNull: false);
            case long number:
                return new CompactValue(
                    CompactValueKind.Integer, number.ToString(CultureInfo.InvariantCulture), number, isNull: false);
            case double number:
                return new CompactValue(
                    CompactValueKind.Real, number.ToString("R", CultureInfo.InvariantCulture), number, isNull: false);
            case float number:
                return new CompactValue(
                    CompactValueKind.Real, number.ToString("R", CultureInfo.InvariantCulture), number, isNull: false);
            case decimal number:
                return new CompactValue(
                    CompactValueKind.Real, number.ToString(CultureInfo.InvariantCulture), number, isNull: false);
            case Enum enumeration:
                return new CompactValue(
                    CompactValueKind.Text, enumeration.ToString(), enumeration.ToString(), isNull: false);
            default:
                return new CompactValue(CompactValueKind.Text, value.ToString(), value, isNull: false);
        }
    }

    internal bool SameAs(in CompactValue other)
        => Kind == other.Kind
           && IsNull == other.IsNull
           && Length == other.Length
           && string.Equals(Hash, other.Hash, StringComparison.Ordinal)
           && string.Equals(Text, other.Text, StringComparison.Ordinal);
}

// 大值指纹的唯一定义：状态快照的 {length,hash} 与 ReadComponentProperty 的分块读必须给出同一个值，
// 否则模型无法用快照里的 hash 判断自己拿到的正文是不是同一版本。
internal static class WorkflowValueHash
{
    // 描述符里指向分块读取工具的名字；工具改名时这里跟着改。
    internal const string ReadWithTool = "ReadComponentProperty";

    // FNV-1a 64：进程间稳定，大值只比指纹，不去逐字符比较整段文本。
    internal static string Of(string text)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        var hash = offset;
        foreach (var character in text)
        {
            hash ^= character;
            hash *= prime;
        }

        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }
}
