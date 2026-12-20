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

/// <summary>A component that declares <see cref="ReachableGrade"/> as a member's type.</summary>
/// <remarks>
/// The catalog's second pass exists so the Agent never reads a type name it cannot then look up. An enum with no
/// <c>[AgentContext]</c> anywhere is the case that depends on it entirely.
/// </remarks>
[WorkflowBuilder.Node<NodeHelper<ReachableEnumHolderNode>>(workSemaphore: 1)]
public partial class ReachableEnumHolderNode
{
    public ReachableEnumHolderNode() => InitializeWorkflow();

    [AgentContext(AgentLanguages.English, "The grade this holder selects.")]
    [VeloxProperty] private ReachableGrade grade = ReachableGrade.Low;
}
