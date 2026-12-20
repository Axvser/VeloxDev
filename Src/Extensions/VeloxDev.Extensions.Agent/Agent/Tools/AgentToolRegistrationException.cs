using System;
using System.Collections.Generic;

namespace VeloxDev.AI.Tools;

/// <summary>Thrown when a tool registration is invalid or collides with another source.</summary>
public sealed class AgentToolRegistrationException : Exception
{
    /// <summary>The offending tool name.</summary>
    public string ToolName { get; }

    /// <summary>All descriptors claiming the offending name.</summary>
    public IReadOnlyList<AgentToolDescriptor> Conflicting { get; }

    /// <summary>Creates the exception with the conflicting descriptors.</summary>
    /// <param name="message">A description of the registration problem.</param>
    /// <param name="toolName">The offending canonical name.</param>
    /// <param name="conflicting">The descriptors involved.</param>
    public AgentToolRegistrationException(
        string message, string toolName, IReadOnlyList<AgentToolDescriptor> conflicting)
        : base(message)
    {
        ToolName = toolName;
        Conflicting = conflicting;
    }
}
