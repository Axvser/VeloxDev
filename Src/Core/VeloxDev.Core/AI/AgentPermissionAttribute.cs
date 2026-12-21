using System;
using VeloxDev.AI.Safety;

namespace VeloxDev.AI;

/// <summary>
/// Declares the permission bits required to observe or act on a type or member in the Agent context.
/// </summary>
/// <remarks>
/// An unmarked type or member requires <see cref="AgentPermissions.All"/>. A type's annotation is the default
/// for its members; a member annotation overrides it. <see cref="AgentPermissions.None"/> removes the type or
/// member from the generated context tree and from every Agent tool surface.
/// </remarks>
[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum
    | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Method,
    Inherited = false,
    AllowMultiple = false)]
public sealed class AgentPermissionAttribute(AgentPermissions permissions) : Attribute
{
    /// <summary>The permission bits required to observe or act on the annotated member.</summary>
    public AgentPermissions Permissions { get; } = permissions;
}
