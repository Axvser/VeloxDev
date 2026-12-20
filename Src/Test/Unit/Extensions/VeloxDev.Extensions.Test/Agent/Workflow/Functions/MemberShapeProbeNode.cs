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

/// <summary>The member shapes a component can declare, each of which has to be discovered its own way.</summary>
[WorkflowBuilder.Node<NodeHelper<MemberShapeProbeNode>>(workSemaphore: 1)]
public partial class MemberShapeProbeNode
{
    public MemberShapeProbeNode() => InitializeWorkflow();

    /// <summary>A promoted field with no <c>[AgentContext]</c> — described by no table, present in the schema.</summary>
    [VeloxProperty] private string bare = string.Empty;

    /// <summary>The underscore-prefixed spelling of the same promotion rule.</summary>
    [AgentContext(AgentLanguages.English, "An underscore-named field, annotated.")]
    [VeloxProperty] private int _volume;

    /// <summary>Renames this probe; the parameter type is what the Agent has to construct.</summary>
    [VeloxCommand]
    [AgentContext(AgentLanguages.English, "Renames the probe.")]
    [AgentCommandParameter(typeof(string))]
    public Task Rename(object? parameter, CancellationToken ct) => Task.CompletedTask;
}
