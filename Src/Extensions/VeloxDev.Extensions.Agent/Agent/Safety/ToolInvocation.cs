using System.Collections.Generic;
using VeloxDev.AI.Tools;

namespace VeloxDev.AI.Safety;

/// <summary>
/// One call, as the permission system sees it: the descriptor of what is being called and the arguments
/// the model supplied.
/// </summary>
public sealed record ToolInvocation(
    AgentToolDescriptor Descriptor,
    IReadOnlyDictionary<string, object?> Arguments)
{
    /// <summary>The tool's canonical name, as the model calls it.</summary>
    public string Name => Descriptor.Name;

    /// <summary>The permission bits the tool requires.</summary>
    public AgentPermissions RequiredPermissions => Descriptor.RequiredPermissions;

    /// <summary>Where the tool came from.</summary>
    public string Source => Descriptor.Source.Key;
}
