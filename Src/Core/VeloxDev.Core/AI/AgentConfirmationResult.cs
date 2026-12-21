namespace VeloxDev.AI;

/// <summary>
/// Represents the result of a user-facing confirmation dialog raised by an Agent
/// via the <c>RequestConfirmation</c> interaction tool.
/// </summary>
public enum AgentConfirmationResult
{
    /// <summary>
    /// The user denied the operation. The Agent must not proceed.
    /// </summary>
    Deny,

    /// <summary>
    /// The user allows the operation this one time only.
    /// The next identical request will trigger the dialog again.
    /// </summary>
    AllowOnce
}
