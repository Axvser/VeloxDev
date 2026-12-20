namespace VeloxDev.AI;

/// <summary>The normalized identity and return value of one completed command invocation.</summary>
/// <param name="CommandName">The normalized command property name.</param>
/// <param name="Result">The command's result when it produced one, otherwise <c>null</c>.</param>
public sealed record AgentCommandInvocationResult(string CommandName, object? Result);
