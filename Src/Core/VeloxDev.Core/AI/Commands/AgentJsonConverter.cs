using System;
using System.Globalization;
using VeloxDev.Serialization;

namespace VeloxDev.AI;

/// <summary>
/// Converts a parsed JSON value into a CLR value whose target type is known only at run time.
/// </summary>
public static class AgentJsonConverter
{
    /// <summary>Converts a parsed JSON value to <paramref name="targetType"/>.</summary>
    /// <param name="value">The parsed value; null and the JSON literal become null.</param>
    /// <param name="targetType">The destination type.</param>
    /// <returns>The converted value.</returns>
    public static object? Convert(VeloxJsonValue? value, Type targetType)
    {
        if (value is null || value.IsNull) return null;

        var underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (underlying.IsEnum)
            return EnumFrom(value, underlying);

        return VeloxJsonSerializer.Deserialize(value.ToJson(), targetType);
    }

    private static object EnumFrom(VeloxJsonValue value, Type enumType)
    {
        if (value is not VeloxJsonScalar scalar || scalar.Text is not { Length: > 0 } text)
            throw new InvalidOperationException(
                $"'{enumType.FullName}' reads from an enum member name or its underlying number, not from {Describe(value)}.");

        if (scalar.IsNumber
            && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            return Enum.ToObject(enumType, number);

        try
        {
            return Enum.Parse(enumType, text, ignoreCase: true);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException($"'{text}' is not a member of '{enumType.FullName}'.", ex);
        }
    }

    private static string Describe(VeloxJsonValue value) => value switch
    {
        VeloxJsonArray => "an array",
        VeloxJsonObject => "an object",
        _ => "a value of another shape",
    };
}
