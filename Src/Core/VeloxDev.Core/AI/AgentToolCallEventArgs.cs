namespace VeloxDev.AI;

/// <summary>
/// Provides data for the <see cref="IAgentToolCallNotifier.ToolCalled"/> event, raised after every
/// executed Agent tool call.
/// </summary>
public class AgentToolCallEventArgs(string toolName, string result, int callCount, AgentToolOutcome outcome) : EventArgs
{
    /// <summary>Name of the tool that was invoked.</summary>
    public string ToolName { get; } = toolName ?? throw new ArgumentNullException(nameof(toolName));

    /// <summary>The rendered result, including the standard error envelope on failure.</summary>
    public string Result { get; } = result ?? string.Empty;

    /// <summary>Cumulative number of executed tool calls in the current session.</summary>
    public int CallCount { get; } = callCount;

    /// <summary>How the call ended.</summary>
    public AgentToolOutcome Outcome { get; } = outcome;
}
