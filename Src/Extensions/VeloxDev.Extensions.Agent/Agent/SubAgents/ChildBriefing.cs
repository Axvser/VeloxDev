using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Skills;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.SubAgents;

/// <summary>
/// What a scope tells its own children about themselves: the facts of their own spawn, which no provider
/// of theirs could otherwise know.
/// <para>
/// Held here rather than written into the child's instructions because the child's instructions are the
/// host's — <see cref="SubAgentScope.ForClient"/> writes a fixed preamble, and a host that supplies its own
/// would lose this. Contributed per turn instead, beside the roster, so it survives either choice.
/// </para>
/// </summary>
internal sealed class ChildBriefing
{
    public string Name { get; set; } = string.Empty;
    public int Depth { get; set; }
    public int? MaxToolCalls { get; set; }
    public string? Notes { get; set; }
    public IReadOnlyList<string> Dropped { get; set; } = [];
    public bool CanSpawn { get; set; }
    public int RemainingDepth { get; set; }

    /// <summary>The skills this child was given, as the names it can pass to <c>load_skill</c>.</summary>
    public IReadOnlyList<string> GrantedSkills { get; set; } = [];

    /// <summary>The MCP servers this child was given, as the names it reaches their tools through.</summary>
    public IReadOnlyList<string> GrantedMcpServers { get; set; } = [];

    /// <summary>
    /// Whether the spawn that produced this child asked for less than its parent had.
    /// <para>
    /// It gates whether the child is read the roster of what it was given. Naming that roster is worth its
    /// length exactly when the set is smaller than the parent's — a child handed two of nine skills cannot
    /// find out which two any other way — and is pure repetition when it is not, because the child's own
    /// skill and MCP providers already describe what they contribute.
    /// </para>
    /// </summary>
    public bool Narrowed { get; set; }
}
