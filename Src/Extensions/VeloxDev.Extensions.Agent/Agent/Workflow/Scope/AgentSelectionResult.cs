using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Sessions;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow;

/// <summary>
/// Carries the result of a user interaction involving selection and/or free text.
/// Returned by the host UI layer and consumed by <c>WorkflowAgentToolkit.RequestSelection</c>.
/// </summary>
public sealed class AgentSelectionResult
{
    /// <summary>For single-select: the chosen option. <c>null</c> if cancelled.</summary>
    public string? SelectedOption { get; set; }

    /// <summary>For multi-select: the chosen options. Empty if none selected.</summary>
    public IReadOnlyList<string> SelectedOptions { get; set; } = [];

    /// <summary>Free-text response typed by the user. <c>null</c> or empty if not provided.</summary>
    public string? FreeTextResponse { get; set; }

    /// <summary>
    /// Creates a single-select result.
    /// </summary>
    public static AgentSelectionResult Single(string? option) => new() { SelectedOption = option };

    /// <summary>
    /// Creates a multi-select result.
    /// </summary>
    public static AgentSelectionResult Multi(IReadOnlyList<string> options, string? freeText = null)
        => new() { SelectedOptions = options ?? [], FreeTextResponse = freeText };

    /// <summary>
    /// Creates a free-text-only result (no predefined options selected).
    /// </summary>
    public static AgentSelectionResult FreeText(string text) => new() { FreeTextResponse = text };
}
