using System;
using System.Collections.Generic;
using VeloxDev.AI.Safety;
using VeloxDev.Serialization;

namespace VeloxDev.AI;

/// <summary>Applies a JSON property patch through the compiled context tree and generated accessors.</summary>
public static class AgentPropertyPatcher
{
    /// <summary>Applies a JSON object patch to a target object.</summary>
    /// <param name="target">The object to patch.</param>
    /// <param name="jsonPatch">A JSON object string of property/value pairs.</param>
    /// <param name="policy">Optional target and per-property rejection policy.</param>
    /// <param name="permissions">The caller's granted permission bits.</param>
    /// <returns>The per-property patch result.</returns>
    /// <exception cref="AgentToolException">The target or patch is invalid, or the policy refuses the target.</exception>
    public static AgentPropertyPatchResult Apply(
        object target,
        string jsonPatch,
        IAgentPropertyPatchPolicy? policy = null,
        AgentPermissions permissions = AgentPermissions.All)
    {
        if (target is null)
            throw new AgentToolException(AgentToolErrorCodes.InvalidArgument, "Target is null.");

        VeloxJsonObject patch;
        try
        {
            patch = (VeloxJsonObject)VeloxJsonValue.Parse(jsonPatch);
        }
        catch (Exception ex)
        {
            throw new AgentToolException(
                AgentToolErrorCodes.InvalidArgument, $"Invalid JSON: {ex.Message}", null, ex);
        }

        if (policy?.ValidateTarget(target) is { } targetError)
            throw new AgentToolException(targetError);

        var type = target.GetType();
        var accessor = AIContextTreeRegistry.FindAccessor(type.FullName ?? type.Name);
        var items = new List<AgentPropertyPatchItem>();

        foreach (var pair in patch)
        {
            var propName = pair.Key;
            var prop = accessor is null
                ? null
                : AIContextDirectory.Shared.MemberAcross(accessor.TypeName, "Properties", propName, permissions);
            if (prop is null || !prop.Has(AIContextFlags.CanWrite))
            {
                items.Add(new AgentPropertyPatchItem(
                    propName, "skipped", prop is null ? "not found" : "read-only"));
                continue;
            }

            var propertyType = accessor!.MemberType(propName);
            object? currentValue = null;
            if (accessor.TryGet(target, propName, out var current)) currentValue = current;

            if (policy?.RejectProperty(target, propName, prop, propertyType, currentValue) is { } reason)
            {
                items.Add(new AgentPropertyPatchItem(propName, "rejected", reason));
                continue;
            }

            if (propertyType is null)
            {
                items.Add(new AgentPropertyPatchItem(propName, "skipped", "not found"));
                continue;
            }

            object? value;
            try
            {
                if (propertyType == typeof(Type))
                {
                    var typeName = (pair.Value as VeloxJsonScalar)?.AsString();
                    if (string.IsNullOrEmpty(typeName))
                    {
                        value = null;
                    }
                    else
                    {
                        value = AgentTypeResolver.ResolveType(typeName!);
                        if (value is null)
                        {
                            items.Add(new AgentPropertyPatchItem(propName, "error", $"Type '{typeName}' not found."));
                            continue;
                        }
                    }
                }
                else
                {
                    value = AgentJsonConverter.Convert(pair.Value, propertyType);
                }
            }
            catch (Exception ex)
            {
                items.Add(new AgentPropertyPatchItem(propName, "error", ex.Message));
                continue;
            }

            if (Equals(currentValue, value))
            {
                items.Add(new AgentPropertyPatchItem(propName, "skipped", "unchanged"));
                continue;
            }

            var error = accessor.Set(target, propName, value);
            items.Add(error is null
                ? new AgentPropertyPatchItem(propName, "ok")
                : new AgentPropertyPatchItem(propName, "error", error));
        }

        return new AgentPropertyPatchResult(items);
    }
}
