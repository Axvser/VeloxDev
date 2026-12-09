using System;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;


/// <summary>Optional timeout policy for one node drive; <c>null</c> means the node is not bounded.</summary>
public interface INodeTimeoutPolicy
{
    /// <summary>The bound for this node, or <c>null</c> when it has none.</summary>
    TimeSpan? TimeoutFor(INodeComponent node, IRuntimeContext context);
}
