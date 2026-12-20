using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Demo.ViewModels;
using Newtonsoft.Json.Linq;
using VeloxDev.AI;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// A component the author declared is a component the Agent can find.
/// </summary>
/// <remarks>
/// A node written the documented way — <c>[WorkflowBuilder.Node&lt;T&gt;]</c> and nothing else — carries no
/// <c>[AgentContext]</c> anywhere. The archive side already treats that attribute as "this is a workflow
/// component"; the agent-context side knew only the interface, which the Workflow generator injects and the
/// catalog generator therefore cannot see.
/// </remarks>
[WorkflowBuilder.Node<NodeHelper<UnannotatedNode>>(workSemaphore: 1)]
public partial class UnannotatedNode
{
    public UnannotatedNode() => InitializeWorkflow();
}
