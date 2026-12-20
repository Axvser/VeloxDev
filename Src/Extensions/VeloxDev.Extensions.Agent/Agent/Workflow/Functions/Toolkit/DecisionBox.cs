using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

/// <summary>
/// The human gate. Asked after the budget gate and before the body, for anything that is not a read-only
/// query — a read has nothing to approve, and asking about one would train the user to click through
/// dialogs.
/// <para>
/// Lives on this shared policy rather than in each slice, so a single switch reaches the workflow
/// built-ins, the host's own tools and every MCP server's tools alike, exactly as
/// <see cref="CheckInvocation"/> does. A denial is reported as <see cref="AgentToolOutcome.Refused"/> and
/// never reaches the body.
/// </para>
/// <para>
/// The key handed to the confirmation handler is the tool name, so a host answering "allow for the
/// session" approves that tool for the rest of the session rather than one call. Coarser than the
/// framework's per-argument approval, and the right granularity here: the host is answering "may the
/// Agent use this capability", not auditing a particular argument list.
/// </para>
/// </summary>
internal sealed class DecisionBox(PermissionDecision value)
{
    public PermissionDecision Value { get; } = value;
}
