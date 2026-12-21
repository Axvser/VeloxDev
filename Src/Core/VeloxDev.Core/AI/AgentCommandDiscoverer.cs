using VeloxDev.AI.Safety;

namespace VeloxDev.AI;

/// <summary>
/// Provides generic <c>ICommand</c> discovery and synchronous execution through the compiled agent context tree.
/// </summary>
public static class AgentCommandDiscoverer
{
    /// <summary>Discovers every command property the tree records for the target object, including inherited ones.</summary>
    /// <param name="target">The object to inspect.</param>
    /// <param name="language">Language for <c>[AgentContext]</c> lookup.</param>
    /// <param name="permissions">The caller's granted permission bits.</param>
    /// <returns>The descriptors; empty when the target is null or its type has no entry in the tree.</returns>
    public static IReadOnlyList<AgentCommandDescriptor> DiscoverCommands(
        object target,
        AgentLanguages language = AgentLanguages.English,
        AgentPermissions permissions = AgentPermissions.All)
    {
        if (target == null) return [];
        if (AIContextMembers.TypeNameOf(target) is not { } typeName) return [];

        var result = new List<AgentCommandDescriptor>();
        foreach (var node in AIContextDirectory.Shared.MembersAcross(typeName, "Commands", permissions))
        {
            var accessor = AIContextMembers.AccessorFor(node);
            result.Add(new AgentCommandDescriptor
            {
                Name = node.Name,
                ParameterType = AIContextMembers.ReferenceName(node, AIContextRefKind.CommandParameterType),
                ParameterClrType = accessor?.ParameterType(node.Name),
                AgentDescriptions = AIContextMembers.DescriptionsFor(node, language),
                CanExecute = CanExecute(target, node, null),
            });
        }

        return result;
    }

    /// <summary>Executes a named command on the target object synchronously.</summary>
    /// <param name="target">The object that owns the command.</param>
    /// <param name="commandName">The command property name, with or without the <c>Command</c> suffix.</param>
    /// <param name="parameter">The parameter to pass to Execute, or null.</param>
    /// <param name="permissions">The caller's granted permission bits.</param>
    /// <returns>The result, carrying the reason when the command did not run.</returns>
    public static AgentCommandExecuteResult Execute(
        object target,
        string commandName,
        object? parameter = null,
        AgentPermissions permissions = AgentPermissions.All)
    {
        var normalized = AgentCommandExecutor.NormalizeCommandName(commandName);
        var result = new AgentCommandExecuteResult { CommandName = normalized };

        try
        {
            AgentCommandExecutor.ExecutePreparedAsync(target, commandName, parameter, permissions: permissions)
                .GetAwaiter().GetResult();
            result.Success = true;
        }
        catch (AgentToolException ex)
        {
            result.Error = ex.Message;
        }
        catch (Exception ex)
        {
            result.Error = $"Command '{normalized}' threw: {ex.Message}";
        }

        return result;
    }

    /// <summary>Checks whether a named command can execute with the given parameter.</summary>
    /// <param name="target">The object that owns the command.</param>
    /// <param name="commandName">The command property name.</param>
    /// <param name="parameter">The parameter that would be passed.</param>
    /// <param name="permissions">The caller's granted permission bits.</param>
    /// <returns>False when the command is not in the tree or reports it cannot run.</returns>
    public static bool CanExecuteCommand(
        object target,
        string commandName,
        object? parameter = null,
        AgentPermissions permissions = AgentPermissions.All)
    {
        if (target == null) return false;

        var normalized = AgentCommandExecutor.NormalizeCommandName(commandName);
        if (AIContextMembers.TypeNameOf(target) is not { } typeName) return false;

        var node = AIContextMembers.Find(typeName, "Commands", normalized, permissions);
        return node != null && CanExecute(target, node, parameter);
    }

    /// <summary>Checks whether a property has a backing command.</summary>
    /// <param name="type">The type to search.</param>
    /// <param name="propertyName">The property name to check.</param>
    /// <param name="permissions">The caller's granted permission bits.</param>
    /// <returns>The command property name if found, null otherwise.</returns>
    public static string? FindBackingCommand(
        Type type,
        string propertyName,
        AgentPermissions permissions = AgentPermissions.All)
    {
        if (type?.FullName is not { } typeName) return null;

        foreach (var candidate in new[] { $"Set{propertyName}Command", $"{propertyName}Command" })
        {
            if (AIContextMembers.Find(typeName, "Commands", candidate, permissions) != null) return candidate;
        }

        return null;
    }

    private static bool CanExecute(object target, AIContextNode node, object? parameter)
    {
        var accessor = AIContextMembers.AccessorFor(node);
        if (accessor == null) return false;

        try { return accessor.CanExecuteCommand(target, node.Name, parameter); }
        catch { return false; }
    }
}
