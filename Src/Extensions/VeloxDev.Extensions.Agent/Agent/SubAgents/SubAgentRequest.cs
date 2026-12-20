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
/// What one spawn asks for: the task, and the slice of the parent's capabilities the child should get.
/// <para>
/// Every narrowing field is nullable, and a nullable field means <i>inherit</i> rather than <i>none</i> —
/// the model omits what it does not care about, and the server fills it from the parent. There is no way to
/// ask for something the parent does not have: whatever exceeds it is dropped and reported back.
/// </para>
/// </summary>
internal sealed class SubAgentRequest
{
    public string Task { get; set; } = string.Empty;
    public string? Name { get; set; }

    /// <summary>
    /// The exact tools the child may use, or <c>null</c> to inherit every tool the parent currently offers.
    /// An empty array is a request for no tools at all, which is a different thing from omitting it.
    /// </summary>
    public string[]? AllowedTools { get; set; }

    /// <summary>
    /// The skills the child may read, or <c>null</c> to inherit every skill the parent has switched on.
    /// An empty array grants none — and its skill tools go with them, since a <c>load_skill</c> with no
    /// skills behind it is a tool that can only fail.
    /// </summary>
    public string[]? AllowedSkills { get; set; }

    /// <summary>
    /// The MCP servers the child may use, or <c>null</c> to inherit every server the parent has connected
    /// and switched on — the same default <see cref="AllowedSkills"/> has. An empty array grants none, which
    /// is a different thing from omitting it.
    /// </summary>
    public string[]? AllowedMcpServers { get; set; }

    public int? MaxToolCalls { get; set; }
    public int? MaxReadToolCalls { get; set; }
    public int? MaxWriteToolCalls { get; set; }
    public bool? AllowNodeExecution { get; set; }
    public string[]? AllowedGenericCommands { get; set; }
    public bool? AutoMarkDirty { get; set; }
    public string? Notes { get; set; }

    /// <summary>
    /// The model this child should run on, or <c>null</c> for the host's default. Opaque to this library:
    /// it is handed to the host's factory, which decides what names it knows.
    /// </summary>
    public string? Model { get; set; }
}
