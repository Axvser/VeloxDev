using System;

namespace VeloxDev.AI;

/// <summary>Carries a structured <see cref="AgentToolError"/> out of a Core operation or tool body.</summary>
public sealed class AgentToolException : Exception
{
    /// <summary>The structured error carried by this exception.</summary>
    public AgentToolError Error { get; }

    /// <summary>Creates an exception from an error code and message.</summary>
    /// <param name="code">A stable code from <see cref="AgentToolErrorCodes"/>.</param>
    /// <param name="message">A concise, model-readable explanation.</param>
    /// <param name="details">Optional structured details.</param>
    /// <param name="innerException">The underlying failure, when any.</param>
    public AgentToolException(
        string code,
        string message,
        System.Collections.Generic.IReadOnlyDictionary<string, object?>? details = null,
        Exception? innerException = null)
        : base(message, innerException)
        => Error = new AgentToolError(code, message, details);

    /// <summary>Creates an exception from a prepared <see cref="AgentToolError"/>.</summary>
    /// <param name="error">The structured error.</param>
    /// <param name="innerException">The underlying failure, when any.</param>
    public AgentToolException(AgentToolError error, Exception? innerException = null)
        : base(error.Message, innerException)
        => Error = error;
}
