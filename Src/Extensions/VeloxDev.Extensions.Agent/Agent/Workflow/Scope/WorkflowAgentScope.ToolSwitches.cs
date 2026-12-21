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

public partial class WorkflowAgentScope
{
    // ── Capability gates (enforced in code, not just prompt) ───────────────

    internal bool AllowNodeExecution => Config.AllowNodeExecution;

    internal bool IsGenericCommandAllowed(string commandName) => Config.AllowsGenericCommand(commandName);

    internal bool HasAllowedGenericCommands => Config.AllowedGenericCommands.Count > 0;

    internal IReadOnlyList<string> AllowedGenericCommands => Config.AllowedGenericCommands;

    // ── Per-tool switches ───────────────────────────────────────────────────

    /// <summary>Whether the named tool is currently offered to the model.</summary>
    public bool IsToolEnabled(string toolName) => Config.IsToolEnabled(toolName);

    /// <summary>A snapshot of the switched-off tool names.</summary>
    public IReadOnlyList<string> DisabledToolNames => Config.DisabledTools;

    /// <summary>
    /// Raised whenever something the Agent is shown changes — a <c>Set*</c> call, a
    /// <c>Config.SetToolEnabled</c> switch, an attached subsystem. Lets a bindable panel follow the scope
    /// instead of only its own edits.
    /// <para>
    /// <b>Raised on whichever thread made the change, with no marshalling.</b> A scope is normally
    /// configured on the UI thread, but nothing enforces that — a subscriber that touches bound state must
    /// post to its own <see cref="SynchronizationContext"/>.
    /// </para>
    /// </summary>
    public event EventHandler? Changed;
}
