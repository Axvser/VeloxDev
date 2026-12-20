namespace VeloxDev.AI;

/// <summary>Contract for any toolkit or scope that notifies subscribers after Agent tool calls.</summary>
public interface IAgentToolCallNotifier
{
    /// <summary>
    /// Raised after every executed Agent tool call (Succeeded, Failed or Cancelled).
    /// Refused calls never execute a body and do not raise it.
    /// </summary>
    event EventHandler<AgentToolCallEventArgs> ToolCalled;
}
