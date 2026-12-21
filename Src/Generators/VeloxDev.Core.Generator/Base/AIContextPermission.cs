using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;

namespace VeloxDev.Generators.Base
{
    // 生成期权限解析：权限值的唯一来源是 Core 的 AgentPermissions 枚举，生成器只读符号常量。
    internal static class AIContextPermission
    {
        internal const string EnumMetadataName = "VeloxDev.AI.Safety.AgentPermissions";
        internal const string AttributeMetadataName = "VeloxDev.AI.AgentPermissionAttribute";

        internal static Dictionary<string, int> ReadConstants(Compilation compilation)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var type = compilation.GetTypeByMetadataName(EnumMetadataName);
            if (type is null) return map;

            foreach (var field in type.GetMembers())
            {
                if (field is not IFieldSymbol symbol || !symbol.HasConstantValue || symbol.ConstantValue is null) continue;
                map[symbol.Name] = Convert.ToInt32(symbol.ConstantValue, System.Globalization.CultureInfo.InvariantCulture);
            }

            return map;
        }

        internal static int ReadAllMask(IReadOnlyDictionary<string, int> constants)
        {
            if (constants.TryGetValue("All", out var all)) return all;

            var mask = 0;
            foreach (var pair in constants)
            {
                if (pair.Value > 0) mask |= pair.Value;
            }
            return mask;
        }

        internal static bool TryParse(
            string? text,
            IReadOnlyDictionary<string, int> constants,
            out int value,
            out string? error)
        {
            value = 0;
            error = null;

            if (string.IsNullOrWhiteSpace(text))
            {
                error = "the permission attribute requires a non-empty value";
                return false;
            }

            var parts = text!.Split(['|', ',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                error = $"'{text}' is not an AgentPermissions value";
                return false;
            }

            foreach (var raw in parts)
            {
                var token = raw.Trim();
                if (token.StartsWith("AgentPermissions.", StringComparison.Ordinal))
                    token = token.Substring("AgentPermissions.".Length);

                if (!constants.TryGetValue(token, out var bit))
                {
                    error = $"'{raw}' is not an AgentPermissions value";
                    value = 0;
                    return false;
                }
                value |= bit;
            }

            return true;
        }

        internal static bool TryReadAttribute(ISymbol symbol, out int value)
        {
            value = 0;
            foreach (var attribute in symbol.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() != AttributeMetadataName) continue;
                if (attribute.ConstructorArguments.Length == 0) return false;

                try
                {
                    value = Convert.ToInt32(attribute.ConstructorArguments[0].Value, System.Globalization.CultureInfo.InvariantCulture);
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            return false;
        }
    }
}
