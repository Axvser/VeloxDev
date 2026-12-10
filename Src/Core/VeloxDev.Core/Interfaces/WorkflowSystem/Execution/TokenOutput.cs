namespace VeloxDev.WorkflowSystem;

/// <summary>
/// A value produced for one token, optionally identified by the edge it travels on.
/// </summary>
/// <param name="Token">The token that produced the value.</param>
/// <param name="Value">The node output; <see langword="null"/> for a failed drive.</param>
public readonly record struct TokenOutput(WorkflowToken Token, object? Value);
