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
/// The state a built prompt captured. Every field records something that only ever grows or moves on a
/// configuration change, so comparing a field against the live value answers "has this section gone
/// stale?" without holding on to the 57 KB of text itself.
/// </summary>
internal sealed class SkeletonReceipt
{
    /// <summary>The permission mode whose policy the skeleton spelled out.</summary>
    public AgentPermissionMode PermissionMode;

    /// <summary>
    /// The policy revision the skeleton was written at. A mode is not the only thing that moves: the host
    /// can add a <c>Deny</c> rule after the skeleton was rendered, and a model still reading the old
    /// policy would be told a tool is fine that the host has since forbidden.
    /// </summary>
    public long PermissionRevision;

    /// <summary>Length of that mode's host override, or -1 when it had none.</summary>
    public int SafetyOverrideLength;

    /// <summary>The output language the skeleton directed, or -1 when none was set.</summary>
    public int OutputLanguage;

    /// <summary>How much custom-tool guidance the skeleton carried.</summary>
    public int CustomToolPromptLength;

    /// <summary>The registered-type full names the skeleton listed, per category.</summary>
    public HashSet<string> Enums = [];
    public HashSet<string> Interfaces = [];
    public HashSet<string> Components = [];
    public HashSet<string> Data = [];
}
