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

/// <summary>A plain payload class — no <c>[AgentContext]</c>, not a component, not an enum or a struct.</summary>
public sealed class PlainPayload
{
    /// <summary>Something the model would want described.</summary>
    public string Note { get; set; } = string.Empty;
}
