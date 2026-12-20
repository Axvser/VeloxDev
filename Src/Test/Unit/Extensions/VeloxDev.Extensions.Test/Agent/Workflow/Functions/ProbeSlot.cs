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

/// <summary>A slot component declared the documented way, and nothing else.</summary>
/// <remarks>
/// The four <c>[WorkflowBuilder.*]</c> attributes are the only component declaration a consuming project writes;
/// the <c>I*Component</c> interface that would otherwise identify the component is injected by another
/// generator in the same pass, so a generator that scans for the interface cannot see it. Only a
/// <c>[WorkflowBuilder.Node]</c> fixture existed before this one, which left three of the four declaration
/// routes unguarded.
/// </remarks>
[WorkflowBuilder.Slot<SlotHelper>]
public partial class ProbeSlot
{
    public ProbeSlot() => InitializeWorkflow();
}
