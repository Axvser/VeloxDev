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

/// <summary>A component that exposes <see cref="PlainPayload"/> through an annotated member.</summary>
[WorkflowBuilder.Node<NodeHelper<PayloadHolderNode>>(workSemaphore: 1)]
public partial class PayloadHolderNode
{
    public PayloadHolderNode() => InitializeWorkflow();

    [AgentContext(AgentLanguages.English, "The payload this node works on.")]
    [VeloxProperty] private PlainPayload payload = new();
}
