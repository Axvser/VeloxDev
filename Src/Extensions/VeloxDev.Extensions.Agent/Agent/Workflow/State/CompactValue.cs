using System;
using System.Collections.Generic;
using System.Globalization;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow;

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
