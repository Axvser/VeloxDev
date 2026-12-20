using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Sessions;

/// <summary>Contributes MCP server configurations to a scope.</summary>
public interface IMcpServerProvider
{
    /// <summary>Returns the servers to register.</summary>
    IReadOnlyList<VeloxDev.AI.MCP.McpServerConfiguration> GetServers();
}
