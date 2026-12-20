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
/// One <see cref="WithTools"/> / <see cref="WithQueryTools"/> call: the tools it registered and the
/// guidance text that came with them.
/// <para>
/// Kept beside <see cref="_customToolPrompt"/> rather than instead of it, because that string builder
/// is also a watermark — the capability envelope renders only the characters appended after the static
/// skeleton was built, and the offsets it compares are positions in exactly this text. These groups are
/// what lets a spawned child be given a <i>subset</i>: with the guidance belonging to the tools it
/// actually got, and without the guidance for the ones it did not.
/// </para>
/// </summary>
internal sealed class CustomToolGroup(string? prompt, AITool[] tools, bool queryOnly)
{
    public string? Prompt { get; } = prompt;
    public AITool[] Tools { get; } = tools;
    public bool QueryOnly { get; } = queryOnly;
}
