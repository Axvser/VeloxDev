using System;

namespace VeloxDev.AI;

/// <summary>Optional host policy consulted before an agent property patch writes anything.</summary>
public interface IAgentPropertyPatchPolicy
{
    /// <summary>Validates the patch target as a whole before any property is considered.</summary>
    /// <param name="target">The object about to be patched.</param>
    /// <returns>An error to refuse the whole patch, or <c>null</c> to continue.</returns>
    AgentToolError? ValidateTarget(object target);

    /// <summary>Rejects or accepts one property before the patch engine writes it.</summary>
    /// <param name="target">The object being patched.</param>
    /// <param name="propertyName">The property's name.</param>
    /// <param name="node">The property's context-tree node.</param>
    /// <param name="propertyType">The declared property type, when known.</param>
    /// <param name="currentValue">The current property value, when readable.</param>
    /// <returns>A rejection reason, or <c>null</c> to allow the write.</returns>
    string? RejectProperty(
        object target, string propertyName, AIContextNode node, Type? propertyType, object? currentValue);
}
