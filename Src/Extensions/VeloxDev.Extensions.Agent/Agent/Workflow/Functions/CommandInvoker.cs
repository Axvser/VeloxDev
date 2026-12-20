using System;
using VeloxDev.Serialization;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using VeloxDev.MVVM;

namespace VeloxDev.AI.Workflow.Functions;

/// <summary>
/// Discovers and invokes the command properties of a workflow component, through its compiled context tree entry
/// and generated accessor.
/// </summary>
/// <remarks>
/// <para>
/// A command's parameter type is the one <c>[AgentCommandParameter]</c> declared on it, handed over as a
/// <c>typeof</c> literal by the accessor — the same shape the tree gives every declared type, and one the
/// trimmer can follow.
/// </para>
/// <para>
/// <see cref="Invoke"/> deserializes the model's JSON through the generated serializer, so the parameter's
/// type is one the archive format already knows rather than one looked up at run time.
/// </para>
/// </remarks>
public static class CommandInvoker
{
    /// <summary>
    /// Discovers the command properties the context tree records for a component, including the ones it
    /// inherits.
    /// </summary>
    /// <param name="component">The component to inspect.</param>
    /// <returns>The descriptors; empty when the component is <c>null</c> or its type is not in the tree.</returns>
    public static IReadOnlyList<CommandDescriptor> DiscoverCommands(object component)
    {
        var accessor = AIContextTreeRegistry.FindAccessor(component);
        if (accessor is null) return [];

        var result = new List<CommandDescriptor>();

        foreach (var node in AIContextDirectory.Shared.MembersAcross(accessor.TypeName, "Commands"))
        {
            result.Add(new CommandDescriptor
            {
                Name = node.Name,
                ParameterType = accessor.ParameterType(node.Name),
                Descriptions = [.. node.Descriptions.Select(static t => new KeyValuePair<AgentLanguages, string>(t.Language, t.Text))],
            });
        }

        return result;
    }

    /// <summary>
    /// Invokes a named command on a component, deserializing the JSON parameter to the type
    /// <c>[AgentCommandParameter]</c> declared for it. The command name gets a <c>Command</c> suffix when it
    /// does not already have one.
    /// </summary>
    /// <param name="component">The component that owns the command.</param>
    /// <param name="commandName">The command property name, with or without the <c>Command</c> suffix.</param>
    /// <param name="jsonParameter">The parameter as JSON, or <c>null</c>.</param>
    /// <returns>A JSON status object.</returns>
    /// <remarks>
    /// The command's own <c>CanExecute</c> is not consulted — a command that reports it cannot run is still run.
    /// </remarks>
    public static string Invoke(object component, string commandName, string? jsonParameter)
        => InvokeAsync(component, commandName, jsonParameter).GetAwaiter().GetResult();

    /// <summary>
    /// Runs a named command and waits for this execution to end, so a failure or a locked refusal is
    /// reported to the model instead of disappearing into a fire-and-forget dispatch.
    /// </summary>
    /// <param name="component">The component that owns the command.</param>
    /// <param name="commandName">The command property name, with or without the <c>Command</c> suffix.</param>
    /// <param name="jsonParameter">The parameter as JSON, or <c>null</c>.</param>
    /// <param name="cancellationToken">Abandons the wait; the command body itself is not interrupted.</param>
    /// <returns>A JSON status object.</returns>
    public static async Task<string> InvokeAsync(
        object component, string commandName, string? jsonParameter, CancellationToken cancellationToken = default)
    {
        var failure = Prepare(component, commandName, jsonParameter, out var normalized, out var command, out var parameter);
        if (failure is not null) return failure;

        try
        {
            if (command is IVeloxCommandCompletion completable)
            {
                var completion = await completable.ExecuteAndWaitAsync(parameter, cancellationToken).ConfigureAwait(false);
                if (completion.Exception is not null)
                    return new VeloxJsonObject
                    {
                        ["status"] = "error",
                        ["message"] = $"Command execution failed: {completion.Exception.Message}",
                    }.ToJson();
                if (completion.Outcome == CommandOutcome.Refused)
                    return Error($"Command '{normalized}' was refused because it is locked.");
            }
            else
            {
                command!.Execute(parameter);
            }

            return Success(normalized!);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new VeloxJsonObject { ["status"] = "error", ["message"] = $"Command execution failed: {ex.Message}" }.ToJson();
        }
    }

    private static string? Prepare(
        object component, string commandName, string? jsonParameter,
        out string? normalized, out ICommand? command, out object? parameter)
    {
        normalized = null;
        command = null;
        parameter = null;

        var accessor = AIContextTreeRegistry.FindAccessor(component);
        if (accessor is null)
            return Error("Component is null, or its type is not in the agent context tree.");

        if (!commandName.EndsWith("Command"))
            commandName += "Command";
        normalized = commandName;

        var node = AIContextDirectory.Shared.MemberAcross(accessor.TypeName, "Commands", commandName);
        if (node is null)
            return Error($"Command '{commandName}' not found on type '{accessor.TypeName}'.");

        if (!accessor.TryGet(component, commandName, out var value) || value is not ICommand found)
            return Error($"Command '{commandName}' is null.");
        command = found;

        var paramType = accessor.ParameterType(commandName);
        if (paramType != null && !string.IsNullOrWhiteSpace(jsonParameter))
        {
            try
            {
                // 经 AgentJsonValue 而不是直接调引擎：命令的参数类型里有枚举（SlotChannel），
                // 而归档引擎的运行期读法刻意不认枚举 —— 那会让 SetChannel 这类命令永远调不动。
                parameter = AgentJsonValue.Convert(VeloxJsonValue.Parse(jsonParameter!), paramType);
            }
            catch (Exception ex)
            {
                return Error($"Failed to deserialize parameter as '{paramType.FullName}': {ex.Message}");
            }
        }
        else if (!string.IsNullOrWhiteSpace(jsonParameter) && paramType == null)
        {
            // Pass raw string as parameter
            parameter = jsonParameter;
        }

        return null;
    }

    private static string Success(string commandName)
        => new VeloxJsonObject { ["status"] = "ok", ["message"] = $"Command '{commandName}' executed." }.ToJson();

    private static string Error(string message)
        => new VeloxJsonObject { ["status"] = "error", ["message"] = message }.ToJson();
}

/// <summary>
/// One command property a component exposes to the agent.
/// </summary>
public class CommandDescriptor
{
    /// <summary>The command property's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The parameter type <c>[AgentCommandParameter]</c> declared, or <see langword="null"/> when the command
    /// takes no parameter. A <c>typeof</c> literal from the accessor, not a reflection lookup.
    /// </summary>
    public Type? ParameterType { get; set; }

    /// <summary>The command's descriptions, each with the language it was written in.</summary>
    public IReadOnlyList<KeyValuePair<AgentLanguages, string>> Descriptions { get; set; } = [];
}
