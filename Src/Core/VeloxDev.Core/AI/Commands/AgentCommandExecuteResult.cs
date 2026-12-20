namespace VeloxDev.AI;

/// <summary>Result of a synchronous command execution attempt.</summary>
public sealed class AgentCommandExecuteResult
{
    /// <summary>The normalized command property name.</summary>
    public string CommandName { get; set; } = string.Empty;

    /// <summary>Whether the command ran successfully.</summary>
    public bool Success { get; set; }

    /// <summary>The reason the command did not run, when not successful.</summary>
    public string? Error { get; set; }
}
