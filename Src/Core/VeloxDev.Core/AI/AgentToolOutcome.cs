namespace VeloxDev.AI;

/// <summary>How a tool call ended.</summary>
public enum AgentToolOutcome
{
    /// <summary>The tool ran and returned.</summary>
    Succeeded,

    /// <summary>The call was refused before the tool body started.</summary>
    Refused,

    /// <summary>The tool body or an intercepting hook failed.</summary>
    Failed,

    /// <summary>The call was cancelled; the execution phase is carried separately.</summary>
    Cancelled,
}
