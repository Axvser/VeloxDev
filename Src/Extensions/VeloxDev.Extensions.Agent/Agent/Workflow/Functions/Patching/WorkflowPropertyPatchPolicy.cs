using System;
using System.Collections.Generic;
using VeloxDev.AI;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow.Functions;

/// <summary>Workflow-specific rules applied before the shared property patcher writes a component.</summary>
public sealed class WorkflowPropertyPatchPolicy : IAgentPropertyPatchPolicy
{
    private static readonly HashSet<string> FrameworkManagedProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "Parent",
        "Nodes", "Links", "LinksMap", "Slots", "Targets", "Sources",
        "State", "VirtualLink",
        "RuntimeId",
        "Helper",
    };

    /// <summary>The shared workflow policy instance.</summary>
    public static readonly WorkflowPropertyPatchPolicy Instance = new();

    private WorkflowPropertyPatchPolicy()
    {
    }

    /// <inheritdoc />
    public AgentToolError? ValidateTarget(object target)
    {
        var tree = ResolveTree(target);
        return tree is null
            ? new AgentToolError(
                AgentToolErrorCodes.NotMounted,
                "Patch rejected: the target is not mounted in a Tree (no parent chain), so the change would bypass the component lifecycle and view synchronization. Mount the component first (e.g. create and add the node), then retry.")
            : null;
    }

    /// <inheritdoc />
    public string? RejectProperty(
        object target, string propertyName, AIContextNode node, Type? propertyType, object? currentValue)
    {
        if (FrameworkManagedProperties.Contains(propertyName))
            return $"'{propertyName}' is framework-managed. It is set automatically by the framework (helpers, source generators, or commands). Do not modify it directly.";

        var commandName = AgentCommandDiscoverer.FindBackingCommand(target.GetType(), propertyName);
        if (commandName != null)
            return $"Property '{propertyName}' has a backing command '{commandName}'. Use that command instead of direct property patching.";

        if (node.Has(AIContextFlags.IsSlotEnumerator))
            return $"'{propertyName}' is a SlotEnumerator managed by the source generator. Use the 'SetEnumSlotCollection' tool instead of direct patching.";

        if (node.Has(AIContextFlags.IsSlotCollection))
            return $"'{propertyName}' is a slot collection managed by the source generator. Use AddSlotToCollection / RemoveSlotFromCollection instead of direct patching.";

        if (node.Has(AIContextFlags.IsSingleSlot) || currentValue is ISlotComponent)
            return $"'{propertyName}' is a slot property managed by the source generator. It is auto-created via CreateSlotCommand. Do not assign it.";

        if (node.Has(AIContextFlags.HasSlotSelectors))
            return $"'{propertyName}' is a selector-type driver marked with [SlotSelectors]. Use the 'SetEnumSlotCollection' tool instead of direct patching.";

        return null;
    }

    private static ITreeComponent? ResolveTree(object target) => target switch
    {
        ITreeComponent tree => tree,
        INodeComponent node => node.Parent,
        ISlotComponent slot => slot.Parent?.Parent,
        ILinkComponent link => link.Sender?.Parent?.Parent,
        _ => null,
    };
}
