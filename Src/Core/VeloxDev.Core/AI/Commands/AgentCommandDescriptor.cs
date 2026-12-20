using System;
using System.Collections.Generic;

namespace VeloxDev.AI;

/// <summary>Describes one command property discovered through the compiled agent context tree.</summary>
public sealed class AgentCommandDescriptor
{
    /// <summary>The command property's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The parameter type's full name, or <c>null</c> when the command takes no parameter.</summary>
    public string? ParameterType { get; set; }

    /// <summary>The declared parameter type from the generated accessor, or <c>null</c>.</summary>
    public Type? ParameterClrType { get; set; }

    /// <summary>The <c>[AgentContext]</c> descriptions for the command.</summary>
    public IReadOnlyList<string> AgentDescriptions { get; set; } = [];

    /// <summary>Whether <c>CanExecute</c> currently returns true with a null parameter.</summary>
    public bool CanExecute { get; set; }
}
