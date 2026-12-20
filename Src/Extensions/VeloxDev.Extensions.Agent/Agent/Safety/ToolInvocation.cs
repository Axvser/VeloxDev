using System.Collections.Generic;
using VeloxDev.AI.Tools;

namespace VeloxDev.AI.Safety;

/// <summary>
/// One call, as the permission system sees it: the descriptor of what is being called and the arguments
/// the model supplied.
/// </summary>
/// <param name="Descriptor">The canonical tool descriptor.</param>
/// <param name="Arguments">The arguments the model supplied, as they arrived.</param>
public sealed record ToolInvocation(
    AgentToolDescriptor Descriptor,
    IReadOnlyDictionary<string, object?> Arguments)
{
    /// <summary>The tool's canonical name, as the model calls it.</summary>
    public string Name => Descriptor.Name;

    /// <summary>What the tool does, as the permission policy sees it.</summary>
    public AgentActionCategory Category => Descriptor.PermissionCategory;

    /// <summary>Where the tool came from.</summary>
    public string Source => Descriptor.Source.Key;
}
