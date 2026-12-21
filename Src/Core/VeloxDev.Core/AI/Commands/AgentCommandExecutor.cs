using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using VeloxDev.AI.Safety;
using VeloxDev.MVVM;

namespace VeloxDev.AI;

/// <summary>Executes and awaits component commands through the compiled context tree and generated accessors.</summary>
public static class AgentCommandExecutor
{
    /// <summary>Adds the <c>Command</c> suffix when it is missing.</summary>
    /// <param name="commandName">The command property name.</param>
    /// <returns>The normalized property name.</returns>
    internal static string NormalizeCommandName(string commandName)
        => commandName.EndsWith("Command") ? commandName : commandName + "Command";

    /// <summary>Executes a named command and waits for this execution to end.</summary>
    /// <param name="target">The component that owns the command.</param>
    /// <param name="commandName">The command property name, with or without the <c>Command</c> suffix.</param>
    /// <param name="jsonParameter">The parameter as JSON, or null.</param>
    /// <param name="cancellationToken">Abandons the wait; the command body itself is not interrupted.</param>
    /// <param name="permissions">The caller's granted permission bits.</param>
    /// <returns>The normalized command name and the command result.</returns>
    /// <exception cref="AgentToolException">The command was not found or failed.</exception>
    public static Task<AgentCommandInvocationResult> ExecuteAsync(
        object target,
        string commandName,
        string? jsonParameter = null,
        CancellationToken cancellationToken = default,
        AgentPermissions permissions = AgentPermissions.All)
    {
        Resolve(target, commandName, permissions, out var normalized, out var command, out var paramType);
        var parameter = ParseParameter(paramType, jsonParameter, normalized);
        return ExecuteResolvedAsync(normalized, command, parameter, cancellationToken);
    }

    /// <summary>Executes a named command with an already-typed parameter and waits for completion.</summary>
    /// <param name="target">The component that owns the command.</param>
    /// <param name="commandName">The command property name, with or without the <c>Command</c> suffix.</param>
    /// <param name="parameter">The typed parameter, or null.</param>
    /// <param name="cancellationToken">Abandons the wait; the command body itself is not interrupted.</param>
    /// <param name="permissions">The caller's granted permission bits.</param>
    /// <returns>The normalized command name and the command result.</returns>
    /// <exception cref="AgentToolException">The command was not found or failed.</exception>
    public static Task<AgentCommandInvocationResult> ExecutePreparedAsync(
        object target,
        string commandName,
        object? parameter,
        CancellationToken cancellationToken = default,
        AgentPermissions permissions = AgentPermissions.All)
    {
        Resolve(target, commandName, permissions, out var normalized, out var command, out _);
        return ExecuteResolvedAsync(normalized, command, parameter, cancellationToken);
    }

    private static void Resolve(
        object target, string commandName, AgentPermissions permissions,
        out string normalized, out ICommand command, out Type? parameterType)
    {
        if (target is null)
            throw new AgentToolException(AgentToolErrorCodes.InvalidArgument, "Target is null.");

        var accessor = AIContextTreeRegistry.FindAccessor(target);
        if (accessor is null)
            throw new AgentToolException(
                AgentToolErrorCodes.Unsupported,
                "Target is null, or its type is not in the agent context tree.");

        normalized = NormalizeCommandName(commandName);
        var node = AIContextDirectory.Shared.MemberAcross(accessor.TypeName, "Commands", normalized, permissions);
        if (node is null)
            throw new AgentToolException(
                AgentToolErrorCodes.NotFound,
                $"Command '{normalized}' not found on type '{accessor.TypeName}'.");

        if (!accessor.TryGet(target, normalized, out var value) || value is not ICommand found)
            throw new AgentToolException(AgentToolErrorCodes.NotReady, $"Command '{normalized}' is null.");

        command = found;
        parameterType = accessor.ParameterType(normalized);
    }

    private static async Task<AgentCommandInvocationResult> ExecuteResolvedAsync(
        string normalized, ICommand command, object? parameter, CancellationToken cancellationToken)
    {
        try
        {
            if (command is IVeloxCommandCompletion completable)
            {
                var completion = await completable.ExecuteAndWaitAsync(parameter, cancellationToken).ConfigureAwait(false);
                if (completion.Exception is not null)
                    throw new AgentToolException(
                        AgentToolErrorCodes.InvalidState,
                        $"Command '{normalized}' failed: {completion.Exception.Message}",
                        null, completion.Exception);
                if (completion.Outcome == CommandOutcome.Refused)
                    throw new AgentToolException(
                        AgentToolErrorCodes.InvalidState,
                        $"Command '{normalized}' was refused because it is locked.");
                if (completion.Outcome == CommandOutcome.Canceled)
                    throw new AgentToolException(
                        AgentToolErrorCodes.Cancelled,
                        $"Command '{normalized}' was cancelled.");
                return new AgentCommandInvocationResult(normalized, completion.Result);
            }

            command.Execute(parameter);
            return new AgentCommandInvocationResult(normalized, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AgentToolException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AgentToolException(
                AgentToolErrorCodes.InvalidState,
                $"Command '{normalized}' failed: {ex.Message}", null, ex);
        }
    }

    private static object? ParseParameter(Type? paramType, string? jsonParameter, string commandName)
    {
        if (paramType != null && !string.IsNullOrWhiteSpace(jsonParameter))
        {
            try
            {
                return AgentJsonConverter.Convert(VeloxDev.Serialization.VeloxJsonValue.Parse(jsonParameter!), paramType);
            }
            catch (Exception ex)
            {
                throw new AgentToolException(
                    AgentToolErrorCodes.InvalidArgument,
                    $"Failed to deserialize parameter as '{paramType.FullName}': {ex.Message}", null, ex);
            }
        }

        if (!string.IsNullOrWhiteSpace(jsonParameter) && paramType == null)
            return jsonParameter;

        return null;
    }
}
